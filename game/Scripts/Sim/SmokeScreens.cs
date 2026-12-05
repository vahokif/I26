using Godot;
using I76.Sim.Weapons;

namespace I76.Game.Sim;

/// <summary>
/// The restored Smoke Screen's clouds (the port's, Combat.Smoke.cs): each cloud round (<see cref="Combat.SmokeKind"/>) is
/// drawn as a bank of smoke filling its sim sphere, as big as the sim's radius at its age and thinning as it does. Purely
/// visual: what a cloud hides is the sim's, never what is drawn. Its jitter has its own System.Random, never the sim's stream.
/// <list type="bullet">
/// <item>1997: the original's damage smoke sprites (the white puffs, <c>xwp1</c>, and the grey, <c>xsg1</c>), point-sampled at
/// its 0.6 alpha, puffed per tick across the cloud as the damage smoke puffs per tick, each quad a few metres wide, 20 ticks'
/// life on the damage smoke's frame table; faded out by the camera (2 to 6 m) so a car driving through is not blinded.</item>
/// <item>Modern: the damage smoke's billows (its modern shader, a pale grey tint) through the smoke layer, which caps a column's
/// opacity and thins puffs by the cockpit camera, as for the chemical cloud.</item>
/// </list>
/// </summary>
public partial class SmokeScreens : Node3D
{
    public required Func<string, Image?> Texture { get; init; }
    public float SceneLight { get; set; } = 1f;

    private const int Cap1997 = 1536, CapModern = 1536, Life1997 = 20;
    private static readonly int[] FrameTable = [0, 1, 2, 3, 2, 2, 3, 3, 4, 5, 6, 7, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly string[] Sprites = ["xwp1", "xsg1"];
    private static readonly System.Numerics.Vector3 Tint = new(0.86f, 0.87f, 0.88f);
    // game axes, m/s: the wind the clouds drift in (the sim's Combat.SmokeDrift along Wind.Direction)
    private static readonly System.Numerics.Vector3 Drift = new(I76.Formats.Vegetation.Wind.Direction.X * Combat.SmokeDrift, 0f, I76.Formats.Vegetation.Wind.Direction.Y * Combat.SmokeDrift);

    private struct Puff { public bool Live; public double X, Y, Z; public float Vx, Vy, Vz, Age, Life, Size, End, Seed; public int Row; }
    private readonly Puff[] _old = new Puff[Cap1997];
    private readonly Puff[] _new = new Puff[CapModern];
    private int _nextOld, _nextNew;
    private readonly Random _rng = new(1997);
    private MirrorDraw? _mirror;
    private MultiMesh _mmOld = null!, _mmNew = null!;
    private ShaderMaterial _matOld = null!, _matNew = null!;
    private bool _haveAtlas, _wasModern = true;
    private int _lastTick = SimClock.Now;
    private readonly Dictionary<Round, double> _carry = [];
    private readonly List<(float Depth, int I)> _order = [];
    private readonly float[] _buf = new float[CapModern * 16];

    public override void _Ready()
    {
        _matOld = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/damage_smoke.gdshader") };
        if (BuildAtlas() is { } atlas)
        {
            _matOld.SetShaderParameter("atlas_near", atlas.Tex);
            _matOld.SetShaderParameter("atlas_lin", atlas.Tex);
            _matOld.SetShaderParameter("texel", new Vector2(atlas.Cell.X, atlas.Cell.Y));
            _matOld.SetShaderParameter("grid", new Vector2(12, 2));
            _matOld.SetShaderParameter("modern", false);
            _matOld.SetShaderParameter("fade_w", true);
            _haveAtlas = true;
        }
        _mmOld = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true,
            Mesh = new QuadMesh { Size = Vector2.One, Material = _matOld }, InstanceCount = Cap1997, VisibleInstanceCount = 0,
        };
        AddChild(new MultiMeshInstance3D { Multimesh = _mmOld, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 1000, Name = "Puffs" });
        _matNew = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/damage_smoke_modern.gdshader") };
        _matNew.SetShaderParameter("noise_tex", DamageSmoke.Noise);
        _matNew.SetShaderParameter("tint", new Vector3(Tint.X, Tint.Y, Tint.Z));
        _mmNew = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true,
            Mesh = new QuadMesh { Size = Vector2.One, Material = _matNew }, InstanceCount = CapModern, VisibleInstanceCount = 0,
        };
        AddChild(new MultiMeshInstance3D { Multimesh = _mmNew, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 1000, Name = "Billows" });
    }

    /// <summary>The white and the grey damage smoke's twelve frames each (_101.._104, _201.._204, _301.._304), a row each.</summary>
    private (ImageTexture Tex, Vector2I Cell)? BuildAtlas()
    {
        Image? img = null; var cell = default(Vector2I);
        for (int k = 0; k < Sprites.Length; k++)
            for (int i = 0; i < 12; i++)
            {
                string n = $"{Sprites[k]}_{i / 4 + 1}0{i % 4 + 1}";
                if (Texture(n) is not { } t) { GD.Print($"smoke screen: texture {n} not found"); return null; }
                if (img is null) { cell = new Vector2I(t.GetWidth(), t.GetHeight()); img = Image.CreateEmpty(cell.X * 12, cell.Y * Sprites.Length, false, Image.Format.Rgba8); }
                if (t.GetWidth() != cell.X || t.GetHeight() != cell.Y) return null;
                t.Convert(Image.Format.Rgba8);
                img.BlitRect(t, new Rect2I(0, 0, cell.X, cell.Y), new Vector2I(i * cell.X, k * cell.Y));
            }
        return img is null ? null : (ImageTexture.CreateFromImage(img), cell);
    }

    /// <summary>A random point in a cloud of radius <paramref name="rad"/> (its sphere's lower part, over the ground it lies on).</summary>
    private (double X, double Y, double Z) Inside(Round r, float rad)
    {
        float a = (float)(_rng.NextDouble() * Math.Tau), d = rad * 0.85f * MathF.Sqrt((float)_rng.NextDouble());
        return (r.Pos.X + MathF.Cos(a) * d, r.Pos.Y + 0.3 + _rng.NextDouble() * (Combat.SmokeLift + rad * 0.35), r.Pos.Z + MathF.Sin(a) * d);
    }

    /// <summary>A frame: the clouds puff, the puffs move and age, and are drawn.</summary>
    public void Frame(IReadOnlyList<Round> rounds, bool modern, Func<System.Numerics.Vector3, Vector3> toGodot, double delta)
    {
        if (modern != _wasModern) { _wasModern = modern; Array.Clear(_old); Array.Clear(_new); _carry.Clear(); }
        int steps = SimClock.Take(ref _lastTick);
        if (modern)
        {
            _mmOld.VisibleInstanceCount = 0;
            Modern(rounds, toGodot, Math.Min(delta, 0.25));
            return;
        }
        _mmNew.VisibleInstanceCount = 0;
        SmokeLayer.Submit(this, _buf, 0, System.Numerics.Vector3.One);
        if (!_haveAtlas) { _mmOld.VisibleInstanceCount = 0; return; }
        float dt = SimClock.Tick;
        for (int s = 0; s < steps; s++)
        {
            foreach (var r in rounds)
            {
                if (r.Kind != Combat.SmokeKind) continue;
                float rad = Combat.SmokeRadiusOf(r);
                if (rad <= 0) continue;
                // a full cloud puffs 3 a tick, a thinning one fewer
                int n = rad >= Combat.SmokeRadius * 0.6f ? 3 : rad >= Combat.SmokeRadius * 0.3f ? 2 : 1;
                for (int k = 0; k < n; k++)
                {
                    var (x, y, z) = Inside(r, rad);
                    ref var p = ref _old[_nextOld];
                    _nextOld = (_nextOld + 1) % Cap1997;
                    p = new Puff { Live = true, X = x, Y = y, Z = z, Vx = Drift.X, Vy = 0.4f, Vz = Drift.Z, Size = 2.2f + rad * 0.3f, Row = _rng.Next(4) == 0 ? 1 : 0 };
                }
            }
            for (int i = 0; i < Cap1997; i++)
            {
                ref var p = ref _old[i];
                if (!p.Live) continue;
                if (p.Age >= Life1997) { p.Live = false; continue; }
                p.X += dt * p.Vx; p.Y += dt * p.Vy; p.Z += dt * p.Vz;
                p.Age += 1;
            }
        }
        DrawOld(toGodot);
    }

    private void DrawOld(Func<System.Numerics.Vector3, Vector3> toGodot)
    {
        var cam = GetViewport().GetCamera3D();
        if (cam is null) { _mmOld.VisibleInstanceCount = 0; return; }
        var ct = cam.GlobalTransform;
        _order.Clear();
        for (int i = 0; i < Cap1997; i++)
        {
            ref var p = ref _old[i];
            if (!p.Live) continue;
            var gp = toGodot(new System.Numerics.Vector3((float)p.X, (float)p.Y, (float)p.Z));
            float depth = -ct.Basis.Z.Dot(gp - ct.Origin);
            if (depth < cam.Near || depth > 300) continue;
            _order.Add((depth, i));
        }
        _order.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        for (int j = 0; j < _order.Count; j++)
        {
            ref var p = ref _old[_order[j].I];
            var gp = toGodot(new System.Numerics.Vector3((float)p.X, (float)p.Y, (float)p.Z));
            int age = Math.Clamp((int)p.Age, 0, Life1997 - 1);
            // by the camera a puff fades out (2..6 m), so a car in the cloud still sees out of it
            float near = Mathf.SmoothStep(2f, 6f, _order[j].Depth);
            _mmOld.SetInstanceTransform(j, new Transform3D(Basis.Identity.Scaled(Vector3.One * p.Size), gp));
            _mmOld.SetInstanceCustomData(j, new Color(FrameTable[age], p.Row, age / (float)Life1997, near));
        }
        _mmOld.VisibleInstanceCount = _order.Count;
    }

    private void Modern(IReadOnlyList<Round> rounds, Func<System.Numerics.Vector3, Vector3> toGodot, double dt)
    {
        _matNew.SetShaderParameter("scene_light", SceneLight);
        var live = new HashSet<Round>();
        foreach (var r in rounds)
        {
            if (r.Kind != Combat.SmokeKind) continue;
            float rad = Combat.SmokeRadiusOf(r);
            if (rad <= 0) continue;
            live.Add(r);
            // a cloud's worth of billows a second by its size: thick while full, thinning with it
            double c = _carry.GetValueOrDefault(r) + dt * 36 * (rad / Combat.SmokeRadius);
            int n = (int)c;
            _carry[r] = c - n;
            for (int k = 0; k < n; k++)
            {
                var (x, y, z) = Inside(r, rad);
                ref var p = ref _new[_nextNew];
                _nextNew = (_nextNew + 1) % CapModern;
                float a = (float)(_rng.NextDouble() * Math.Tau);
                p = new Puff
                {
                    Live = true, X = x, Y = y, Z = z,
                    Vx = Drift.X + MathF.Cos(a) * 0.4f, Vy = 0.15f + 0.35f * (float)_rng.NextDouble(), Vz = Drift.Z + MathF.Sin(a) * 0.4f,
                    Life = 2.6f + 1.4f * (float)_rng.NextDouble(), Size = 2.4f, End = 3.5f + 0.5f * rad, Seed = (float)_rng.NextDouble(),
                };
            }
        }
        foreach (var gone in _carry.Keys.Where(k => !live.Contains(k)).ToList()) _carry.Remove(gone);
        for (int i = 0; i < CapModern; i++)
        {
            ref var p = ref _new[i];
            if (!p.Live) continue;
            if ((p.Age += (float)dt) >= p.Life) { p.Live = false; continue; }
            float k = Math.Min(1f, 0.5f * (float)dt);
            p.Vy -= p.Vy * k;
            p.X += dt * p.Vx; p.Y += dt * p.Vy; p.Z += dt * p.Vz;
        }
        var cam = GetViewport().GetCamera3D();
        if (cam is null) { _mmNew.VisibleInstanceCount = 0; SmokeLayer.Submit(this, _buf, 0, System.Numerics.Vector3.One); return; }
        var ct = cam.GlobalTransform;
        _order.Clear();
        for (int i = 0; i < CapModern; i++)
        {
            ref var p = ref _new[i];
            if (!p.Live) continue;
            var gp = toGodot(new System.Numerics.Vector3((float)p.X, (float)p.Y, (float)p.Z));
            float depth = -ct.Basis.Z.Dot(gp - ct.Origin);
            if (depth < cam.Near || depth > 400) continue;
            _order.Add((depth, i));
        }
        _order.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        for (int j = 0; j < _order.Count; j++)
        {
            ref var p = ref _new[_order[j].I];
            var gp = toGodot(new System.Numerics.Vector3((float)p.X, (float)p.Y, (float)p.Z));
            float lf = p.Age / p.Life, e = 1f - (1f - lf) * (1f - lf);
            float size = Mathf.Lerp(p.Size, p.End, e);
            int o = j * 16;
            _buf[o] = size; _buf[o + 1] = 0; _buf[o + 2] = 0; _buf[o + 3] = gp.X;
            _buf[o + 4] = 0; _buf[o + 5] = size; _buf[o + 6] = 0; _buf[o + 7] = gp.Y;
            _buf[o + 8] = 0; _buf[o + 9] = 0; _buf[o + 10] = size; _buf[o + 11] = gp.Z;
            _buf[o + 12] = lf; _buf[o + 13] = 0.85f; _buf[o + 14] = 0.3f; _buf[o + 15] = p.Seed;
        }
        if (SmokeLayer.Active)
        {
            SmokeLayer.SceneLight = SceneLight;
            SmokeLayer.Submit(this, _buf, _order.Count, new System.Numerics.Vector3(Tint.X, Tint.Y, Tint.Z));
            _mirror ??= new MirrorDraw(this, CapModern, Tint);
            _mirror.Update(_buf, _order.Count, SceneLight);
            _mmNew.VisibleInstanceCount = 0;
            return;
        }
        SmokeLayer.Thin(_buf, _order.Count, cam);
        SmokeLayer.Lights(_matNew);
        if (_order.Count > 0) _mmNew.Buffer = _buf;
        _mmNew.VisibleInstanceCount = _order.Count;
    }

    public override void _ExitTree() => SmokeLayer.Release(this);
}
