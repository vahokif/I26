using Godot;
using I76.Formats.Assembly;
using I76.Sim.Damage;

namespace I76.Game.Sim;

/// <summary>
/// The original's damage smoke: a living car whose
/// health bar (the gauge, the health percentage, so a scratched engine, suspension or brake counts) is below 0.75 trails puffs from behind its body, white above 0.6, grey 0.4..0.6, black at 0.4 or less;
/// it stops at the car's death and never restarts (the burning wreck is WreckFire's, modern look only).
///
/// Purely visual: it reads the vehicle's health and motion and draws; nothing goes back into the sim, and its
/// jitter has its own System.Random so it never consumes the sim's CrtRand stream. It reads the Vehicle, so a
/// network client (whose mirror vehicles carry snapshot health, speed and velocity) sees it as a local game does.
///
/// 1997: 2 puffs per sim tick per car, 20 ticks' life, the frame table, a 0.8 m quad at 0.6 alpha, per tick
/// as the original (so its rate follows the frame rate). Modern: the same sprites at the 30 fps rate (60 puffs a
/// second a car), 0.67 s life whatever the frame rate, softened and lit by the scene. One MultiMesh for all cars.
/// </summary>
public partial class DamageSmoke : Node3D
{
    public required Dictionary<I76.Sim.Vehicles.Vehicle, CarNode> Cars { get; init; }

    /// <summary>
    /// The effects' rehearsal is on (Boot/Main.WarmSteps): the layer runs for its puffs (a stand-in's fire's), and the field's cars are
    /// left alone, their smoke's state as it was.
    /// </summary>
    public bool Rehearsing { get; set; }

    /// <summary>Whether the mirror's stand-in copy of the puffs has been made (only without the smoke layer in the mirrors).</summary>
    public bool HasMirror => _mirror is not null;

    /// <summary>The mirror's copy taken away, made again the next frame it is wanted (the rehearsal leaves no node of its own).</summary>
    public void DropMirror() { _mirror?.Free(); _mirror = null; }
    private static readonly Dictionary<I76.Sim.Vehicles.Vehicle, CarNode> NoCars = [];
    public required World.MissionBuilder Builder { get; init; }
    public required Func<System.Numerics.Vector3> Origin { get; init; }
    public float SceneLight { get; set; } = 1f;
    /// <summary>The ground (the skid smoke's colour goes by the surface under the car); null: open ground everywhere.</summary>
    public I76.Sim.Terrain.IGround? Ground { get; init; }
    /// <summary>How far the frame is between the last sim tick and the next (SimDriver.Alpha); the 1997 puffs are drawn there, as the cars are. Unset: at the last tick.</summary>
    public Func<float>? Alpha { get; init; }

    /// <summary>I76_SMOKE=h holds every living car's health at h (0..1), for captures; I76_SMOKE=0 leaves the smoke out.</summary>
    private static readonly float? Held = float.TryParse(System.Environment.GetEnvironmentVariable("I76_SMOKE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float h) ? h : null;

    private const int Cap1997 = 256, CapModern = 1024, Life1997 = 20;
    private const double ModernLife = 20.0 / 30, ModernRate = 60;
    private static readonly int[][] FrameTable =
    [
        [0, 1, 2, 3, 2, 2, 3, 3, 4, 5, 6, 7, 4, 5, 6, 7, 8, 9, 10, 11],
        [0, 0, 1, 1, 2, 2, 3, 3, 4, 5, 6, 7, 4, 5, 6, 7, 8, 9, 10, 11],
    ];
    private static readonly string[] Kinds = ["xwp1", "xsg1", "xbp1"];

    private struct Puff { public bool Live; public double X, Y, Z, PX, PY, PZ; public float Vx, Vy, Vz, Dx, Dy, Dz, S, Target, Age; public int Kind; }
    private readonly Puff[] _pool = new Puff[CapModern];
    private int _next;
    private Random _rng = new(7676);

    /// <summary>Puts another random stream in place of the puffs' own and returns the one it replaced (the effects' rehearsal draws from a throwaway one: Boot/Main.WarmSteps).</summary>
    public Random SwapRandom(Random r) { var was = _rng; _rng = r; return was; }   // not the sim's CrtRand

    private readonly float[] _noise = new float[256];
    private int _noiseAt;
    private readonly Dictionary<string, float> _minZ = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<CarNode, double> _carry = [];
    private readonly Dictionary<CarNode, int> _kindOf = [];
    private MultiMesh _mm = null!;
    private ShaderMaterial _mat = null!;
    private bool _have1997, _ready, _modern = true;
    private int _lastTick = SimClock.Now;

    // modern look: procedural billowing smoke, the wreck's family (damage_smoke_modern.gdshader); its own pool and MultiMesh
    private static readonly float RateMul = 0.2f * (float.TryParse(System.Environment.GetEnvironmentVariable("I76_SMOKE_RATE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rs) ? rs : 1f);   // of the original rate; I76_SMOKE_RATE=k scales it (captures of a thick plume)
    private const float SizeBoost = 1.45f;
    /// <summary>The emitters' scatter at the source (places and sideways drift) against the first: the width dialled in play (it was [port] smoke_start_width, 30 %).</summary>
    public const float Scatter = 0.3f;
    /// <summary>The modern pool's base size, used up to SmokeLinger's share of it (the puffs live longer, so more are in the air); made for the longest linger.</summary>
    private const int CapBase = 3072;
    private static readonly int CapM = SmokeLinger.PoolMax(CapBase);
    private const float StreamSpacing = 0.32f;   // metres driven between puffs (0.18 at black); widens as the pool fills
    private readonly Dictionary<CarNode, System.Numerics.Vector3> _lastAt = [];
    private int _liveM;
    // game axes (x, up, z), m/s: light and the same everywhere, the wind the plants sway in and the tumbleweeds roll before
    private static readonly Vector3 Wind = new(I76.Formats.Vegetation.Wind.Direction.X * I76.Formats.Vegetation.Wind.Breeze, 0f, I76.Formats.Vegetation.Wind.Direction.Y * I76.Formats.Vegetation.Wind.Breeze);
    // Start: its size at birth (0.8 m, a gun's puff smaller); Brief: a gun's puff (GunPuff): the air holds it. Life: its life on
    // SmokeFade's curve. Gone: seconds left of its fade when the pool takes it back (SmokeFade.Retire; 0 none)
    private struct MPuff { public bool Live, Far, Brief; public double X, Y, Z; public float Vx, Vy, Vz, Age, Life, End, Dens, Dark, Seed, Lift, Gone, Start; }
    private readonly MPuff[] _mp = new MPuff[CapM];
    private int _mnext;
    private readonly Dictionary<CarNode, (float Level, double Carry)> _lvl = [];
    private bool _ownRear;   // the player's own smoke's last source, for I76_SMOKE_LOG's line when it changes
    private double _clock;   // game seconds the modern smoke has run: the clumping's clock (not the wall clock, which runs on through a pause and a slow capture)
    // The billows go out in depth slabs, one MultiMeshInstance3D each. Godot sorts transparent draws (the lamps' glare, the
    // tyre smoke) by instance, not by puff, and one instance for all the smoke sorted as a block: a flare behind the smoke was
    // drawn over it, one in front under it. Each slab's custom AABB is a small box at its mean puff, so it sorts at its own depth.
    private static readonly float[] SlabFar = [6f, 12f, 20f, 34f, 60f, float.MaxValue];   // metres from the camera: each slab's far edge, the nearest first
    private MirrorDraw? _mirror;
    private readonly float[] _layerBuf = new float[CapM * 16], _mirrorBuf = new float[CapM * 16];

    /// <summary>The mirrors' puffs: every live puff in their reach, drawn as the main view draws it (SmokeLayer.MirrorPuff).</summary>
    private int MirrorPuffs(System.Numerics.Vector3 org)
    {
        if (SmokeLayer.MirrorEye() is not { } eye) return 0;
        int n = 0;
        for (int i = 0; i < CapM; i++)
        {
            ref var p = ref _mp[i];
            if (!p.Live) continue;
            var at = new Vector3((float)(p.X - org.X), (float)(p.Y - org.Y), -(float)(p.Z - org.Z));
            var (lf, size, dens) = Young(p);
            dens *= SmokeFade.Retire(p.Gone);
            if (SmokeLayer.MirrorPuff(_mirrorBuf, n * 16, at, size, lf, dens, p.Dark, p.Seed, p.Far ? SmokeWindow.WreckFar : SmokeWindow.ModernTrailFar, eye)) n++;
        }
        return n;
    }
    /// <summary>A puff as drawn: its shader age, size and density. It grows slowly the whole of its life and fades out over the last of it (SmokeFade).</summary>
    private static (float Life, float Size, float Dens) Young(in MPuff p)
    {
        float lf = p.Age / p.Life;
        return (lf, SmokeFade.Size(p.Start, p.End, lf), p.Dens * SmokeFade.Out(lf));
    }

    // ---- the rebuilt smoke: every source feeds the one field of parcels, the layer draws it ----
    /// <summary>The rebuilt smoke's parcels (the puffs' pools stay empty while it is on).</summary>
    public SmokeField Field { get; } = new();
    /// <summary>The smoke layer is there to draw the rebuilt smoke (not on the Compatibility renderer, which keeps the puffs).</summary>
    public static bool Rebuilt => SmokeLayer.Active && FireSmoke.On;
    private readonly float[] _fieldBuf = new float[SmokeField.Capacity * SmokeField.Floats];
    private int _fieldStat, _wreckThin;

    /// <summary>The field's step for the frame, and its parcels handed to the smoke layer.</summary>
    private void StepField(double dt)
    {
        Field.Step((float)dt);
        var cam = GetViewport().GetCamera3D();
        if (cam is null) { SmokeLayer.SubmitField(_fieldBuf, 0); return; }
        var org = Origin();
        float tanHalf = MathF.Tan(Mathf.DegToRad(cam.Fov) * 0.5f), aspect = GetViewport().GetVisibleRect().Size.Aspect();
        // no draw distance of its own: out to the view's far limit; under the scene's distance fog (Visibility Range) it goes with the fog
        SmokeLayer.FogRange = cam.Far switch
        {
            I76.Formats.Imaging.DrawDistance.OriginalClip => (I76.Formats.Imaging.DrawDistance.FogBegin, I76.Formats.Imaging.DrawDistance.FogEnd),
            _ => null,
        };
        int n = Field.Fill(_fieldBuf, org, Coords.ToGame(cam.GlobalPosition) + org, cam.Far, tanHalf, aspect);
        SmokeLayer.SceneLight = SceneLight;
        SmokeLayer.SubmitField(_fieldBuf, n);
        if (Stats && (_fieldStat++ % 120) == 0) GD.Print(Field.Line());
    }

    /// <summary>A rocket's trail for the field (RocketSmoke): <paramref name="metres"/> of it at <paramref name="at"/> (game axes).</summary>
    /// <summary>Its parcels are all of one <paramref name="size"/> (the trail's scale, widened with their spacing: SmokeRules.TrailLay), so they overlap evenly.</summary>
    public static void TrailPuff(System.Numerics.Vector3 at, System.Numerics.Vector3 vel, float metres, float size, float dens, bool soot, float age, System.Numerics.Vector3 stretch = default)
    {
        if (Current is not { _ready: true, _modern: true } s) return;
        s.Field.Emit(soot ? SmokeRules.SootTrail : SmokeRules.Trail, at, vel * 0.02f, mass: metres * dens, size: size, drag: 3f, age: age, even: true, stretch: stretch);
    }

    private readonly MultiMesh[] _slabMm = new MultiMesh[SlabFar.Length];
    private readonly float[][] _slabBuf = new float[SlabFar.Length][];
    private ShaderMaterial _matM = null!;
    private DirectionalLight3D? _sun;
    private readonly float[] _keyM = new float[CapM], _edge = new float[CapM];
    private static readonly bool Stats = System.Environment.GetEnvironmentVariable("I76_SMOKE_STATS") == "1";

    private readonly int[] _idxM = new int[CapM];
    private readonly List<(float Depth, int I)> _order = [];

    public override void _Ready()
    {
        Current = this;
        // 256 first differences of a periodic midpoint-displacement curve clamped to +-1, as steps of a few hundredths
        var c = new float[256];
        double amp = 1;
        for (int step = 128; step >= 1; step /= 2, amp *= 0.6)
            for (int i = 0; i < 256; i += step * 2)
                c[(i + step) % 256] = Math.Clamp((c[i] + c[(i + step * 2) % 256]) / 2 + (float)((_rng.NextDouble() - 0.5) * amp), -1f, 1f);
        float mx = 1e-6f;
        for (int i = 0; i < 256; i++) { _noise[i] = c[(i + 1) % 256] - c[i]; mx = MathF.Max(mx, MathF.Abs(_noise[i])); }
        for (int i = 0; i < 256; i++) _noise[i] *= 0.05f / mx;

        var atlas = BuildAtlas(out var cell);
        _mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/damage_smoke.gdshader") };
        if (atlas is not null)
        {
            _mat.SetShaderParameter("atlas_near", atlas);
            _mat.SetShaderParameter("atlas_lin", atlas);
            _mat.SetShaderParameter("texel", new Vector2(cell.X, cell.Y));
            _have1997 = true;
        }
        _ready = Held != 0;
        _mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true,
            Mesh = new QuadMesh { Size = Vector2.One, Material = _mat }, InstanceCount = CapModern, VisibleInstanceCount = 0,
        };
        AddChild(new MultiMeshInstance3D { Multimesh = _mm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 1000, Name = "Puffs" });
        _matM = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/damage_smoke_modern.gdshader") };
        _matM.SetShaderParameter("noise_tex", Noise);
        _matM.SetShaderParameter("a_cap", 0.3f);   // without the smoke layer (SmokeLayer.Thin divides the density down where puffs pile up)
        var billow = new QuadMesh { Size = Vector2.One, Material = _matM };
        for (int k = 0; k < SlabFar.Length; k++)
        {
            _slabBuf[k] = new float[CapM * 16];
            _slabMm[k] = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true,
                Mesh = billow, InstanceCount = CapM, VisibleInstanceCount = 0,
            };
            AddChild(new MultiMeshInstance3D { Multimesh = _slabMm[k], CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 1000, Name = $"Billows{k}" });
        }
    }

    /// <summary>A small tiling fbm texture (R: the shader's coarse 3-octave fbm, G: the same from other cells), baked once so the puffs (and StaticFire's flames) sample it instead of hashing per pixel.</summary>
    internal static ImageTexture Noise => _noiseTex ??= BuildNoise();
    private static ImageTexture? _noiseTex;
    private static ImageTexture BuildNoise()
    {
        const int N = 256, Cells = 8;
        var rng = new Random(1976);
        var lat = new float[2][];
        for (int c = 0; c < 2; c++)
        {
            lat[c] = new float[3 * 32 * 32];   // lattices of 8, 16, 32 cells (period N)
            for (int i = 0; i < lat[c].Length; i++) lat[c][i] = (float)rng.NextDouble();
        }
        float Oct(int ch, int o, float u, float v)
        {
            int cells = Cells << o;
            float x = u * cells, y = v * cells;
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
            float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            float L(int xx, int yy) => lat[ch][o * 1024 + (yy % cells) * 32 + (xx % cells)];
            int x1 = x0 + 1, y1 = y0 + 1;
            return Mathf.Lerp(Mathf.Lerp(L(x0, y0), L(x1, y0), fx), Mathf.Lerp(L(x0, y1), L(x1, y1), fx), fy);
        }
        var data = new byte[N * N * 4];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float u = (x + 0.5f) / N, v = (y + 0.5f) / N;
                for (int c = 0; c < 2; c++)
                    data[(y * N + x) * 4 + c] = (byte)Math.Clamp((Oct(c, 0, u, v) * 0.5f + Oct(c, 1, u, v) * 0.3f + Oct(c, 2, u, v) * 0.2f) * 255f + 0.5f, 0f, 255f);
                data[(y * N + x) * 4 + 3] = 255;
            }
        return ImageTexture.CreateFromImage(Image.CreateFromData(N, N, false, Image.Format.Rgba8, data));
    }

    private ImageTexture? BuildAtlas(out Vector2I cell)
    {
        cell = default;
        if (Builder.Resolver is not { } res || Builder.Textures is not { } tf) return null;
        Image? img = null;
        // the 1997 look's puffs alone draw it: the originals' frames whatever a pack serves, as a start in that look or without a pack makes it
        for (int k = 0; k < 3; k++)
            for (int i = 0; i < 12; i++)
            {
                string n = $"{Kinds[k]}_{i / 4 + 1}0{i % 4 + 1}";
                if (res.FindByStem(n) is not { } m || tf.GetRgba(m) is not { } t) { GD.Print($"damage smoke: texture {n} not found"); return null; }
                if (img is null) { cell = new Vector2I(t.Width, t.Height); img = Image.CreateEmpty(cell.X * 12, cell.Y * 3, false, Image.Format.Rgba8); }
                if (t.Width != cell.X || t.Height != cell.Y) { GD.Print($"damage smoke: {n} is {t.Width}x{t.Height}, not {cell.X}x{cell.Y}"); return null; }
                img.BlitRect(Image.CreateFromData(t.Width, t.Height, false, Image.Format.Rgba8, t.Rgba), new Rect2I(0, 0, t.Width, t.Height), new Vector2I(i * cell.X, k * cell.Y));
            }
        if (img is null) return null;
        GD.Print($"damage smoke: atlas {img.GetWidth()}x{img.GetHeight()}");
        return ImageTexture.CreateFromImage(img);
    }

    /// <summary>The BDYB node's bounding box min z, the back end of the rear body section (the emitter's offset, raw in the car's frame).</summary>
    private float RearZ(CarNode car)
    {
        if (_minZ.TryGetValue(car.Definition, out var z)) return z;
        z = -2f;
        if (Builder.Assembler?.Assemble(car.Definition) is { } m && m.Parts.FirstOrDefault(p => p.NodeName.EndsWith("BDYB", StringComparison.OrdinalIgnoreCase)) is { } p && p.Mesh.Vertices.Length > 0)
            z = p.Mesh.Vertices.Min(v => v.Z);
        return _minZ[car.Definition] = z;
    }

    private readonly Dictionary<string, (float X, float Y, float Z, float Nose)> _engine = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The modern look's emitter in the car's raw frame: the front body section's (BDYF) top at its z centre, else the whole body's centre.</summary>
    private (float X, float Y, float Z, float Nose) EnginePoint(CarNode car)
    {
        if (_engine.TryGetValue(car.Definition, out var e)) return e;
        e = (0f, 1.1f, 0.8f, 1.9f);   // Nose: the body's front end (the radiator's steam, SmokeSources)
        if (Builder.Assembler?.Assemble(car.Definition) is { } m)
        {
            var part = m.Parts.FirstOrDefault(p => p.NodeName.EndsWith("BDYF", StringComparison.OrdinalIgnoreCase) && p.Mesh.Vertices.Length > 0);
            var src = part is null ? m.Parts.Where(p => p.NodeName.Contains("BDY", StringComparison.OrdinalIgnoreCase) && p.Mesh.Vertices.Length > 0).ToArray() : [part];
            if (src.Length == 0) src = m.Parts.Where(p => p.Mesh.Vertices.Length > 0).ToArray();
            float zmin = float.MaxValue, zmax = float.MinValue, ymin = float.MaxValue, ymax = float.MinValue;
            foreach (var p in src) foreach (var v0 in p.Mesh.Vertices) { var v = p.ToModel.Apply(v0); zmin = Math.Min(zmin, v.Z); zmax = Math.Max(zmax, v.Z); ymin = Math.Min(ymin, v.Y); ymax = Math.Max(ymax, v.Y); }
            if (zmin < zmax)
            {
                if (part is null) e = (0f, (ymin + ymax) / 2, (zmin + zmax) / 2, zmax);
                else
                {
                    // the hood: the highest the section reaches over its front third (a cab's roof, if BDYF has one, is further back)
                    float zf = zmin + 0.65f * (zmax - zmin), hy = ymin;
                    foreach (var v0 in part.Mesh.Vertices) { var v = part.ToModel.Apply(v0); if (v.Z >= zf) hy = Math.Max(hy, v.Y); }
                    e = (0f, hy, (zmin + zmax) / 2 + 0.15f * (zmax - zmin), zmax);
                }
            }
            }
        return _engine[car.Definition] = e;
    }

    private static int KindFor(float h) => VehicleDamage.SmokeStage(h);

    /// <summary>
    /// The log's line for a car whose smoke changes colour: only with I76_SMOKE_LOG=1 (a print in play cost the frame of the first
    /// hit that set a car smoking 62 ms on the editor binary).
    /// </summary>
    private void KindLine(CarNode car, float h, int kind)
    {
        if (KindLog) GD.Print($"damage smoke: {car.Name} at {car.GamePosition} health {h:0.00}, kind {kind} ({Kinds[kind]})");
    }

    private static readonly bool KindLog = System.Environment.GetEnvironmentVariable("I76_SMOKE_LOG") == "1";

    /// <summary>A kind of car's emitters found ahead (the model assembled for its body's extent): the first puff of a kind did it, 50 ms.</summary>
    public void Prepare(CarNode car)
    {
        EnginePoint(car);
        RearZ(car);
    }

    public override void _Process(double delta)
    {
        using var _view = Hitch.Time(Hitch.Phase.Views);
        if (!_ready) return;
        bool modern = Cars.Values.FirstOrDefault()?.Modern ?? true;
        if (modern != _modern) { _modern = modern; Array.Clear(_pool); Array.Clear(_mp); _carry.Clear(); _lvl.Clear(); _lastAt.Clear(); }
        if (modern) { _mm.VisibleInstanceCount = 0; ProcessModern(delta); return; }
        if (Field.Live > 0) { Field.Clear(); SmokeLayer.SubmitField(_fieldBuf, 0); }
        SmokeLayer.Submit(this, _layerBuf, 0, System.Numerics.Vector3.One);
        foreach (var f in _fires) f?.Set(false, false);   // the 1997 look: the original's own flame planes
        HideBillows();
        if (!_have1997) return;
        _mat.SetShaderParameter(ShaderNames.Modern, modern);
        _mat.SetShaderParameter(ShaderNames.SceneLight, SceneLight);
        int cap = modern ? CapModern : Cap1997;
        // the original ran this once a frame, and its frame was the sim step: so once a sim tick, with the tick as dt
        int steps = SimClock.Take(ref _lastTick);
        double dt = SimClock.Tick;
        float life = modern ? (float)ModernLife : Life1997;
        for (int step = 0; step < steps; step++)
        {
            foreach (var (v, car) in Rehearsing ? NoCars : Cars)
            {
                if (!IsInstanceValid(car) || !car.IsInsideTree() || !car.IsVisibleInTree()) continue;
                if (Combat_IsDead(v) || (Held ?? v.Health?.GaugeFraction() ?? 1f) is var h && h >= 0.75f) { _kindOf.Remove(car); continue; }
                int kind = KindFor(h);
                if (!_kindOf.TryGetValue(car, out int was) || was != kind) { _kindOf[car] = kind; KindLine(car, h, kind); }
                int n;
                if (modern) { double c = _carry.GetValueOrDefault(car) + dt * ModernRate; n = (int)c; _carry[car] = c - n; }
                else n = 2;
                for (int i = 0; i < n; i++) Spawn(car, v, kind, cap);
            }

            // move and age every puff: per frame in 1997 (the original's per-frame dt), per second in the modern look
            float ageStep = modern ? (float)dt : 1f;
            for (int i = 0; i < cap; i++)
            {
                ref var p = ref _pool[i];
                if (!p.Live) continue;
                if (p.Age >= life) { p.Live = false; continue; }
                p.PX = p.X; p.PY = p.Y; p.PZ = p.Z;   // where it was at the last tick, to draw it between the two
                p.X += dt * p.Vx; p.Y += dt * p.Vy; p.Z += dt * p.Vz;
                float k = 2f * (float)dt, s = p.S;
                float s2 = k >= 0 && k <= 0.95f && MathF.Abs(p.Target - s) >= 0.005f ? s + k * (p.Target - s) : p.Target;
                float n = _noise[++_noiseAt & 0xff] * (modern ? (float)dt * 30f : 1f);
                p.Vx += p.Dx * (s2 - s) + n; p.Vy += p.Dy * (s2 - s) + n; p.Vz += p.Dz * (s2 - s) + n;
                p.S = s2;
                p.Age += ageStep;
            }
        }
        Draw(modern, cap, life);
    }

    private void ProcessModern(double delta)
    {
        double dt = Math.Min(delta, 0.25);
        _clock += dt;
        _matM.SetShaderParameter(ShaderNames.SceneLight, SceneLight);
        SweepHints();   // (the hints of fire the last frame's cars did not ask for again go out)
        foreach (var (v, car) in Rehearsing ? NoCars : Cars)
        {
            if (!IsInstanceValid(car) || !car.IsInsideTree() || !car.IsVisibleInTree()) continue;
            // component smoke (SmokeSources, under the rebuilt smoke): the car smokes from what is damaged, not by its gauge
            if (Rebuilt && Held is null)
            {
                if (Combat_IsDead(v)) _track.Remove(car);
                else PartsOf(car, v, (float)dt, SmokeSources.On);
                if (SmokeSources.On) { _kindOf.Remove(car); _lvl.Remove(car); _lastAt.Remove(car); continue; }
            }
            if (Combat_IsDead(v) || (Held ?? v.Health?.GaugeFraction() ?? 1f) is var h && h >= 0.75f) { _kindOf.Remove(car); _lvl.Remove(car); _lastAt.Remove(car); continue; }
            int kind = KindFor(h);
            if (!_kindOf.TryGetValue(car, out int was) || was != kind) { _kindOf[car] = kind; KindLine(car, h, kind); }
            var st = _lvl.TryGetValue(car, out var q) ? q : (kind, 0.0);
            st.Level = Mathf.MoveToward(st.Level, kind, (float)dt);   // a band to the next in about a second
            float L = st.Level;
            float rate = (L < 1 ? Mathf.Lerp(16f, 30f, L) : Mathf.Lerp(30f, 70f, L - 1)) * RateMul;   // half the puffs, 1.3x the size, denser: the same look for half the fill
            // the stream comes in clumps, not a band: the rate swells and ebbs, more deeply for black
            double tt = _clock + car.GetInstanceId() % 97;
            float clump = 1f + Mathf.Clamp(L - 0.5f, 0f, 1f) * 0.9f * (float)(Math.Sin(tt * 2.9) * Math.Sin(tt * 1.3 + 1));
            // a moving car lays its puffs by distance driven (the drawn path), so the trail is a stream at any speed and
            // frame rate; the time rate keeps a parked car smoking
            var here = Coords.ToGame(car.GlobalPosition) + Origin();
            var last = _lastAt.TryGetValue(car, out var w0) ? w0 : here;
            if (SmokeAudit.On && (here - last).Length() > SmokeAudit.Jump) SmokeAudit.Log($"damage smoke of {car.Name}: the car moved {(here - last).Length():0} m in a frame ({last} -> {here})");
            // a jump (the drawn car came from somewhere else at once) lays no trail along its way
            var (was0, driven) = DrawnJump.Trail(last, here);
            _lastAt[car] = here;
            float spacing = Mathf.Lerp(StreamSpacing, StreamSpacing * 0.55f, Mathf.Clamp(L / 2f, 0f, 1f)) * (1f + 3f * Math.Max(0f, _liveM / (float)SmokeLinger.Pool(CapBase) - 0.4f));
            st.Carry += Math.Max(dt * rate * Math.Max(clump, 0.05f), Math.Min(driven, 60f) / spacing * Math.Max(clump, 0.7f));
            int n = Math.Min((int)st.Carry, 12); st.Carry -= (int)st.Carry;
            _lvl[car] = st;
            // [port] own_smoke=engine: the player's own car, seen from the cockpit, smokes from the original's point behind it unless its engine is damaged
            bool rear = OwnSmoke.FromRear(OwnSmoke.On, car == Voice3D.PlayerCar?.Invoke(), Voice3D.InCockpit?.Invoke() == true, OwnSmoke.EngineDamaged(v.Health));
            if (KindLog && car == Voice3D.PlayerCar?.Invoke() && rear != _ownRear) GD.Print($"damage smoke: own car from {(rear ? "behind it" : "the engine bay")}, health {h:0.00}, engine {v.Health?.Engine?.Ratio ?? 1f:0.00}");
            if (car == Voice3D.PlayerCar?.Invoke()) _ownRear = rear;
            // the puffs are spread along the path drawn since the last frame, oldest furthest back
            for (int i = 0; i < n; i++)
            {
                float f = (i + 0.5f) / n;
                SpawnModern(car, v, L, driven > 0.01f ? 0f : (float)(dt * f), (was0 - here) * (1f - f), rear);
            }
        }
        StaticSmokers(dt);
        int liveM = 0;
        for (int i = 0; i < CapM; i++)
        {
            ref var p = ref _mp[i];
            if (!p.Live) continue;
            // taken back by the pool: faded out over SmokeFade.RetireSeconds, then gone
            if (p.Gone > 0f && (p.Gone -= (float)dt) <= 0f) { p.Live = false; continue; }
            if ((p.Age += (float)dt) >= p.Life) { p.Live = false; continue; }
            liveM++;
            float lf = p.Age / p.Life;
            // rises and slows, and the car's push bleeds off into the wind: the trail streams back
            float up = 2.0f * p.Lift * (1f - lf) * (1f - lf);
            p.Vy += (up - p.Vy) * Math.Min(1f, 1.2f * (float)dt);
            float k = Math.Min(1f, (p.Brief ? GunSmoke.Drag : 0.9f) * (float)dt);
            p.Vx += (Wind.X - p.Vx) * k; p.Vz += (Wind.Z - p.Vz) * k;
            if (p.Brief) p.Vy += (0.3f - p.Vy) * k;   // a gun's puff: the air holds it, a little warm rise
            p.X += dt * p.Vx; p.Y += dt * p.Vy; p.Z += dt * p.Vz;
        }
        _liveM = liveM;
        // the pool near full: the puffs the ring reaches next fade out now, so no puff is cut short while it shows
        int pool = SmokeLinger.Pool(CapBase);
        if (SmokeFade.Crowded(liveM, pool))
            for (int k = 0, at = _mnext % pool; k < SmokeFade.RetireAhead(pool); k++, at = (at + 1) % pool)
                if (_mp[at].Live && _mp[at].Gone <= 0f) { _mp[at].Gone = SmokeFade.RetireSeconds; _retired++; }
        if (Stats && (_poolStatN++ % 120) == 0) GD.Print($"smoke pool: {liveM} of {pool} ({100f * liveM / pool:0}%), retired so far {_retired}, faint puffs given way {_stolen}");
        if (Rebuilt || Field.Live > 0) StepField(dt);
        DrawModern();
    }

    private int _retired, _stolen, _poolStatN;   // I76_SMOKE_STATS: puffs the pool faded out to make room, faint puffs taken at once for want of a slot
    private readonly Dictionary<int, double> _staticCarry = [];
    private bool[] _smokerOn = [];
    private float _fireShare = 1f;   // the rebuilt smoke: a scenery fire's share of a wreck's smoke (SmokeRules.Smoker) while its parcels are made

    /// <summary>How far from the eye a burning scenery wreck smokes under the rebuilt smoke: the view's far limit, but no further than a few kilometres (a column 20 m high is under a pixel beyond).</summary>
    public static float SmokerReach(float cameraFar) => MathF.Min(cameraFar * 1.05f, 6000f);

    /// <summary>
    /// A fire that has been burning: the smoke it laid over the smoke's life, as a few dozen parcels of every age grown to that age
    /// (SmokeField.Emit's grown), each holding its stretch of the fire's steady output.
    /// </summary>
    private void Prewarm(System.Numerics.Vector3 at, float lift)
    {
        var src = SmokeRules.Wreck with { Rise = SmokeRules.Wreck.Rise * lift / 1.3f };
        float life = SmokeRules.LifeSeconds, rate = 70f * RateMul * 2.5f * SmokeRules.Smoker;   // the legacy puffs a second, each of the source's mass
        const int N = 48;
        for (int k = 0; k < N; k++)
        {
            // ages spaced evenly in their square root: more young parcels (the column) than old (the wide layer)
            float a0 = life * 0.95f * (k / (float)N) * (k / (float)N), a1 = life * 0.95f * ((k + 1f) / N) * ((k + 1f) / N);
            Field.Emit(src, at + new System.Numerics.Vector3((float)(_rng.NextDouble() - 0.5), 0.3f * (float)_rng.NextDouble(), (float)(_rng.NextDouble() - 0.5)), default,
                mass: rate * (a1 - a0), age: 0.5f * (a0 + a1), grown: true);
        }
    }
    private StaticFire?[] _fires = [];
    private const float FireReach = StaticFire.Reach, SmokeReach = SmokeWindow.WreckFar;
    private const int FireLights = 3;
    private const float EmberReach = 60f;

    /// <summary>
    /// The burning scenery wrecks (akwreck2, T15 and others): the original draws their smoke as sprite planes in the model,
    /// which the modern look leaves out (ScenerySpawner); this is the black band of the damage smoke from the same point.
    /// Only those within reach of the camera spawn.
    /// </summary>
    private void StaticSmokers(double dt)
    {
        if (Builder.Scenery is not { } scn || scn.Smokers.Count == 0 || GetViewport().GetCamera3D() is not { } cam) return;
        var org = Origin();
        var camG = Coords.ToGame(cam.GlobalPosition) + org;
        float lift = Math.Max(1f, scn.SmokeExtent.Height / 6f);   // the ordinary puff column is about 6 m: reach the original's planes' height
        if (_fires.Length != scn.Smokers.Count) _fires = new StaticFire?[scn.Smokers.Count];
        // the fires: within reach of the camera, the nearest few lit
        var near = new List<(float D2, int I)>();
        for (int i = 0; i < scn.Smokers.Count; i++)
        {
            float d2 = System.Numerics.Vector3.DistanceSquared(scn.Smokers[i], camG);
            if (d2 <= FireReach * FireReach) near.Add((d2, i));
            else _fires[i]?.Set(false, false);
        }
        near.Sort((a, b) => a.D2.CompareTo(b.D2));
        StaticFire.SceneLight = SceneLight;
        for (int r = 0; r < near.Count && scn.FlameExtent.Height > 0 && WreckFire.Enabled; r++)
        {
            int i = near[r].I;
            if (_fires[i] is null) { _fires[i] = new StaticFire(scn.FlameExtent.Height, scn.FlameExtent.Width) { Name = $"StaticFire{i}" }; AddChild(_fires[i]); }
            _fires[i]!.Position = Coords.ToGodot(scn.Smokers[i] - org);
            _fires[i]!.Set(true, r < FireLights, near[r].D2 < EmberReach * EmberReach);
        }
        bool rebuilt = Rebuilt;
        if (_smokerOn.Length != scn.Smokers.Count) _smokerOn = new bool[scn.Smokers.Count];
        for (int i = 0; i < scn.Smokers.Count; i++)
        {
            var at = scn.Smokers[i];
            // the rebuilt smoke has no draw distance: a fire smokes out to past the view's far limit, and one coming into that reach
            // starts with the smoke it would have laid already (Prewarm), so its column never grows from nothing in sight
            float reach = rebuilt ? SmokerReach(cam.Far) : SmokeReach;
            if (System.Numerics.Vector3.DistanceSquared(at, camG) > reach * reach) { _smokerOn[i] = false; continue; }
            if (rebuilt && !_smokerOn[i]) Prewarm(at + new System.Numerics.Vector3(0, scn.FlameExtent.Height * 0.8f, 0), lift);
            _smokerOn[i] = true;
            double c = _staticCarry.GetValueOrDefault(i) + dt * 70f * RateMul * 2.5;
            int n = (int)c; _staticCarry[i] = c - n;
            _fireShare = SmokeRules.Smoker;
            for (int k = 0; k < n; k++) SpawnModern(at + new System.Numerics.Vector3(0, scn.FlameExtent.Height * 0.8f, 0), System.Numerics.Vector3.Zero, 2f, 0f, lift);   // from the flames' tips, out of the fire's own soot
            _fireShare = 1f;
        }
    }

    private void SpawnModern(CarNode car, I76.Sim.Vehicles.Vehicle v, float level, float back, System.Numerics.Vector3 shift = default, bool rear = false)
    {
        float r1 = (float)_rng.NextDouble(), r2 = (float)_rng.NextDouble(), r3 = (float)_rng.NextDouble();
        float ox, oy, oz;
        if (rear)
        {
            // the original's point (Spawn): 1 m behind the rear body section, 1.2 to 1.7 m up, its scatter narrowed as the engine bay's
            ox = (r1 - 0.5f) * Scatter; oz = RearZ(car) - 1f + (r2 - 0.5f) * Scatter; oy = 1.2f + 0.5f * r3;
        }
        else
        {
            var eng = EnginePoint(car);   // modern look: from the car's engine bay, just above the hood (the 1997 look keeps the original's rear emitter)
            ox = eng.X + (r1 - 0.5f) * 0.6f * Scatter; oz = eng.Z + (r2 - 0.5f) * 0.5f * Scatter; oy = eng.Y + 0.1f + 0.3f * r3;
        }
        EmitModern(Coords.ToGame(car.GlobalTransform * new Vector3(ox, oy, -oz)) + Origin() + shift, v.Vel, level, back, 1f);
    }

    /// <summary>The floating origin in game axes as the current smoke has it (Adopt's places are in game axes).</summary>
    public static System.Numerics.Vector3 OriginNow => Current?.Origin() ?? default;

    /// <summary>The smoke being drawn in the current mission, for the burning wrecks (WreckFire) to feed.</summary>
    public static DamageSmoke? Current { get; private set; }
    private readonly Dictionary<object, double> _burnCarry = [];

    /// <summary>
    /// A burning wreck's smoke, when the smoke layer draws it capped (SmokeLayer.cs): black puffs from <paramref name="at"/>
    /// (Godot world), <paramref name="amount"/> (0..1) of the full rate, the same as a burning building's. Otherwise the
    /// wreck's own particles draw it and this does nothing.
    /// </summary>
    public bool Burn(object key, Vector3 at, float amount, double dt, float spread, float lift = 1.3f, System.Numerics.Vector3 vel = default, float width = 0f)
    {
        if (!SmokeLayer.Active || !_modern || !_ready) return false;
        _burnWidth = width;
        try { return BurnNow(key, at, amount, dt, spread, lift, vel); } finally { _burnWidth = 0f; }
    }

    // the width of the fire a wreck's parcels leave (Burn's width; 0: the wreck source's own size)
    private float _burnWidth;

    /// <summary>
    /// A wreck's smoke source for a fire <paramref name="width"/> m wide (0: as it is): the parcel starts a third of the width in
    /// scale (its soft ball then about as wide as the fire) and its own burst is smaller by as much, never more than the
    /// source's own; the smoke it holds is the same, so a narrow fire's column is narrower and blacker, not thinner.
    /// </summary>
    public static SmokeSource WreckOf(float width, float lift)
    {
        var src = SmokeRules.Wreck with { Rise = SmokeRules.Wreck.Rise * lift / 1.3f };
        if (width <= 0f) return src;
        float size = Math.Clamp(width / 3f, 0.15f, src.Size);
        return src with { Size = size, Burst = src.Burst * size / src.Size };
    }

    private bool BurnNow(object key, Vector3 at, float amount, double dt, float spread, float lift, System.Numerics.Vector3 vel)
    {
        var g = Coords.ToGame(at) + Origin();
        spread *= Scatter;   // a narrow column at the fire
        var was = _burnLast.TryGetValue(key, out var l) ? l : g;
        _burnLast[key] = g;
        float speed = new System.Numerics.Vector2(vel.X, vel.Z).Length();
        if (Rebuilt && speed > TrailSpeed && (was - g).Length() < 50f) return BurnTrail(key, g, was, vel, speed, amount, dt, spread, lift);
        double c = _burnCarry.GetValueOrDefault(key) + dt * 70f * RateMul * 2.5 * amount;
        int n = (int)c; _burnCarry[key] = c - n;
        for (int k = 0; k < n; k++) SpawnModern(g + new System.Numerics.Vector3((float)(_rng.NextDouble() - 0.5) * spread, 0, (float)(_rng.NextDouble() - 0.5) * spread), System.Numerics.Vector3.Zero, 2f, 0f, lift);
        return true;
    }

    private readonly Dictionary<object, System.Numerics.Vector3> _burnLast = [];

    /// <summary>A burning car under way (m/s, its source's speed over the ground) lays its smoke as a trail, not as a column's billows.</summary>
    public const float TrailSpeed = 2f;

    /// <summary>
    /// A moving fire's smoke (the rebuilt smoke): the wreck's parcels at the same smoke a second, laid along the way driven since the
    /// last frame and born stretched along it (SmokeRules.Stretch) so they join into one trail at any speed, as the component
    /// smoke's streams do; a parked fire keeps its column of distinct billows (Burn).
    /// </summary>
    private bool BurnTrail(object key, System.Numerics.Vector3 g, System.Numerics.Vector3 was, System.Numerics.Vector3 vel, float speed, float amount, double dt, float spread, float lift)
    {
        var src = WreckOf(_burnWidth, lift);
        float rate = TrailRate(70f * RateMul * 2.5f * amount / SmokeRules.WreckShare, speed, src.Size);
        double c = _burnCarry.GetValueOrDefault(key) + dt * rate;
        int n = Math.Min((int)c, 24); _burnCarry[key] = c - (int)c;
        if (n == 0) return true;
        var dir = new System.Numerics.Vector3(vel.X, 0f, vel.Z) / speed;
        float stretch = SmokeRules.Stretch(speed / rate, src.Size);
        var lag = dir * SmokeRules.StretchBack(src.Size, stretch);
        // (the smoke of the frame shared out among the parcels laid: the same smoke a second as parked)
        float mass = SmokeRules.WreckShare * _fireShare * (70f * RateMul * 2.5f * amount / SmokeRules.WreckShare) / rate;
        for (int k = 0; k < n; k++)
        {
            float f = (k + 0.5f) / n, r1 = (float)_rng.NextDouble(), r2 = (float)_rng.NextDouble(), r3 = (float)_rng.NextDouble();
            var p = g + (was - g) * (1f - f) - lag + new System.Numerics.Vector3((r1 - 0.5f) * spread, 0.3f * r3, (r2 - 0.5f) * spread);
            Field.Emit(src, p, new System.Numerics.Vector3(vel.X * 0.15f + (r1 - 0.5f) * 0.6f, 0f, vel.Z * 0.15f + (r2 - 0.5f) * 0.6f), mass: mass, stretch: dir * stretch);
        }
        return true;
    }

    /// <summary>
    /// A moving fire's parcels a second: its column's <paramref name="rate"/>, and at least enough that a parcel of
    /// <paramref name="size"/> is laid every <see cref="SmokeRules.TrailGap"/> sizes of the way (the trail's spacing), at most 40.
    /// </summary>
    public static float TrailRate(float rate, float speed, float size) => Math.Clamp(MathF.Max(rate, speed / (SmokeRules.TrailGap * MathF.Max(size, 0.1f))), 0.5f, 40f);

    /// <summary>
    /// A firing gun's puff (GunSmoke), one a round: at <paramref name="at"/> (game axes), leaving with <paramref name="vel"/>, light grey-white,
    /// its size, density and life from <paramref name="g"/>, <paramref name="age"/> s old already (a round fired earlier in the frame). Its life
    /// is Smoke Linger's as every puff's (SmokeLinger.Factor): it grows and fades out with it. Always made: a full pool gives up its faintest puff (Slot).
    /// </summary>
    public static bool GunPuff(System.Numerics.Vector3 at, System.Numerics.Vector3 vel, GunSmoke.Puff g, float age = 0f, System.Numerics.Vector3 stretch = default, float leaving = 0f)
    {
        if (Current is not { _ready: true, _modern: true } s) return false;
        if (Rebuilt) { s.Field.Emit(SmokeRules.Gun(g.Start, g.Final, g.Dens), at, vel, drag: GunSmoke.Drag, age: age, stretch: stretch, leaving: leaving); return true; }
        ref var p = ref s._mp[s.Slot(SmokeLinger.Pool(CapBase))];
        float r1 = (float)s._rng.NextDouble(), r2 = (float)s._rng.NextDouble(), r3 = (float)s._rng.NextDouble();
        p = new MPuff
        {
            Live = true, Brief = true, X = at.X, Y = at.Y, Z = at.Z, Vx = vel.X, Vy = vel.Y, Vz = vel.Z, Age = age,
            Start = g.Start, End = g.Final * (0.85f + 0.3f * r2) / SmokeFade.Grow, Dens = g.Dens, Dark = 0f, Seed = r3, Lift = 0f,
            Life = g.Life * (0.85f + 0.3f * r1) * SmokeLinger.Factor,
        };
        return true;
    }

    /// <summary>
    /// A slot for a new puff in a pool of <paramref name="pool"/>: the next free slot. With none free in reach (a long fight at a long
    /// linger), the faintest puff there gives way, one the pool is already fading out first: a new puff, a shot's, is never dropped.
    /// </summary>
    private int Slot(int pool)
    {
        _mnext %= pool;
        int at = _mnext, pick = -1;
        float faintest = float.MaxValue;
        for (int tries = 0; tries < 256; tries++, at = (at + 1) % pool)
        {
            ref var q = ref _mp[at];
            if (!q.Live) { pick = at; break; }
            float shown = q.Gone > 0f ? -1f : q.Dens;
            if (shown < faintest) { faintest = shown; pick = at; }
        }
        if (_mp[pick].Live) _stolen++;
        _mnext = (pick + 1) % pool;
        return pick;
    }

    /// <summary>
    /// An explosion's smoke taken on by the rebuilt smoke as its sprite fades (ModernFx): a parcel of the blast's, its smoke by the
    /// sprite's area (as dark, as large, rising on as a fire's smoke does; SmokeRules.BlastOf). <paramref name="at"/> and
    /// <paramref name="vel"/> in game axes; <paramref name="size"/> as the sprite was last drawn; it waits <paramref name="wait"/> s
    /// unseen, then shows over <paramref name="fadeIn"/> s. Nothing without the rebuilt smoke (the sprite is the smoke) or in the 1997 look.
    /// </summary>
    public static void Adopt(System.Numerics.Vector3 at, System.Numerics.Vector3 vel, float size, float dark, float wait, float fadeIn, float blast)
    {
        if (!Rebuilt || Current is not { _ready: true, _modern: true } f) return;
        f.Field.Emit(SmokeRules.BlastOf(blast > 0f ? blast : size / 2f, dark), at, new System.Numerics.Vector3(vel.X, 0f, vel.Z), mass: size * size, size: size, delay: wait, fadeIn: fadeIn);
        if (Stats && f._blastTold++ < 12) GD.Print($"smoke blast: a ball of {SmokeRules.Blast.Mass * size * size:0.0} m2, size {SmokeRules.Blast.Size * size:0.0} m, dark {dark:0.00}, handed on in {wait:0.0} s over {fadeIn:0.0} s");
    }

    private int _blastTold;
    private System.Numerics.Vector3? _groundColour;

    /// <summary>The mission's ground colour: its ground texture's mean (the original's texels, read on the CPU), once.</summary>
    private System.Numerics.Vector3 GroundColour() => _groundColour ??=
        Builder.GroundTexture is { } member && Builder.Textures?.GetRgba(member) is { } t ? SmokeDust.Mean(t.Rgba) : SmokeDust.Fallback;

    /// <summary>The dust's colour on ground of that grip (the ground's, a little lighter), under the rebuilt smoke; null otherwise (the effects keep their own).</summary>
    public static System.Numerics.Vector3? DustColourAt(float grip) =>
        Rebuilt && Current is { _ready: true, _modern: true } s ? SmokeDust.DustColour(SmokeDust.GroundColour(s.GroundColour(), grip)) : null;

    /// <summary>
    /// The dust cloud of a rocket's or shell's burst on the ground at <paramref name="at"/> (game axes), of that blast
    /// <paramref name="size"/>, under the rebuilt smoke (SmokeDust): in the ground's colour there (the mission's ground, or a paved
    /// surface's grey by its <paramref name="grip"/>).
    /// </summary>
    public static void Dust(System.Numerics.Vector3 at, float grip, float size)
    {
        if (!Rebuilt || Current is not { _ready: true, _modern: true } s) return;
        var ground = SmokeDust.GroundColour(s.GroundColour(), grip);
        var src = SmokeDust.Rocket(ground, size, 1f);
        for (int k = 0; k < SmokeDust.RocketParcels; k++)
        {
            float a = (float)s._rng.NextDouble() * MathF.Tau, r = (float)s._rng.NextDouble() * 0.5f * size;
            s.Field.Emit(src, at + new System.Numerics.Vector3(MathF.Cos(a) * r, 0.3f + 0.2f * k, MathF.Sin(a) * r), new System.Numerics.Vector3(MathF.Cos(a) * 1.5f, 2.5f, MathF.Sin(a) * 1.5f), drag: 1.5f, delay: 0.15f * k, fadeIn: 0.4f);
        }
        if (Stats) GD.Print($"smoke dust: a burst of size {size:0.0} at {at}, ground colour {ground} (the mission's {s.GroundColour()}, texture {s.Builder.GroundTexture ?? "none"})");
    }

    /// <summary>The wreck is done: forget its carry.</summary>
    public void Extinguish(object key) => _burnCarry.Remove(key);

    /// <summary>Every puff gone at once: the rehearsal of a burning wreck behind the loading card leaves none of its smoke to rise from a whole car.</summary>
    public void Clear()
    {
        Array.Clear(_pool); Array.Clear(_mp); _burnCarry.Clear(); _liveM = 0;
        Field.Clear();
        SmokeLayer.SubmitField(_fieldBuf, 0);
        if (_ready) { SmokeLayer.Submit(this, _layerBuf, 0, System.Numerics.Vector3.One); HideBillows(); _mm.VisibleInstanceCount = 0; }   // and what was handed to the layer, which would show for one more frame
    }

    /// <summary>A burning wreck's puff (a scenery wreck's, a dead car's): drawn as far as the wreck's own fire, not the cars' trails' 150 m.</summary>
    private void SpawnModern(System.Numerics.Vector3 at, System.Numerics.Vector3 vel, float level, float back, float lift)
    {
        var j = new System.Numerics.Vector3(((float)_rng.NextDouble() - 0.5f) * Scatter, 0.3f * (float)_rng.NextDouble(), ((float)_rng.NextDouble() - 0.5f) * Scatter);
        EmitModern(at + j, vel, level, back, lift, far: true);
    }

    private void EmitModern(System.Numerics.Vector3 g, System.Numerics.Vector3 vel, float level, float back, float lift, bool far = false)
    {
        float r1 = (float)_rng.NextDouble(), r2 = (float)_rng.NextDouble(), r3 = (float)_rng.NextDouble(), r4 = (float)_rng.NextDouble(), r5 = (float)_rng.NextDouble();
        if (Rebuilt)
        {
            // the rebuilt smoke: a parcel of the source's (a wreck's fire, or the gauge's band when the component smoke is off), a little of the car's velocity with it
            // a fire's column is few, distinct billows: one parcel for every WreckShare of the legacy puffs, holding their smoke
            if (far && ++_wreckThin % SmokeRules.WreckShare != 0) return;
            var src = far ? WreckOf(_burnWidth, lift) : level < 0.5f ? SmokeRules.DamageWhite : level < 1.5f ? SmokeRules.DamageGrey : SmokeRules.DamageBlack;
            Field.Emit(src, new System.Numerics.Vector3(g.X - vel.X * back, g.Y, g.Z - vel.Z * back), new System.Numerics.Vector3(vel.X * 0.15f + (r4 - 0.5f) * 0.6f, 0f, vel.Z * 0.15f + (r5 - 0.5f) * 0.6f), mass: far ? SmokeRules.WreckShare * _fireShare : 1f);
            return;
        }
        float dens = (level < 1 ? Mathf.Lerp(0.3f, 0.6f, level) : Mathf.Lerp(0.6f, 0.5f, level - 1)) * 1.4f;
        float sizeMul = level < 1 ? Mathf.Lerp(0.7f, 1f, level) : Mathf.Lerp(1f, 1.3f, level - 1);
        sizeMul *= SizeBoost * (1f + 0.5f * (lift - 1f) / 1.6f);
        // the next free slot, else the faintest gives way (Slot); the oldest recycled once the linger's share of the pool is full
        ref var p = ref _mp[Slot(SmokeLinger.Pool(CapBase))];
        // only a little of the car's velocity: the rest it leaves behind. Spawned along the frame's travel
        p = new MPuff
        {
            Live = true, Far = far, X = g.X - vel.X * back, Y = g.Y, Z = g.Z - vel.Z * back,
            Vx = vel.X * 0.15f + (r4 - 0.5f) * 0.8f * Scatter, Vy = (1.2f + r5) * lift, Vz = vel.Z * 0.15f + (r5 - 0.5f) * 0.8f * Scatter,
            Life = 2f + 2f * r1 * r4 + 1.2f * r2 * (level / 2f), End = (1.6f + 2.6f * r2 * r2 + 0.6f * r4) * sizeMul, Dens = dens, Lift = lift,
            Dark = level < 1 ? level * 0.4f : Mathf.Lerp(0.4f, 1f, Mathf.Clamp((level - 1f), 0f, 1f)), Seed = r3, Start = 0.8f,
        };
        // Smoke Linger: the whole life longer, so it swells and erodes away over the longer time
        p.Life = Math.Min(p.Life, 4f) * SmokeLinger.Factor;
    }

    private void HideBillows() { foreach (var m in _slabMm) m.VisibleInstanceCount = 0; }

    public override void _ExitTree()
    {
        SmokeLayer.Release(this);
        SmokeLayer.SubmitField(_fieldBuf, 0);
        if (Current == this) Current = null;
    }

    private void DrawModern()
    {
        var cam = GetViewport().GetCamera3D();
        if (cam is null) { HideBillows(); SmokeLayer.Submit(this, _layerBuf, 0, System.Numerics.Vector3.One); return; }
        var ct = cam.GlobalTransform;
        var org = Origin();
        _sun ??= SceneSun.Of(this);
        var toSun = _sun is null ? new Vector3(0.3f, 0.8f, 0.5f) : _sun.GlobalTransform.Basis.Z;
        _matM.SetShaderParameter(ShaderNames.SunView, ct.Basis.Inverse() * toSun);
        int cnt = 0;
        for (int i = 0; i < CapM; i++)
        {
            ref var p = ref _mp[i];
            if (!p.Live) continue;
            var gp = new Vector3((float)(p.X - org.X), (float)(p.Y - org.Y), -(float)(p.Z - org.Z));
            float depth = -ct.Basis.Z.Dot(gp - ct.Origin);
            float far = p.Far ? SmokeWindow.WreckFar : SmokeWindow.ModernTrailFar;
            if (!SmokeWindow.Drawn(depth, cam.Near, far)) continue;
            _edge[i] = SmokeFade.Edge(depth, far);   // a puff thins toward the end of its draw distance
            _keyM[cnt] = -depth; _idxM[cnt++] = i;   // ascending -depth: far to near
        }
        if (!SmokeLayer.Active) Array.Sort(_keyM, _idxM, 0, cnt);   // the layer adds the puffs in any order (SmokeSum); the slabs blend far to near
        // MultiMesh buffer layout: 12 transform floats (3 rows of basis x,y,z,origin), then the custom data colour
        for (int j = 0; j < cnt; j++)
        {
            ref var p = ref _mp[_idxM[j]];
            var (lf, size, dens) = Young(p);
            dens *= SmokeFade.Retire(p.Gone) * _edge[_idxM[j]];
            int o = j * 16;
            _layerBuf[o] = size; _layerBuf[o + 3] = (float)(p.X - org.X);
            _layerBuf[o + 7] = (float)(p.Y - org.Y); _layerBuf[o + 11] = -(float)(p.Z - org.Z);
            _layerBuf[o + 12] = lf; _layerBuf[o + 13] = dens; _layerBuf[o + 14] = p.Dark; _layerBuf[o + 15] = p.Seed;
        }
        if (SmokeLayer.Active)
        {
            // the smoke layer draws them, their depths added (SmokeLayer.cs), and the mirror its own; the slabs are for when it cannot
            SmokeLayer.SceneLight = SceneLight;
            HideBillows();
            SmokeLayer.Submit(this, _layerBuf, cnt, System.Numerics.Vector3.One);
            // the mirrors: the same layer from their cameras (or, with I76_MIRROR_SMOKE=billows, the stand-in)
            int mn = MirrorPuffs(org);
            if (SmokeLayer.MirrorsDrawLayer) { SmokeLayer.SubmitMirror(this, _mirrorBuf, mn, System.Numerics.Vector3.One); _mirror?.Update(_mirrorBuf, 0, SceneLight); }
            else { _mirror ??= new MirrorDraw(this, CapM, System.Numerics.Vector3.One); _mirror.Update(_mirrorBuf, mn, SceneLight); }
            return;
        }
        SmokeLayer.Thin(_layerBuf, cnt, cam);
        SmokeLayer.Lights(_matM);
        int slab = SlabFar.Length - 1, n = 0;   // puffs come far to near, so the slabs from the last
        Vector3 sum = default;
        void Flush()
        {
            var mm = _slabMm[slab];
            if (n > 0)
            {
                mm.Buffer = _slabBuf[slab];
                var mean = sum / n;
                mm.CustomAabb = new Aabb(mean - Vector3.One * 0.5f, Vector3.One);
            }
            mm.VisibleInstanceCount = n;
            slab--; n = 0; sum = default;
        }
        for (int j = 0; j < cnt; j++)
        {
            ref var p = ref _mp[_idxM[j]];
            float px = (float)(p.X - org.X), py = (float)(p.Y - org.Y), pz = -(float)(p.Z - org.Z);
            while (slab > 0 && -_keyM[j] <= SlabFar[slab - 1]) Flush();
            float lf = _layerBuf[j * 16 + 12], size = _layerBuf[j * 16];
            var buf = _slabBuf[slab];
            int o = n++ * 16;
            buf[o] = size; buf[o + 1] = 0; buf[o + 2] = 0; buf[o + 3] = px;
            buf[o + 4] = 0; buf[o + 5] = size; buf[o + 6] = 0; buf[o + 7] = py;
            buf[o + 8] = 0; buf[o + 9] = 0; buf[o + 10] = size; buf[o + 11] = pz;
            buf[o + 12] = lf; buf[o + 13] = _layerBuf[j * 16 + 13]; buf[o + 14] = _layerBuf[j * 16 + 14]; buf[o + 15] = p.Seed;
            sum += new Vector3(px, py, pz);
        }
        while (slab >= 0) Flush();
    }

    private static bool Combat_IsDead(I76.Sim.Vehicles.Vehicle v) => I76.Sim.Weapons.Combat.IsDead(v);

    private void Spawn(CarNode car, I76.Sim.Vehicles.Vehicle v, int kind, int cap)
    {
        float r1 = (float)_rng.NextDouble(), r2 = (float)_rng.NextDouble(), r3 = (float)_rng.NextDouble();
        float ox = r1 - 0.5f, oz = RearZ(car) - 1 + r2 - 0.5f, oy = 0.2f + 1 + 0.5f * r3;
        // from the car where the sim has it at this tick, not where it is drawn this frame (between two ticks): spawned off the drawn
        // car and drawn at its ticks, a puff jumped against the car by up to a tick's travel from frame to frame, through the cab at speed
        var off = Coords.ToGame(Coords.ToGodot(v.Rot.ToEngine()) * new Vector3(ox, oy, -oz));
        var g = new I76.Sim.Math.Double3(v.Pos.X + off.X, v.Pos.Y + off.Y, v.Pos.Z + off.Z);
        var vel = v.Vel;
        float speed = v.Speed;
        ref var p = ref _pool[_next];
        _next = (_next + 1) % cap;   // the oldest is recycled when the pool is full
        p = new Puff { Live = true, X = g.X, Y = g.Y, Z = g.Z, PX = g.X, PY = g.Y, PZ = g.Z, Vx = vel.X, Vy = vel.Y + 1.2f, Vz = vel.Z, Kind = kind };
        if (speed > 0.1f)
        {
            var d = vel / MathF.Max(vel.Length(), 1e-4f);
            p.Dx = d.X; p.Dy = d.Y; p.Dz = d.Z; p.S = speed; p.Target = 0.75f * speed;
        }
    }

    /// <summary>A puff's drawn place (Godot, relative to the floating origin): between its last two ticks, as the cars are drawn.</summary>
    private static Vector3 Drawn(in Puff p, System.Numerics.Vector3 org, float a) =>
        new((float)(p.PX + (p.X - p.PX) * a - org.X), (float)(p.PY + (p.Y - p.PY) * a - org.Y), -(float)(p.PZ + (p.Z - p.PZ) * a - org.Z));

    private void Draw(bool modern, int cap, float life)
    {
        var cam = GetViewport().GetCamera3D();
        if (cam is null) { _mm.VisibleInstanceCount = 0; return; }
        var ct = cam.GlobalTransform;
        var org = Origin();
        float alpha = Math.Clamp(Alpha?.Invoke() ?? 1f, 0f, 1f);
        _order.Clear();
        for (int i = 0; i < cap; i++)
        {
            ref var p = ref _pool[i];
            if (!p.Live) continue;
            var gp = Drawn(p, org, alpha);
            float depth = -ct.Basis.Z.Dot(gp - ct.Origin);   // view depth: drawn from the original's 1 m out to 60
            if (!SmokeWindow.Drawn(depth, cam.Near, 60)) continue;
            _order.Add((depth, i));
        }
        _order.Sort((a, b) => b.Depth.CompareTo(a.Depth));   // far to near
        for (int j = 0; j < _order.Count; j++)
        {
            ref var p = ref _pool[_order[j].I];
            var pos = Drawn(p, org, alpha);
            float lf = Math.Clamp(p.Age / life, 0f, 0.9999f);
            int age = (int)(lf * Life1997);
            int frame = p.Kind == 2 || p.Kind == 1 ? FrameTable[1][age] : FrameTable[0][age];
            float size = modern ? 0.8f * (1f + 0.6f * lf) : 0.8f;
            _mm.SetInstanceTransform(j, new Transform3D(Basis.Identity.Scaled(Vector3.One * size), pos));
            _mm.SetInstanceCustomData(j, new Color(frame, p.Kind, lf, 0));
        }
        _mm.VisibleInstanceCount = _order.Count;
    }
}

/// <summary>
/// Which puffs the damage smoke draws, by view depth. The original draws a puff only from its near plane, 1 m, out to 60 m
/// (renderer_UpdateSmoke; the main view camera, which every view mode drives, the cockpit too, has near 1.0), so a puff by the eye
/// is never drawn. Our cameras' near planes are nearer (0.25 m outside, 0.05 m in the cockpit), and a 0.8 m puff a few centimetres
/// from the eye fills the screen several times over for a frame or two as the car passes through its own smoke.
/// </summary>
public static class SmokeWindow
{
    /// <summary>The original's near plane: no puff is drawn nearer the eye than this (metres of view depth).</summary>
    public const float Near = 1f;

    /// <summary>The modern look's far limit for a car's trail (the original's sprites stop at 60 m).</summary>
    public const float ModernTrailFar = 150f;

    /// <summary>
    /// A burning wreck's smoke and fire, modern look: the original's are sprite planes in the wreck's model, drawn as far as the
    /// model is, out to its 600 m clip; so the modern fire and smoke start at that distance and are drawn to it.
    /// </summary>
    public const float WreckFar = I76.Formats.Imaging.DrawDistance.OriginalClip;

    /// <summary>Whether a puff at <paramref name="depth"/> (view depth, metres) is drawn: from the original's 1 m, or the camera's own near plane if that is further, out to <paramref name="far"/>.</summary>
    public static bool Drawn(float depth, float cameraNear, float far) => depth >= Math.Max(cameraNear, Near) && depth <= far;
}
