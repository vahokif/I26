using Godot;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// A burning car's flames (the modern look, Forward+): the fire volume (FireVolume) and what it is stepped with. WreckFire keeps
/// the light, the embers, the hull's heat, the smoke and the burn-down, and asks this for the flames in place of its own. Each
/// zone alight has one heat release that sets the car's light and smoke (FireRules), one apparent wind (the wind less the car's
/// motion, followed with a little drag) leans the fire, and the hull under it burns (CarNode.SetBurn's mask). Rendering only:
/// nothing here reaches the simulation.
/// </summary>
public partial class CarFire : Node3D
{
    public required CarNode Car { get; init; }
    public FireZone Zones { get; init; } = FireZone.All;
    public float SceneLight { get; init; } = 1f;

    private Vector3 _last, _vel, _air;
    private bool _hasLast;

    /// <summary>The apparent wind at the car (Godot axes, m/s): the ambient wind less the car's velocity, relaxed (FireRules.Relax).</summary>
    public Vector3 Air => _air;
    /// <summary>The ambient wind (Godot axes, m/s): the breeze the plants sway in and the smoke's wind lever, the same way.</summary>
    public static Vector3 Ambient
    {
        get
        {
            var d = I76.Formats.Vegetation.Wind.Direction;
            float speed = I76.Formats.Vegetation.Wind.Breeze + 0.25f;
            return new Vector3(d.X * speed, 0f, -d.Y * speed);
        }
    }
    /// <summary>The heat released now, kW.</summary>
    public float Kw { get; private set; }
    /// <summary>The body's half length (for the hull's burn mask).</summary>
    public float HalfLength { get; private set; } = 2f;
    /// <summary>Where the smoke leaves a fire burnt down to its smoulder (world): over the body's middle.</summary>
    public Vector3 SmokeFoot { get; private set; }

    private FireVolume _volume = null!;
    /// <summary>The fire volume's node.</summary>
    public FireVolume Volume => _volume;

    public override void _Ready()
    {
        TopLevel = true;
        HalfLength = Car.BodyBounds.Size.Z * 0.5f;
        Shared.Init();
        _volume = new FireVolume { Name = "Volume" };
        AddChild(_volume);
        _volume.Setup(this, Car, SceneLight);
        GD.Print($"car fire: {Car.Name}, zones {Zones}");
    }

    /// <summary>
    /// The frame's step: the flames at <paramref name="level"/> (0..1, WreckFire's burn-down), shown or hidden (the 1997 look).
    /// </summary>
    public void Step(float level, double delta, bool shown)
    {
        if (!IsInstanceValid(Car) || !Car.IsInsideTree()) { level = 0f; shown = false; }
        else
        {
            var t = Car.GlobalTransform;
            GlobalTransform = new Transform3D(t.Basis.Orthonormalized(), t.Origin);
            // the car's velocity from its drawn motion (a jump, the floating origin's or a respawn's, is no motion)
            if (_hasLast && delta > 1e-4)
            {
                var v = (t.Origin - _last) / (float)delta;
                if (v.LengthSquared() > 90f * 90f) v = _vel;
                _vel += (v - _vel) * (1f - MathF.Exp(-(float)delta / 0.1f));
            }
            _last = t.Origin; _hasLast = true;
            var box = Car.BodyBounds;
            SmokeFoot = GlobalTransform * box.GetCenter() + new Vector3(0f, box.Size.Y * 0.35f + 0.1f, 0f);
        }
        var air = FireRules.Relax(N(_air), FireRules.Apparent(N(Ambient), N(_vel)), (float)delta);
        _air = new Vector3(air.X, air.Y, air.Z);
        Visible = shown;
        Kw = FireRules.HeatKw(Zones, level);
        _volume.Step(Zones, level, _air, shown && Kw > 1f, delta);
    }

    private static V3 N(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>What every fire shares: the blackbody ramp (the volume's and the hints').</summary>
    internal static class Shared
    {
        public static ImageTexture Ramp = null!;
        private static bool _done;

        public static void Init()
        {
            if (_done) return;
            _done = true;
            // the ramp: FireRules.Blackbody over 64 texels
            const int N = 64;
            var ramp = new float[N * 3];
            for (int i = 0; i < N; i++) { var c = FireRules.Blackbody(i / (float)(N - 1)); ramp[i * 3] = c.X; ramp[i * 3 + 1] = c.Y; ramp[i * 3 + 2] = c.Z; }
            var rb = new byte[ramp.Length * 4];
            System.Buffer.BlockCopy(ramp, 0, rb, 0, rb.Length);
            Ramp = ImageTexture.CreateFromImage(Image.CreateFromData(N, 1, false, Image.Format.Rgbf, rb));
        }
    }
}
