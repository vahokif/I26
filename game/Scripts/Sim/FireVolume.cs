using Godot;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// The fire model "volume" (CarFire): the car's fire as one body of gas marched through a box round it (fire_volume.gdshader), in
/// place of separate flames. The car's own mesh, seen from above, says where the fire is (FireMap): inside the body, out at its
/// vents, round its edges, under it and on the ground beside it. The scene's depth hides what is behind the panels, so the hull
/// stands in front of its fire; the burning hull's window texels are opened (CarNode.SetBurn's open flag) so the cabin's fire
/// shows through them. With it: a glow and a scorch on the ground under the fire (a decal), and the smoke laid along the flames'
/// tops. Rendering only.
/// </summary>
public partial class FireVolume : Node3D
{
    private CarFire _fire = null!;
    private CarNode _car = null!;
    private MeshInstance3D _box = null!;
    private ShaderMaterial _mat = null!;
    private Decal? _glow;
    private FireMap _map = new();
    private ImageTexture? _mapTex;
    private Transform3D _frame = Transform3D.Identity;
    private Basis _bakedBasis = Basis.Identity;
    private bool _upright = true;
    private double _sinceBake, _bakeSeconds;
    private Vector3[] _faces = [];
    private Mesh? _facesOf;
    private int _bakes;
    private bool _bakeTold;
    private float _seed;
    private readonly float[] _share = [1f, 1f, 1f, 1f];
    private float _sceneLight = 1f;
    private Vector3 _flow;
    private double _age;

    /// <summary>The noise every car's volume shares (made once: some 40 ms).</summary>
    private static ImageTexture3D? _noise;
    private static ImageTexture? _glowTex, _scorchTex;
    public const int NoiseSize = 64;

    /// <summary>The flames' length over the body at full heat, m (the lever fire_volume_len scales it).</summary>
    public const float FlameLength = 1.445f;   // (1.7 less 15 %)

    public static ImageTexture3D Noise()
    {
        if (_noise is not null) return _noise;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var data = FireMap.Noise(NoiseSize);
        var slices = new Godot.Collections.Array<Image>();
        int slice = NoiseSize * NoiseSize * 4;
        for (int z = 0; z < NoiseSize; z++) slices.Add(Image.CreateFromData(NoiseSize, NoiseSize, false, Image.Format.Rgba8, data[(z * slice)..((z + 1) * slice)]));
        _noise = new ImageTexture3D();
        _noise.Create(Image.Format.Rgba8, NoiseSize, NoiseSize, NoiseSize, false, slices);
        GD.Print($"car fire: volume noise made in {sw.ElapsedMilliseconds} ms");
        return _noise;
    }

    public void Setup(CarFire fire, CarNode car, float sceneLight)
    {
        _fire = fire; _car = car; _sceneLight = sceneLight;
        TopLevel = true;
        ProcessMode = ProcessModeEnum.Always;
        var rng = new Random(76 + (int)(car.GetInstanceId() % 1000));
        _seed = (float)rng.NextDouble();
        // one end of the car is further gone than the other
        bool front = rng.NextDouble() < 0.6;
        _share[0] = front ? 1f : 0.3f + 0.3f * (float)rng.NextDouble();
        _share[2] = front ? 0.25f + 0.3f * (float)rng.NextDouble() : 1f;
        _share[1] = 0.8f + 0.2f * (float)rng.NextDouble();
        _share[3] = 0.75f + 0.25f * (float)rng.NextDouble();
        _mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/fire_volume.gdshader") };
        _mat.SetShaderParameter("noise3", Noise());
        _mat.SetShaderParameter("fire_ramp", CarFire.Shared.Ramp);
        _mat.SetShaderParameter("fire_scene_light", sceneLight);
        _mat.SetShaderParameter("seed", _seed);
        _box = new MeshInstance3D
        {
            Name = "Volume", Mesh = new BoxMesh { Size = Vector3.One }, MaterialOverride = _mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            TopLevel = true, Visible = false,
        };
        AddChild(_box);
        if (!I76.Game.Boot.RenderBackend.Compatibility)
        {
            MakeGroundTextures();
            _glow = new Decal
            {
                Name = "GroundGlow", TopLevel = true, TextureAlbedo = _scorchTex, TextureEmission = _glowTex, AlbedoMix = 1f, UpperFade = GroundMark.UpperFade, LowerFade = 0.1f,
                CullMask = 0xFFFFF & ~CarNode.VehicleLayer & ~CarNode.CockpitLayer & ~SmokeLayer.QuadLayer, EmissionEnergy = 0f, Visible = false,
                DistanceFadeEnabled = true, DistanceFadeBegin = 120f, DistanceFadeLength = 40f,
            };
            AddChild(_glow);
        }
        Bake();
    }

    /// <summary>The glow's and the scorch's textures: round, soft, made once.</summary>
    private static void MakeGroundTextures()
    {
        if (_glowTex is not null) return;
        const int N = 64;
        var glow = Image.CreateEmpty(N, N, false, Image.Format.Rgba8);
        var scorch = Image.CreateEmpty(N, N, false, Image.Format.Rgba8);
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float r = MathF.Sqrt((x - 31.5f) * (x - 31.5f) + (y - 31.5f) * (y - 31.5f)) / 31.5f;
                float g = MathF.Pow(MathF.Max(1f - r, 0f), 1.8f);
                glow.SetPixel(x, y, new Color(g, 0.42f * g, 0.1f * g, 1f));
                float s = Math.Clamp((0.62f - r) / 0.3f, 0f, 1f);
                scorch.SetPixel(x, y, new Color(0.012f, 0.01f, 0.008f, 0.8f * s * s * (3 - 2 * s)));
            }
        _glowTex = ImageTexture.CreateFromImage(glow);
        _scorchTex = ImageTexture.CreateFromImage(scorch);
    }

    /// <summary>
    /// The fire's frame: at the car, turned with its heading only, its up the world's. Fire and smoke rise against gravity however
    /// the car lies or tumbles (thrown by its explosion it flies and rolls: in the car's own frame the flames turned with it).
    /// </summary>
    private Transform3D Frame()
    {
        var t = _car.GlobalTransform;
        var b = t.Basis.Orthonormalized();
        _upright = b.Y.Y > 0.7f;
        var fwd = b.Z with { Y = 0 };
        float yaw = fwd.LengthSquared() > 1e-4f ? Mathf.Atan2(fwd.X, fwd.Z) : 0f;
        return new Transform3D(new Basis(Vector3.Up, yaw), t.Origin);
    }

    /// <summary>The map from the body as it lies now.</summary>
    private void Bake()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _frame = Frame();
        _bakedBasis = _frame.Basis.Inverse() * _car.GlobalTransform.Basis.Orthonormalized();
        _sinceBake = 0;
        var inv = _frame.AffineInverse();
        var tris = new List<V3>();
        float low = float.MaxValue;
        if (_car.BodyMesh is { Mesh: { } mesh } bodyMesh)
        {
            var rel = inv * bodyMesh.GlobalTransform;
            // (the faces fetched once for a mesh: a tumbling wreck's map is made every frame)
            if (!ReferenceEquals(_facesOf, mesh)) { _faces = mesh.GetFaces(); _facesOf = mesh; }
            foreach (var f in _faces) { var p = rel * f; tris.Add(new V3(p.X, p.Y, p.Z)); low = MathF.Min(low, p.Y); }
        }
        if (tris.Count == 0) low = -0.3f;
        float ground = low;
        foreach (var w in _car.WheelNodes)
        {
            if (!w.IsVisibleInTree()) continue;
            var p = inv * w.GlobalPosition;
            float radius = w is MeshInstance3D { Mesh: { } wm } ? 0.5f * MathF.Max(wm.GetAabb().Size.Y, wm.GetAabb().Size.Z) : 0.3f;
            if (_upright) ground = MathF.Min(ground, p.Y - radius);
        }
        _map = FireMap.Build(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tris), ground, 76 + (int)(_car.GetInstanceId() % 1000), airframe: _car.Sim?.IsHeli == true);
        if (System.Environment.GetEnvironmentVariable("I76_FIRE_MAP_DUMP") is { Length: > 0 } dump)
        {
            // (debug: the map as a picture: red the top, green the vent distance, blue the covered cells)
            var pic = Image.CreateEmpty(FireMap.W, FireMap.H, false, Image.Format.Rgb8);
            for (int z = 0; z < FireMap.H; z++)
                for (int x = 0; x < FireMap.W; x++)
                    pic.SetPixel(x, z, new Color(_map.Top(x, z) / MathF.Max(_map.Height, 0.1f), _map.Vent(x, z), _map.Covered(x, z) ? 1f : 0f));
            pic.SavePng(dump);
            GD.Print($"car fire: map of {_car.Name}: x {_map.MinX:0.00}+{_map.SizeX:0.00} z {_map.MinZ:0.00}+{_map.SizeZ:0.00}, ground {_map.Ground:0.00}, height {_map.Height:0.00}, belt {_map.Belt:0.00}, half {_map.HalfWidth:0.00} x {_map.HalfLength:0.00}, {tris.Count / 3} triangles");
        }
        var bytes = new byte[_map.Data.Length * 4];
        System.Buffer.BlockCopy(_map.Data, 0, bytes, 0, bytes.Length);
        var img = Image.CreateFromData(FireMap.W, FireMap.H, false, Image.Format.Rgbaf, bytes);
        img.GenerateMipmaps();
        if (_mapTex is null) _mapTex = ImageTexture.CreateFromImage(img); else _mapTex.SetImage(img);
        _mat.SetShaderParameter("car_map", _mapTex);
        _mat.SetShaderParameter("map_rect", new Vector4(_map.MinX, _map.MinZ, 1f / _map.SizeX, 1f / _map.SizeZ));
        _mat.SetShaderParameter("ground_y", _map.Ground);
        _mat.SetShaderParameter("body", new Vector4(_map.MidX, _map.MidZ, _map.HalfWidth, _map.HalfLength));
        _mat.SetShaderParameter("body_top", _map.Height);
        _crown = _map.Crown();
        _mat.SetShaderParameter("belt_y", _map.Belt);
        _mat.SetShaderParameter("inside_break", _car.Sim?.IsHeli == true ? 1f : 0f);
        _bakeSeconds = _bakeSeconds <= 0 ? clock.Elapsed.TotalSeconds : 0.8 * _bakeSeconds + 0.2 * clock.Elapsed.TotalSeconds;
        if (!_bakeTold && _bakes++ == 20) { _bakeTold = true; GD.Print($"car fire: {_car.Name}'s map takes {_bakeSeconds * 1000:0.00} ms to make"); }
    }

    /// <summary>Where the smoke leaves the fire (world) and each place's share: along the car at the flames' tops, leant with them.</summary>
    public readonly (Vector3 At, float Share)[] Smoke = new (Vector3, float)[3];

    /// <summary>The width of the strip the open-air flames rise from, m: the smoke's width as it leaves them.</summary>
    public float SmokeWidth { get; private set; } = 1f;

    /// <summary>The fire's middle (world), for its light.</summary>
    public Vector3 Heart { get; private set; }

    private (FireZone Zones, float Level, Vector3 Air, bool Shown, bool Any) _last;
    /// <summary>The body's highest part as it lies (FireMap.Crown): the flames in the open air rise from it.</summary>
    private (float Level, float X, float Z) _crown;

    // the fire's own momentum. Gas that has left the car keeps its own way: the car thrown or jolted moves the fire's source, not
    // the flames already over it. The flames lean with the car's steady way (the air felt, smoothed); beyond that each height
    // of the fire is read from where the car was when that gas left it, against the steady way (the shader's lag).
    private static readonly float[] LagSeconds = [0.15f, 0.35f, 0.7f, 1.2f];   // the gas now 0.45, 1.05, 2.1, 3.6 m up, rising 3 m/s
    private const float LagKeep = 1.6f, LagMost = 3f, SteadySeconds = 0.45f, QuickSeconds = 0.06f;
    private readonly Queue<(double At, Vector3 Pos)> _was = new();
    private readonly Vector3[] _lag = new Vector3[4];
    private double _lagClock;
    private Vector3 _steady, _quick;

    /// <summary>The car's place noted; the air felt with the car's way smoothed (world); the lags (world) for the shader.</summary>
    private Vector3 Momentum(Vector3 air, double delta)
    {
        var pos = _frame.Origin;
        if (delta > 0)
        {
            if (_was.Count > 0)
            {
                var v = (pos - _wasLast) / (float)delta;
                if (v.Length() > 150f) { _was.Clear(); _steady = _quick = Vector3.Zero; }   // (moved, not driven)
                else
                {
                    _steady = _steady.Lerp(v, 1f - MathF.Exp(-(float)delta / SteadySeconds));
                    _quick = _quick.Lerp(v, 1f - MathF.Exp(-(float)delta / QuickSeconds));
                }
            }
            _lagClock += delta;
            _was.Enqueue((_lagClock, pos));
            _wasLast = pos;
            while (_was.Count > 0 && _lagClock - _was.Peek().At > LagKeep) _was.Dequeue();
        }
        for (int k = 0; k < LagSeconds.Length; k++)
            _lag[k] = FireLag.Behind(WasAt(_lagClock - LagSeconds[k], pos), pos, _steady, LagSeconds[k], LagMost);
        // (the air felt holds the car's way as it is this frame: the flames lean by its steady way)
        return air + _quick - _steady;
    }

    private Vector3 _wasLast;

    private Vector3 WasAt(double at, Vector3 now)
    {
        Vector3 found = now; bool any = false;
        foreach (var w in _was)
        {
            if (w.At > at) return any ? found : w.Pos;
            found = w.Pos; any = true;
        }
        return found;
    }

    /// <summary>
    /// While the game is paused nothing steps the fire, and the Developer panel's levers would wait for the pause's end: the last
    /// step again with no time passed, so a lever moved in the pause shows on the fire being looked at.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_last.Any && GetTree().Paused) Step(_last.Zones, _last.Level, _last.Air, _last.Shown, 0);
    }

    /// <summary>The frame's step: the zones alight at <paramref name="level"/>, the apparent wind (world, m/s).</summary>
    public void Step(FireZone zones, float level, Vector3 air, bool shown, double delta)
    {
        _last = (zones, level, air, shown, true);
        _box.Visible = shown;
        if (_glow is not null) _glow.Visible = shown;
        if (!shown || !IsInstanceValid(_car) || !_car.IsInsideTree()) return;
        _sinceBake += delta;
        // a wreck pitching or rolling (its heading alone turns the frame with it): its map again as it now lies
        var frame = Frame();
        var now = frame.Basis.Inverse() * _car.GlobalTransform.Basis.Orthonormalized();
        // (every frame while it turns, by half a degree: the fire's turning to stay upright is seen, and in steps it jerked; a
        // map that is slow to make is made less often, never taking more than a quarter of the time)
        bool turned = now.Y.Dot(_bakedBasis.Y) < 0.99996f || now.Z.Dot(_bakedBasis.Z) < 0.99996f;
        if (turned && _sinceBake >= Math.Min(4.0 * _bakeSeconds, 0.1)) Bake();
        else _frame = frame;
        var inv = _frame.AffineInverse();
        var airF = inv.Basis * Momentum(air, delta);
        var lagF = new Vector3[4];
        Vector3 lagLo = Vector3.Zero, lagHi = Vector3.Zero;
        for (int k = 0; k < 4; k++) { lagF[k] = inv.Basis * _lag[k]; lagLo = lagLo.Min(lagF[k]); lagHi = lagHi.Max(lagF[k]); }
        _mat.SetShaderParameter("lag", lagF);
        float tall = FireRules.Burst((float)_age, 1f);
        // (a fire just lit grows to its height as its gas climbs: it does not stand there whole in its first frame)
        float len = FlameLength * SmokeTune.Get("fire_volume_len", 2f);
        len *= FireRules.Grown((float)_age);
        float speed = new Vector2(airF.X, airF.Z).Length(), torch = 1f / (1f + speed / 14f);
        var felt = new Vector2(airF.X, airF.Z) * (7f / (7f + speed));
        var heat = new Vector4(
            (zones & FireZone.Engine) != 0 ? level * _share[0] : 0f, (zones & FireZone.Cabin) != 0 ? level * _share[1] : 0f,
            (zones & FireZone.Rear) != 0 ? level * _share[2] : 0f, (zones & FireZone.Under) != 0 ? level * _share[3] : 0f);
        // where the plume gathers: over the zones alight, by their heat
        float hw = heat.X + heat.Y + heat.Z;
        float pz = hw > 0.01f ? _map.MidZ + _map.HalfLength * (-0.7f * heat.X + 0.1f * heat.Y + 0.75f * heat.Z) / hw : _map.MidZ;
        // the box: the map's ground, up to the soot over the tallest flames, out as far as the air leans them
        float rise = len * tall * torch * 1.55f, top = _map.Height + 1.3f * rise;
        float hs = 1.2f * rise + 0.3f;
        var lean = felt * hs / (2.4f + 1.3f * hs);
        // the noise streams with the felt air (the integral, so a change of wind does not jump it)
        _flow += new Vector3(felt.X, 0f, felt.Y) * (0.8f * (float)delta);
        if (_flow.LengthSquared() > 1e6f) _flow = Vector3.Zero;
        _mat.SetShaderParameter("flow", _flow);
        // (the map's margin is for its blur; the fire itself keeps within Reach of the body's outline)
        float trim = FireMap.Margin - FireMap.Reach;
        var lo = new Vector3(_map.MinX + trim + MathF.Min(lean.X, 0f), _map.Ground - 0.05f, _map.MinZ + trim + MathF.Min(lean.Y, 0f)) + lagLo;
        var hi = new Vector3(_map.MinX + _map.SizeX - trim + MathF.Max(lean.X, 0f), _map.Ground + top, _map.MinZ + _map.SizeZ - trim + MathF.Max(lean.Y, 0f)) + lagHi;
        _box.GlobalTransform = _frame * new Transform3D(Basis.Identity.Scaled(hi - lo), 0.5f * (lo + hi));
        _mat.SetShaderParameter(InvName, inv);
        _mat.SetShaderParameter(XfName, _frame);
        _mat.SetShaderParameter(MinName, lo);
        _mat.SetShaderParameter(MaxName, hi);
        _mat.SetShaderParameter(HeatName, heat);
        _mat.SetShaderParameter(AirName, airF);
        _mat.SetShaderParameter(LenName, len);
        _mat.SetShaderParameter(StepsName, 64f);
        _age += delta;
        // the ripples over the hull: all round it for a moment as the car goes up
        _mat.SetShaderParameter("ripple", 1f + 3f * MathF.Exp(-(float)_age / 1.2f));
        _mat.SetShaderParameter("burst", tall);
        _mat.SetShaderParameter("side_base", 0.5f);
        _mat.SetShaderParameter("side_reach", 0.75f);
        // the strip of the width the fire rises from: over the body's highest part, never past the body's side
        const float width = 1f, length = 0.425f;   // (half the body's length, less 15 %)
        _mat.SetShaderParameter("inside_width", 0.2f);
        // (the strip stands over the body's highest part, and no flame leaves the body lower down)
        float midX = Mathf.Clamp((_crown.X - _map.MidX) / _map.HalfWidth, width - 1f, 1f - width);
        _mat.SetShaderParameter("crown_y", _crown.Level);
        _mat.SetShaderParameter("strip", new Vector2(width, midX));
        // and of the length (seen from the side, the width alone left the fire rising from bumper to bumper)
        float midZ = Mathf.Clamp((_crown.Z - _map.MidZ) / _map.HalfLength, length - 1f, 1f - length);
        _mat.SetShaderParameter("strip_len", new Vector2(length, midZ));
        _mat.SetShaderParameter(SootName, 0.5f);
        // brighter against the night than against the sun, as the eye has it
        _mat.SetShaderParameter(GainName, Mathf.Lerp(1.9f, 2.1f, Mathf.Clamp(_sceneLight, 0f, 1f)) );
        // the smoke's feet and the light's place
        float flameTop = _map.Ground + _map.Height + 0.75f * rise;
        var topLean = felt * (0.75f * rise) / (2.4f + 1.3f * 0.75f * rise);
        // (over the strip the open-air flames rise from, no wider and no longer than it: the smoke is the fire's, not the whole car's)
        float stripX = _map.MidX + midX * _map.HalfWidth;
        float stripZ = _map.MidZ + midZ * _map.HalfLength;
        SmokeWidth = 2f * width * _map.HalfWidth;
        for (int i = 0; i < 3; i++)
        {
            float along = i == 0 ? -0.6f : i == 1 ? 0.05f : 0.65f, h = i == 0 ? heat.X : i == 1 ? heat.Y : heat.Z;
            // (the smoke leaves the flames' tops where they are: behind a car just thrown, with them)
            Smoke[i] = (_frame * (new Vector3(stripX + topLean.X, flameTop - 0.5f * rise * (1f - h), stripZ + along * length * _map.HalfLength + topLean.Y) + lagF[1]), MathF.Max(h, 0.3f * heat.W));
        }
        Heart = _frame * new Vector3(_map.MidX, _map.Ground + _map.Height + 0.5f * rise + 0.4f, pz);
        if (_glow is not null)
        {
            float t = (float)Time.GetTicksMsec() * 0.001f + _seed * 50f;
            float flick = 0.8f + 0.1f * MathF.Sin(t * 11.3f) + 0.07f * MathF.Sin(t * 6.1f + 1.7f) + 0.05f * MathF.Sin(t * 19.7f);
            float reach = MathF.Max(_map.SizeX, _map.SizeZ) + 5f;
            // (a shallow box at the ground: the decal lies on the ground and not on the hull standing over it, whose
            // layers a rebuilt wreck does not always carry)
            _glow.Size = new Vector3(reach, 1.6f, reach);
            var g = _frame * new Vector3(_map.MidX, _map.Ground, _map.MidZ);
            _glow.GlobalTransform = new Transform3D(Basis.Identity, g + Vector3.Up * (0.05f - 0.8f));
            float l = Mathf.Clamp(Mathf.Max(hw / 2.2f, 0.5f * heat.W), 0f, 1f);
            _glow.EmissionEnergy = l * flick * Mathf.Lerp(2.6f, 0.9f, Mathf.Clamp(_sceneLight, 0f, 1f)) ;
            _glow.Modulate = new Color(1f, 1f, 1f, Mathf.Clamp(l * 1.5f, 0f, 1f));
        }
    }

    private static readonly StringName InvName = "fire_inv", XfName = "fire_xf", MinName = "box_min", MaxName = "box_max", HeatName = "zone_heat", AirName = "air",
        LenName = "flame_len", StepsName = "max_steps", SootName = "soot_amount", GainName = "gain";
}
