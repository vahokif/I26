using Godot;
using I76.Sim.Terrain;
using I76.Sim.Vehicles;
using SN = System.Numerics;

namespace I76.Game.Sim;

/// <summary>
/// The modern look's tyre dust (not in the original; the 1997 look has none): every car on loose ground raises dust at its tyres,
/// a little from rolling at speed and more from wheelspin, sliding and braking (<see cref="TyreDustRate"/>), by the surface under
/// each tyre (dirt and wash the most, paved none, none on a bridge or a ramp) and none in the air. The dust takes the ground's own
/// colour (the mission's fitted ground palette, <see cref="World.MissionBuilder.GroundDust"/>), is lit by the sun and the sky,
/// slows to the wind, rises and spreads, and thins out near the camera (tyre_dust.gdshader). One GPU particle emitter a car,
/// its count capped (<see cref="Count"/>); each frame only the four tyres' contact points and strengths go to it. For every car
/// drawn, the AI's and the network's too (from the drawn car and the flags and throttle the snapshot carries). Visual only:
/// nothing here reaches the simulation, and no sim random number is drawn. Graphic Detail's Tyre Dust row turns it off
/// (I76_TYRE_DUST=0 / 1 over it).
/// </summary>
public partial class TyreDust : Node3D
{
    public required Dictionary<Vehicle, CarNode> Cars { get; init; }
    public required Func<SN.Vector3> Origin { get; init; }
    public IGround? Ground { get; init; }
    public World.MissionBuilder? Builder { get; init; }
    /// <summary>The mission's light: 1 by day, lower at night (DamageView's).</summary>
    public float SceneLight { get; init; } = 1f;

    /// <summary>Graphic Detail's Tyre Dust row (on by default), set by Main as the settings apply and by the row itself, live.</summary>
    public static bool Enabled { get; set; } = true;
    private static readonly bool? Forced = System.Environment.GetEnvironmentVariable("I76_TYRE_DUST") switch { "0" => false, "1" => true, _ => null };
    private static readonly bool DebugLog = System.Environment.GetEnvironmentVariable("I76_TYRE_DUST_LOG") == "1";
    public static bool On => Forced ?? Enabled;

    /// <summary>Particles a car at most, and the longest one lives (s): at most Count / Life a second.</summary>
    public const int Count = 128;
    public const float Life = 1.7f;
    /// <summary>The front tyres' share of the particles against a rear tyre's at the same strength.</summary>
    public const float FrontShare = 0.35f;

    private sealed class Emitter
    {
        public required GpuParticles3D Node;
        public required ShaderMaterial Mat;
        public Vector3 LastAt;
        public Vector3 Vel;
        public bool Seen, Idle = true;
    }

    private readonly Dictionary<CarNode, Emitter> _em = [];
    private QuadMesh _quad = null!;
    private ShaderMaterial _draw = null!;
    private Shader _process = null!;
    private SN.Vector3 _origin;
    private Color _colour = new(0.62f, 0.52f, 0.40f);
    private bool _colourSet, _shown = true;
    private static readonly Vector3 Wind = Coords.ToGodot(new SN.Vector3(I76.Formats.Vegetation.Wind.Direction.X * I76.Formats.Vegetation.Wind.Breeze, 0f, I76.Formats.Vegetation.Wind.Direction.Y * I76.Formats.Vegetation.Wind.Breeze));
    private readonly Vector4[] _wheels = new Vector4[4];
    private RoadRibbons? _roads;
    private readonly List<CarNode> _gone = [];
    private int _sweep;
    private DirectionalLight3D? _sun;

    public override void _Ready()
    {
        ProcessPriority = 1000;   // after the cars have their drawn transforms
        _process = GD.Load<Shader>("res://Shaders/tyre_dust_process.gdshader");
        _draw = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/tyre_dust.gdshader") };
        _draw.SetShaderParameter("noise_tex", DamageSmoke.Noise);
        _draw.SetShaderParameter("scene_light", SceneLight);
        _quad = new QuadMesh { Size = Vector2.One, Material = _draw };
        _origin = Origin();
    }

    private Emitter Make(CarNode car)
    {
        var mat = new ShaderMaterial { Shader = _process };
        mat.SetShaderParameter("life", Life);
        mat.SetShaderParameter("front_share", FrontShare);
        mat.SetShaderParameter("wind", Wind);
        mat.SetShaderParameter("dust_colour", _colour);
        var p = new GpuParticles3D
        {
            Name = $"Dust_{car.Name}", Amount = Count, Lifetime = Life, LocalCoords = false, FixedFps = 0, Interpolate = false, Randomness = 0.5f,
            ProcessMaterial = mat, DrawPass1 = _quad, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, AmountRatio = 0f, Emitting = true,
            VisibilityAabb = new Aabb(new Vector3(-45, -12, -45), new Vector3(90, 40, 90)),
        };
        AddChild(p);
        var e = new Emitter { Node = p, Mat = mat };
        _em[car] = e;
        return e;
    }

    private static bool Dusty(Vehicle v) => !v.IsHeli && !v.IsEmplacement;

    public override void _Process(double delta)
    {
        using var _view = Hitch.Time(Hitch.Phase.Views);
        bool modern = Cars.Values.FirstOrDefault()?.Modern ?? true;
        bool show = modern && On;
        if (show != _shown)
        {
            _shown = show;
            foreach (var e in _em.Values) { e.Node.Visible = show; e.Node.AmountRatio = 0f; e.Idle = true; e.Seen = false; if (!show) e.Node.Restart(); }
        }
        // gone cars' emitters, looked for twice a second
        if (_em.Count > 0 && ++_sweep % 30 == 0)
        {
            _gone.Clear();
            foreach (var car in _em.Keys)
                if (!GodotObject.IsInstanceValid(car) || !Cars.ContainsValue(car)) _gone.Add(car);
            foreach (var car in _gone)
            {
                if (GodotObject.IsInstanceValid(_em[car].Node)) _em[car].Node.QueueFree();
                _em.Remove(car);
            }
        }
        if (!show) return;
        if (!_colourSet && Builder?.GroundDust is { } gd)
        {
            _colourSet = true;
            _colour = new Color(gd.X, gd.Y, gd.Z);
            GD.Print($"tyre dust: colour {_colour.ToHtml(false)} from the ground");
            foreach (var e in _em.Values) e.Mat.SetShaderParameter("dust_colour", _colour);
        }
        if (_roads is null && Builder?.RoadPieces is { } pieces)
            _roads = new RoadRibbons(pieces.Select(p => (p.Kind, (IReadOnlyList<(SN.Vector3, SN.Vector3)>)p.Points.Select(e => (e.Left, e.Right)).ToList())));
        _sun ??= SceneSun.Of(this);
        if (_sun is not null)
        {
            _draw.SetShaderParameter("sun_world", _sun.GlobalTransform.Basis.Z);
            _draw.SetShaderParameter("sun_colour", _sun.LightColor.SrgbToLinear());
        }
        var o = Origin();
        bool moved = o != _origin;
        _origin = o;
        float dt = (float)Math.Max(delta, 1e-4);

        foreach (var (v, car) in Cars)
        {
            if (!Dusty(v) || !GodotObject.IsInstanceValid(car)) continue;
            bool drawn = car.IsInsideTree() && car.IsVisibleInTree();
            if (!_em.TryGetValue(car, out var e))
            {
                if (!drawn) continue;
                e = Make(car);
            }
            if (moved) { e.Node.Restart(); e.Seen = false; }
            if (!drawn) { Stop(e); continue; }

            var xf = car.GlobalTransform;
            var fl = xf * new Vector3(v.FrontLeft.Offset.X, v.FrontLeft.Mount.Y, -v.FrontLeft.Offset.Z);
            var fr = xf * new Vector3(v.FrontRight.Offset.X, v.FrontRight.Mount.Y, -v.FrontRight.Offset.Z);
            var rl = xf * new Vector3(v.RearLeft.Offset.X, v.RearLeft.Mount.Y, -v.RearLeft.Offset.Z);
            var rr = xf * new Vector3(v.RearRight.Offset.X, v.RearRight.Mount.Y, -v.RearRight.Offset.Z);
            var rear = (rl + rr) * 0.5f;
            var right = Flat(fr - fl + rr - rl);
            var fwd = Flat((fl + fr) * 0.5f - rear);

            // the velocity from the drawn rear axle, smoothed (the drawn car, so a network car's too); a jump is a teleport
            if (!e.Seen || (rear - e.LastAt).LengthSquared() > 25f * 25f) { e.Vel = Vector3.Zero; e.Seen = true; }
            else e.Vel = e.Vel.Lerp((rear - e.LastAt) / dt, 1f - Mathf.Exp(-dt / 0.08f));
            e.LastAt = rear;
            float lateral = e.Vel.Dot(right), forward = e.Vel.Dot(fwd), speed = new Vector2(e.Vel.X, e.Vel.Z).Length();

            bool air = (v.Flags & VehicleFlags.Airborne) != 0;
            bool sliding = (v.Flags & VehicleFlags.Sliding) != 0;
            bool hand = v.Handbrake != 0;
            float sum = 0;
            sum += Tyre(0, v.FrontLeft, fl, false);
            sum += Tyre(1, v.FrontRight, fr, false);
            sum += Tyre(2, v.RearLeft, rl, true);
            sum += Tyre(3, v.RearRight, rr, true);

            float Tyre(int i, Wheel w, Vector3 hub, bool isRear)
            {
                var at = new Vector4(hub.X, hub.Y - w.Mount.Y, hub.Z, 0f);
                if (air || Ground is null) { _wheels[i] = at; return 0f; }
                var g = Coords.ToGame(hub) + _origin;
                float h = Ground.Query(g.X, g.Y, g.Z).Height;
                if (MathF.Abs(h - Ground.BareHeight(g.X, g.Z)) > 0.05f) { _wheels[i] = at; return 0f; }   // a bridge's, a ramp's deck
                if (Builder?.Terrain?.Drawn?.Height(g.X, g.Z) is { } dh) h = dh;
                at.Y = h - _origin.Y;
                if (hub.Y - at.Y > w.Radius + 0.25f) { _wheels[i] = at; return 0f; }   // hanging clear of the ground
                float slip = TyreDustRate.Slip(lateral, forward, v.Throttle, isRear, hand, sliding);
                var (road, near) = _roads?.At(g.X, g.Z) ?? (-1, false);
                float strength = TyreDustRate.Strength(speed, slip, TyreDustRate.Ground(Ground.SurfaceId(g.X, g.Z), road, near), true);
                // the shader picks a tyre for each particle by this weight: the front tyres' dust mostly goes under the car and
                // into the rear tyres' tracks, so most of it comes from the rear
                at.W = isRear ? strength : strength * FrontShare;
                _wheels[i] = at;
                return strength;
            }

            if (DebugLog && car == Cars.Values.First() && Godot.Engine.GetProcessFrames() % 15 == 0)
                GD.Print(FormattableString.Invariant($"dustdbg f{Godot.Engine.GetProcessFrames()} at {v.Pos.X:0},{v.Pos.Z:0} spd {speed:0.0} lat {lateral:0.0} fwd {forward:0.0} thr {v.Throttle:0.00} fl {v.Flags} w {_wheels[0].W:0.00},{_wheels[1].W:0.00},{_wheels[2].W:0.00},{_wheels[3].W:0.00} hubup {fl.Y - _wheels[0].Y:0.00} rest {v.FrontLeft.Rest:0.00} surf {(Ground is null ? -1 : Ground.SurfaceId(Coords.ToGame(rl).X + _origin.X, Coords.ToGame(rl).Z + _origin.Z))}"));
            float ratio = TyreDustRate.Ratio(sum);
            if (ratio <= 0f) { Stop(e); continue; }
            e.Idle = false;
            e.Node.GlobalPosition = rear;
            e.Node.AmountRatio = ratio;
            e.Mat.SetShaderParameter("wheel_0", _wheels[0]);
            e.Mat.SetShaderParameter("wheel_1", _wheels[1]);
            e.Mat.SetShaderParameter("wheel_2", _wheels[2]);
            e.Mat.SetShaderParameter("wheel_3", _wheels[3]);
            e.Mat.SetShaderParameter("car_vel", e.Vel);
            e.Mat.SetShaderParameter("car_right", right);
        }
    }

    private static Vector3 Flat(Vector3 d)
    {
        d.Y = 0;
        return d.LengthSquared() > 1e-8f ? d.Normalized() : Vector3.Right;
    }

    /// <summary>A car raising no dust: its emitter starts none (the dust already raised lives on).</summary>
    private static void Stop(Emitter e)
    {
        if (e.Idle) return;
        e.Idle = true;
        e.Node.AmountRatio = 0f;
        e.Mat.SetShaderParameter("wheel_0", Vector4.Zero);
        e.Mat.SetShaderParameter("wheel_1", Vector4.Zero);
        e.Mat.SetShaderParameter("wheel_2", Vector4.Zero);
        e.Mat.SetShaderParameter("wheel_3", Vector4.Zero);
    }
}
