using Godot;
using I76.Sim.Terrain;
using I76.Sim.Weapons;

namespace I76.Game.Sim;

/// <summary>What is drawn on the ground and must follow the craters (the Craterizer's): told of each crater made or lost.</summary>
public interface ICraterAware
{
    /// <summary>Nodes in this group are told (<see cref="CraterView"/>).</summary>
    public const string Group = "crater_aware";
    void CratersChanged(Craters craters, IReadOnlyList<Crater> added, IReadOnlyList<Crater> removed);
}

/// <summary>
/// The craters the simulation keeps (<see cref="Craters"/>, the Craterizer's) in the picture, both looks: the terrain's chunks under a
/// new or a lost one made again (TerrainNode.RefreshCraters), what lies on the ground told (<see cref="ICraterAware"/>: the plants,
/// the skid marks, the modern physics' ground), and a scorch in each bowl. Also draws the Craterizer's bombs lying about: two linked
/// canisters with a light that blinks faster as the fuse runs out. Rendering only.
/// </summary>
public partial class CraterView : Node3D
{
    public required Combat Combat { get; init; }
    public required Func<System.Numerics.Vector3> Origin { get; init; }
    /// <summary>The drawn ground's height (Godot y) under a Godot point (CombatView.DrawnY).</summary>
    public required Func<Vector3, float> GroundAt { get; init; }
    public World.MissionBuilder? Builder { get; init; }
    public required Func<bool> Modern { get; init; }

    private int _version = -1;
    private readonly Dictionary<int, Crater> _shown = [];
    private readonly Dictionary<int, GroundMark> _scorch = [];
    private System.Numerics.Vector3 _scorchOrigin;
    private static Texture2D? _scorchTex;
    // the scorch's picture, baked off the main thread when the view is made (it takes a tenth of a second)
    private static System.Threading.Tasks.Task<Image>? _scorchBake;

    public override void _Ready() => _scorchBake ??= System.Threading.Tasks.Task.Run(BakeScorch);

    private Vector3 G(System.Numerics.Vector3 p) => Coords.ToGodot(p - Origin());

    public override void _Process(double delta)
    {
        Bombs(delta);
        // the scorches are laid once in this node's space, the origin's: when the origin moves (Main's rebase, the car 2 km from it) they go with the world
        var o = Origin();
        if (o != _scorchOrigin && _scorch.Count > 0)
        {
            var shift = Coords.ToGodot(_scorchOrigin - o);
            foreach (var m in _scorch.Values) m.Position += shift;
        }
        _scorchOrigin = o;
        // the scorch's texture made as soon as its picture is baked, not in the frame of the first blast
        if (_scorchTex is null && _scorchBake is { IsCompletedSuccessfully: true } baked) _scorchTex = ImageTexture.CreateFromImage(baked.Result);
        if (Combat.World.Craters is not { } craters) return;
        CraterAhead(craters);
        if (Builder?.Terrain is { } terrain && !ReferenceEquals(terrain.Craters, craters)) terrain.Craters = craters;
        if (craters.Version == _version) return;
        _version = craters.Version;
        var now = craters.Stamps.ToDictionary(c => c.Serial);
        var added = now.Values.Where(c => !_shown.ContainsKey(c.Serial)).ToList();
        var removed = _shown.Values.Where(c => !now.ContainsKey(c.Serial)).ToList();
        if (added.Count == 0 && removed.Count == 0) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var c in removed) { _shown.Remove(c.Serial); if (_scorch.Remove(c.Serial, out var m)) m.QueueFree(); }
        foreach (var c in added) _shown[c.Serial] = c;
        foreach (var c in added.Concat(removed))
            Builder?.Terrain?.RefreshCraters(c.X - c.Reach, c.Z - c.Reach, c.X + c.Reach, c.Z + c.Reach);
        var parts = Log ? new System.Text.StringBuilder($" terrain {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0.0}") : null;
        foreach (var n in GetTree().GetNodesInGroup(ICraterAware.Group))
            if (n is ICraterAware a)
            {
                long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                a.CratersChanged(craters, added, removed);
                parts?.Append($", {n.Name} {System.Diagnostics.Stopwatch.GetElapsedTime(t1).TotalMilliseconds:0.0}");
            }
        long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var c in added) Scorch(c);
        parts?.Append($", scorch {System.Diagnostics.Stopwatch.GetElapsedTime(t2).TotalMilliseconds:0.0}");
        if (Log) GD.Print($"craters: {added.Count} made{string.Concat(added.Select(c => $" at {c.X:0.0},{c.Z:0.0} (ground {Combat.World.Ground.BareHeight(c.X, c.Z):0.00})"))}, {removed.Count} gone, {craters.Count} in all; redrawn in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0.0} ms on the main thread ({parts})");
    }

    /// <summary>
    /// Capture hook I76_CRATER_AHEAD=D[,T]: T seconds into the mission (default 2) a crater D metres ahead of the player's car, made in the
    /// simulation as a blast makes one (no blast): one to drive through. Not for network games.
    /// </summary>
    private void CraterAhead(Craters craters)
    {
        if (_aheadDone || System.Environment.GetEnvironmentVariable("I76_CRATER_AHEAD") is not { Length: > 0 } spec) return;
        var parts = spec.Split(',').Select(t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (SimClock.Now * SimClock.Tick < (parts.Length > 1 ? parts[1] : 2f) || Combat.World.Player is not { } p || Combat.NetworkGame) return;
        _aheadDone = true;
        var f = p.Rot.Forward with { Y = 0 };
        var at = p.Pos.ToVector3() + System.Numerics.Vector3.Normalize(f) * parts[0];
        Combat.StampCrater(craters, at, true);
    }

    private bool _aheadDone;

    /// <summary>I76_CRATER_LOG=1: a line for each change, with what it cost.</summary>
    private static readonly bool Log = System.Environment.GetEnvironmentVariable("I76_CRATER_LOG") == "1";

    /// <summary>A charred patch over the bowl and its rim, laid on the drawn ground (a decal, or a draped mesh on Compatibility).</summary>
    private void Scorch(Crater c)
    {
        _scorchTex ??= ImageTexture.CreateFromImage((_scorchBake ??= System.Threading.Tasks.Task.Run(BakeScorch)).GetAwaiter().GetResult());
        var m = new GroundMark { GroundAt = GroundAt, FadeBegin = 160, FadeLength = 40, NormalFade = 0f };
        AddChild(m);
        m.TextureAlbedo = _scorchTex;
        m.Modulate = new Color(1, 1, 1, 0.92f);
        var centre = G(new System.Numerics.Vector3(c.X, 0, c.Z));
        centre.Y = GroundAt(centre) + c.Depth;   // the box's middle near the old ground: it reaches the floor and the rim
        float size = c.Radius * 2.6f;
        m.Place(Basis.FromEuler(new Vector3(0, c.Serial * 2.39996f, 0)), centre, size, size);
        _scorch[c.Serial] = m;
    }

    private static float Hash(int x, int y, int s)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + s * 144665);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xffff) / 65535f;
    }

    private static float Noise(float x, float y, int s)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        return Mathf.Lerp(Mathf.Lerp(Hash(xi, yi, s), Hash(xi + 1, yi, s), fx), Mathf.Lerp(Hash(xi, yi + 1, s), Hash(xi + 1, yi + 1, s), fx), fy);
    }

    /// <summary>The scorch: soot-black in the bowl, broken and streaked outward over the rim (blast rays), fading to nothing at the edge.</summary>
    private static Image BakeScorch()
    {
        const int w = 256;
        var px = new byte[w * w * 4];
        for (int y = 0; y < w; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w * 2 - 1, v = (y + 0.5f) / w * 2 - 1, d = MathF.Sqrt(u * u + v * v), ang = MathF.Atan2(v, u);
                float rays = Noise(ang * 9 + 50, 0.5f, 3) * 0.6f + Noise(ang * 23 + 10, 1.5f, 4) * 0.4f;
                float edge = 0.62f + 0.32f * rays + (Noise(u * 7 + 3, v * 7 + 3, 5) - 0.5f) * 0.12f;
                float a = Mathf.SmoothStep(edge, edge * 0.55f, d);
                float mottle = Noise(u * 11 + 20, v * 11 + 20, 6) * 0.6f + Noise(u * 27, v * 27, 7) * 0.4f;
                float c = 0.05f + 0.07f * mottle + Mathf.SmoothStep(0.3f, 0.9f, d / edge) * 0.08f;
                var col = new Color(c * 1.15f, c, c * 0.85f, a * (0.72f - 0.3f * Mathf.SmoothStep(0.4f, 1f, d / edge)) * (0.75f + 0.25f * mottle));
                int k = (y * w + x) * 4;
                px[k] = (byte)(col.R8); px[k + 1] = (byte)col.G8; px[k + 2] = (byte)col.B8; px[k + 3] = (byte)col.A8;
            }
        var img = Image.CreateFromData(w, w, false, Image.Format.Rgba8, px);
        img.GenerateMipmaps();
        return img;
    }

    // ---- the bombs ----

    /// <summary>The bomb drawn bigger than its canisters' 0.6 m (the round itself is a point): big enough to be seen from a car.</summary>
    private const float BombScale = 1.4f;

    private sealed class Bomb
    {
        public required Node3D Root;
        public required MeshInstance3D Lamp;
        public OmniLight3D? Light;
        public double Seen;
    }

    private readonly Dictionary<Round, Bomb> _bombs = [];
    private readonly HashSet<Round> _live = [];
    private double _t;
    private bool _modern = true;
    private Mesh? _can, _band, _lampMesh;
    private StandardMaterial3D? _canMat, _bandMat, _lampOn, _lampOff;

    private void Materials(bool modern)
    {
        // the 1997 look: lit per vertex with no shine, as its models are
        var shading = modern ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.PerVertex;
        var specular = modern ? BaseMaterial3D.SpecularModeEnum.SchlickGgx : BaseMaterial3D.SpecularModeEnum.Disabled;
        _canMat = new StandardMaterial3D { AlbedoColor = new Color(0.27f, 0.29f, 0.2f), Metallic = modern ? 0.55f : 0, Roughness = modern ? 0.45f : 1, ShadingMode = shading, SpecularMode = specular };
        _bandMat = new StandardMaterial3D { AlbedoColor = new Color(0.12f, 0.12f, 0.12f), Metallic = modern ? 0.3f : 0, Roughness = modern ? 0.6f : 1, ShadingMode = shading, SpecularMode = specular };
        _lampOn = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1f, 0.12f, 0.06f), EmissionEnabled = true, Emission = new Color(1f, 0.1f, 0.05f), EmissionEnergyMultiplier = 4f };
        _lampOff = new StandardMaterial3D { AlbedoColor = new Color(0.25f, 0.04f, 0.03f), Roughness = modern ? 0.3f : 1, ShadingMode = shading, SpecularMode = specular };
    }

    /// <summary>Two canisters side by side along the bomb's forward, strapped by two bands, a lamp on the strap between them.</summary>
    private Bomb MakeBomb()
    {
        if (_can is null)
        {
            _can = new CapsuleMesh { Radius = 0.13f, Height = 0.62f, RadialSegments = 12, Rings = 3 };
            _band = new BoxMesh { Size = new Vector3(0.58f, 0.28f, 0.06f) };
            _lampMesh = new SphereMesh { Radius = 0.07f, Height = 0.1f, RadialSegments = 8, Rings = 4, IsHemisphere = true };
            Materials(_modern);
        }
        var root = new Node3D();
        foreach (float x in new[] { -0.135f, 0.135f })
            root.AddChild(new MeshInstance3D { Mesh = _can, MaterialOverride = _canMat, Position = new Vector3(x, 0.13f, 0), Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
        foreach (float z in new[] { -0.16f, 0.16f })
            root.AddChild(new MeshInstance3D { Mesh = _band, MaterialOverride = _bandMat, Position = new Vector3(0, 0.13f, z), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        var lamp = new MeshInstance3D { Mesh = _lampMesh, MaterialOverride = _lampOff, Position = new Vector3(0, 0.27f, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        root.AddChild(lamp);
        AddChild(root);
        return new Bomb { Root = root, Lamp = lamp, Seen = _t };
    }

    /// <summary>The fuse left: the simulation's own where it runs here, else (a network client's copy, never stepped) by when it was first seen.</summary>
    private double FuseLeft(Round r, Bomb b) => r.Age > 0 ? r.Life : I76.Formats.Bwd2.CutWeapons.CraterizerFuse - (_t - b.Seen);

    private void Bombs(double delta)
    {
        _t += delta;
        bool modern = Modern();
        if (modern != _modern && _can is not null)
        {
            _modern = modern;
            Materials(modern);
            foreach (var b in _bombs.Values) { b.Root.QueueFree(); b.Light?.QueueFree(); }
            _bombs.Clear();
        }
        _modern = modern;
        _live.Clear();
        foreach (var list in new[] { Combat.Rounds, Combat.PredictedRounds })
            foreach (var r in list)
            {
                if (r.Kind != Combat.CraterKind) continue;
                _live.Add(r);
                if (!_bombs.TryGetValue(r, out var b)) _bombs[r] = b = MakeBomb();
                b.Root.Transform = new Transform3D(Coords.ToGodot(r.Rot.ToEngine()).Scaled(Vector3.One * BombScale), G(r.Pos));
                double left = FuseLeft(r, b);
                double period = left > 1.5 ? 0.8 : left > 0.6 ? 0.3 : 0.12;
                bool on = (_t - b.Seen) % period < period * 0.35;
                b.Lamp.MaterialOverride = on ? _lampOn : _lampOff;
                if (modern)
                {
                    b.Light ??= AddLight(b.Root);
                    b.Light.Visible = on;
                }
                else if (b.Light is not null) b.Light.Visible = false;
            }
        foreach (var r in _bombs.Keys.Where(r => !_live.Contains(r)).ToList())
        {
            _bombs[r].Root.QueueFree();
            _bombs.Remove(r);
        }
    }

    private static OmniLight3D AddLight(Node3D root)
    {
        var l = new OmniLight3D { LightColor = new Color(1f, 0.15f, 0.08f), LightEnergy = 2.5f, OmniRange = 4f, Position = new Vector3(0, 0.35f, 0), ShadowEnabled = false };
        root.AddChild(l);
        return l;
    }
}
