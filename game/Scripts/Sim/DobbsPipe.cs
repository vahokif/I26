using Godot;

namespace I76.Game.Sim;

/// <summary>
/// The Dobbs Pipe (the port's restored cut special, docs/hidden-content.md §6.8): a briar pipe in the driver's mouth, seen from the
/// cockpit eye. Our own model, made here (no game file has a tobacco pipe, and it is not the SubGenius artwork): a turned bowl and a
/// straight stem running back to a black bit in the teeth, which leaves the view at its bottom edge (a billiard, as "Bob" Dobbs's). It hangs from the cockpit camera, so it turns with
/// every glance and the free look, and draws on the interior's layer, which the rear-view mirror leaves out. Cosmetic only.
///
/// The modern look: a smooth bowl in a varnished briar of its own grain (a small texture made here), a lit coal in the bowl, and a
/// faint wisp rising from it, the original's white damage-smoke sprite (xwp1) on a few slow puffs. The 1997 look: the same pipe
/// in eight facets, flat-shaded colours with no texture and the light baked in, the wisp point-sampled.
/// </summary>
public partial class DobbsPipe : Node3D
{
    /// <summary>
    /// Where the bowl sits from the eye (camera space: -Z ahead, +Y up): low in the view and a little right of its centre, the pipe tilted
    /// from the centred bit so its straight stem leaves the view's bottom edge right of the 3D dash's gear readout (PRND21); the bowl and its
    /// wisp stay under the gunsight ring.
    /// </summary>
    public static readonly Vector3 BowlAt = new(0.05f, -0.13f, -0.215f);
    /// <summary>The bit, in the teeth: centred just below the eye and out of the view, the stem running straight from it to the bowl.</summary>
    public static readonly Vector3 Mouth = new(0.0f, -0.078f, -0.035f);
    /// <summary>The bowl's axis: up, leaning back toward the eye a little (the camera looks 13° down).</summary>
    private static readonly Vector3 Axis = new Vector3(0, 1, 0.22f).Normalized();

    private const float BowlH = 0.042f, Rim = 0.0165f, Bore = 0.0105f, Coal = 0.033f;

    /// <summary>
    /// The pipe (and its wisp) is drawn shrunk toward the eye by this much, which looks the same from it and puts it nearer than the
    /// arm raised to the right window: that arm's frames are a card 0.14 to 0.21 m from the eye, the bowl about 0.25 m, so the card
    /// was drawn over the pipe in the driver's mouth. Shrunk, the bowl is about 0.11 m away (the near plane is 0.05; what of the stem
    /// comes nearer is below the view), the whole pipe within 0.13 m. No extra pass: the depth buffer does it.
    /// </summary>
    public const float Nearer = 0.45f;

    private MeshInstance3D? _mesh;
    private bool? _built1997;

    /// <summary>The white smoke sprite the wisp draws (the damage smoke's first frame), or null to draw soft squares.</summary>
    public Texture2D? Smoke { get; set; }

    /// <summary>Builds (or rebuilds for a look change) the pipe for the look.</summary>
    public void Build(bool faithful, uint layers)
    {
        if (_built1997 == faithful) return;
        _built1997 = faithful;
        Scale = Vector3.One * Nearer;
        _mesh?.QueueFree();
        _mesh = new MeshInstance3D { Name = "Pipe", Mesh = MakeMesh(faithful), Layers = layers, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_mesh);
        MakeWisp(faithful, layers);
    }

    /// <summary>The bowl's frame in camera space: its axis up, its foot at <see cref="BowlAt"/>.</summary>
    private static Transform3D BowlFrame()
    {
        var y = Axis;
        var x = Vector3.Right - y * y.Dot(Vector3.Right);
        x = x.Normalized();
        var z = x.Cross(y);
        return new Transform3D(new Basis(x, y, z), BowlAt);
    }

    private static ArrayMesh MakeMesh(bool faithful)
    {
        int seg = faithful ? 8 : 24;
        var frame = BowlFrame();
        var mesh = new ArrayMesh();
        // the bowl's outside and its rim (a lathe of (radius, height) about its axis), the coal, the shank and the bit
        (float R, float H)[] outside = [(0, 0), (0.0085f, 0.0012f), (0.0135f, 0.0055f), (0.0162f, 0.013f), (0.0172f, 0.024f), (0.0170f, 0.034f), (Rim, BowlH), (Bore, BowlH), (Bore * 0.97f, Coal)];
        Add(mesh, Lathe(outside, seg, frame, faithful), Briar(faithful), faithful);
        Add(mesh, Lathe([(Bore * 0.97f, Coal), (0, Coal)], seg, frame, faithful), CoalMaterial(faithful), faithful);
        // a straight pipe (a billiard): one stem on one line from the bowl's back, low on it, to the mouth; briar shank, then the black bit
        var joint = frame * new Vector3(0, 0.012f, 0.013f);
        var collar = Lerp(joint, Mouth, 0.45f);
        Add(mesh, Tube([joint, Lerp(joint, collar, 0.5f), collar], [0.0068f, 0.0064f, 0.006f], faithful ? 6 : 16, faithful, flat: 1f), Briar(faithful), faithful);
        Add(mesh, Tube([collar, Lerp(collar, Mouth, 0.5f), Mouth], [0.0054f, 0.0048f, 0.0044f], faithful ? 6 : 16, faithful, flat: 0.6f), BitMaterial(faithful), faithful);
        return mesh;
    }

    private static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b - a) * t;

    /// <summary>The 1997 look's light: from above, ahead and a little left of the eye; a face's shade 0.45..1 by it.</summary>
    private static readonly Vector3 Light1997 = new Vector3(-0.3f, 1f, 0.5f).Normalized();

    private static void Add(ArrayMesh mesh, SurfaceTool st, Material m, bool faithful)
    {
        if (!faithful) { st.GenerateNormals(); st.GenerateTangents(); }
        st.SetMaterial(m);
        st.Commit(mesh);
    }

    /// <summary>A surface of revolution about the bowl's axis through the profile's points, in the bowl's frame; UV: around, up.</summary>
    private static SurfaceTool Lathe((float R, float H)[] profile, int seg, Transform3D frame, bool faithful)
    {
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        if (!faithful) st.SetSmoothGroup(0);
        Vector3 P(int i, int k)
        {
            float a = Mathf.Tau * k / seg;
            return frame * new Vector3(profile[i].R * Mathf.Cos(a), profile[i].H, profile[i].R * Mathf.Sin(a));
        }
        for (int i = 0; i + 1 < profile.Length; i++)
            for (int k = 0; k < seg; k++)
            {
                // the outside is one smooth surface; the rim's top and the bore each their own, so their edges stay sharp
                if (!faithful) st.SetSmoothGroup(i < 5 ? 0u : (uint)i);
                Vector3 a = P(i, k), b = P(i, k + 1), c = P(i + 1, k + 1), d = P(i + 1, k);
                Vector2 ua = new((float)k / seg, profile[i].H / BowlH), ub = new((float)(k + 1) / seg, ua.Y), uc = new(ub.X, profile[i + 1].H / BowlH), ud = new(ua.X, uc.Y);
                Quad(st, a, b, c, d, ua, ub, uc, ud, faithful);
            }
        return st;
    }

    /// <summary>A tube through the points with these radii (its cross-section squashed to <paramref name="flat"/> of its width, up and down: a bit is flat).</summary>
    private static SurfaceTool Tube(Vector3[] pts, float[] radius, int seg, bool faithful, float flat)
    {
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        if (!faithful) st.SetSmoothGroup(0);
        var rings = new Vector3[pts.Length][];
        for (int i = 0; i < pts.Length; i++)
        {
            var t = (i + 1 < pts.Length ? pts[i + 1] - pts[i] : pts[i] - pts[i - 1]).Normalized();
            var side = t.Cross(Vector3.Up).Normalized();
            var up = side.Cross(t).Normalized();
            rings[i] = new Vector3[seg + 1];
            for (int k = 0; k <= seg; k++)
            {
                float a = Mathf.Tau * k / seg;
                rings[i][k] = pts[i] + (side * Mathf.Cos(a) + up * Mathf.Sin(a) * flat) * radius[i];
            }
        }
        for (int i = 0; i + 1 < pts.Length; i++)
            for (int k = 0; k < seg; k++)
                Quad(st, rings[i][k], rings[i][k + 1], rings[i + 1][k + 1], rings[i + 1][k],
                    new((float)k / seg, i), new((float)(k + 1) / seg, i), new((float)(k + 1) / seg, i + 1), new((float)k / seg, i + 1), faithful);
        return st;
    }

    private static void Quad(SurfaceTool st, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, bool faithful)
    {
        void Tri(Vector3 p, Vector3 q, Vector3 r, Vector2 up, Vector2 uq, Vector2 ur)
        {
            var n = (q - p).Cross(r - p);
            if (n.LengthSquared() < 1e-14f) return;
            n = n.Normalized();
            // the 1997 look: one colour a face, its shade from the fixed light (both sides: the bowl is open at the top)
            var shade = faithful ? new Color(1, 1, 1) * (0.45f + 0.55f * Mathf.Abs(n.Dot(Light1997))) : Colors.White;
            shade.A = 1;
            foreach (var (v, uv) in new[] { (p, up), (q, uq), (r, ur) })
            {
                st.SetColor(shade);
                st.SetUV(uv);
                if (faithful) st.SetNormal(n);
                st.AddVertex(v);
            }
        }
        Tri(a, c, b, ua, uc, ub);
        Tri(a, d, c, ua, ud, uc);
    }

    // ---- materials ----

    private static StandardMaterial3D Briar(bool faithful) => faithful
        ? Flat(new Color(0.43f, 0.21f, 0.09f))
        : new StandardMaterial3D
        {
            AlbedoTexture = Grain, AlbedoColor = Colors.White, Roughness = 0.32f, Metallic = 0f, ClearcoatEnabled = true, Clearcoat = 0.6f, ClearcoatRoughness = 0.15f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

    private static StandardMaterial3D BitMaterial(bool faithful) => faithful
        ? Flat(new Color(0.07f, 0.065f, 0.06f))
        : new StandardMaterial3D { AlbedoColor = new Color(0.035f, 0.033f, 0.03f), Roughness = 0.22f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };

    private static StandardMaterial3D CoalMaterial(bool faithful) => faithful
        ? Flat(new Color(0.55f, 0.2f, 0.06f))
        : new StandardMaterial3D
        {
            AlbedoColor = new Color(0.1f, 0.06f, 0.04f), Roughness = 0.9f, EmissionEnabled = true, Emission = new Color(1f, 0.32f, 0.08f), EmissionEnergyMultiplier = 0.8f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

    /// <summary>The 1997 look's material: the colour times the face's baked shade, unlit, no texture.</summary>
    private static StandardMaterial3D Flat(Color c) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true, AlbedoColor = c, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    };

    private static ImageTexture? _grain;

    /// <summary>The briar's grain, made here: dark wavy streaks and birdseye flecks on a red-brown, 128 x 64, repeating around the bowl.</summary>
    private static ImageTexture Grain => _grain ??= MakeGrain();

    private static ImageTexture MakeGrain()
    {
        const int W = 128, H = 64;
        var img = Image.CreateEmpty(W, H, true, Image.Format.Rgba8);
        var rng = new System.Random(1953);
        var flecks = new (float X, float Y)[40];
        for (int i = 0; i < flecks.Length; i++) flecks[i] = (rng.NextSingle() * W, rng.NextSingle() * H);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float u = x / (float)W, v = y / (float)H;
                // flame grain: streaks up the bowl that wave around it
                float g = 0.5f + 0.5f * Mathf.Sin(Mathf.Tau * (6 * u + 0.6f * Mathf.Sin(Mathf.Tau * (v * 1.3f + 2 * u)) + 0.15f * Mathf.Sin(Mathf.Tau * 5 * v)));
                g = Mathf.Pow(g, 3);
                float f = 0;
                foreach (var (fx, fy) in flecks)
                {
                    float dx = Mathf.Abs(x - fx); dx = Mathf.Min(dx, W - dx);
                    float d2 = dx * dx + (y - fy) * (y - fy);
                    f = Mathf.Max(f, Mathf.Exp(-d2 / 1.5f));
                }
                var baseC = new Color(0.40f, 0.18f, 0.075f);
                var dark = new Color(0.17f, 0.07f, 0.03f);
                var c = baseC.Lerp(dark, 0.65f * g + 0.5f * f);
                img.SetPixel(x, y, c);
            }
        img.GenerateMipmaps();
        return ImageTexture.CreateFromImage(img);
    }

    // ---- the wisp ----

    /// <summary>One puff of the wisp: a camera-facing quad of the smoke sprite, its age in seconds and its sway.</summary>
    private sealed class Puff { public required MeshInstance3D Quad; public required StandardMaterial3D Mat; public float Age = -1, Sway; }
    private readonly List<Puff> _puffs = [];
    private float _nextPuff;
    private bool _faithful;
    private readonly System.Random _rng = new(23);   // drawing only: not the sim's random stream

    private const int Puffs = 8;
    private const float PuffLife = 2.8f, PuffEvery = PuffLife / Puffs, Rise = 0.012f;

    private void MakeWisp(bool faithful, uint layers)
    {
        foreach (var p in _puffs) p.Quad.QueueFree();
        _puffs.Clear();
        _faithful = faithful;
        for (int i = 0; i < Puffs; i++)
        {
            var mat = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoTexture = Smoke,
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, BillboardKeepScale = true, DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
                TextureFilter = faithful ? BaseMaterial3D.TextureFilterEnum.Nearest : BaseMaterial3D.TextureFilterEnum.Linear, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                AlbedoColor = new Color(0.92f, 0.92f, 0.9f, 0),
            };
            var quad = new MeshInstance3D { Name = $"Puff{i}", Mesh = new QuadMesh { Size = Vector2.One }, MaterialOverride = mat, Layers = layers, Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            AddChild(quad);
            _puffs.Add(new Puff { Quad = quad, Mat = mat });
        }
    }

    /// <summary>
    /// The wisp: a puff from the coal every 0.35 s, rising 1.2 cm a second up the bowl's axis with a slow sway, growing from 0.8 to
    /// 3 cm and fading in and out, faint (at most a fifth opaque; the 1997 look a little more, point-sampled). It lives in the eye's
    /// frame, as the pipe does: in a closed cab it rises with the car.
    /// </summary>
    public override void _Process(double delta)
    {
        if (!Visible || _puffs.Count == 0) return;
        float dt = (float)System.Math.Min(delta, 0.1);
        _nextPuff -= dt;
        var frame = BowlFrame();
        var from = frame * new Vector3(0, Coal + 0.003f, 0);
        foreach (var p in _puffs)
        {
            if (p.Age < 0)
            {
                if (_nextPuff > 0) continue;
                _nextPuff += PuffEvery;
                p.Age = 0; p.Sway = (float)_rng.NextDouble() * Mathf.Tau;
            }
            p.Age += dt;
            if (p.Age >= PuffLife) { p.Age = -1; p.Quad.Visible = false; continue; }
            float t = p.Age / PuffLife;
            var side = frame.Basis.X * (0.006f * t * Mathf.Sin(p.Sway + 2.2f * p.Age)) + frame.Basis.Z * (0.004f * t * Mathf.Cos(p.Sway + 1.7f * p.Age));
            float size = 0.008f + 0.022f * t;
            p.Quad.Transform = new Transform3D(Basis.Identity.Scaled(new Vector3(size, size, size)), from + Axis * (Rise * p.Age) + side);
            float a = (_faithful ? 0.28f : 0.2f) * Mathf.Min(1, t / 0.12f) * (1 - t);
            p.Mat.AlbedoColor = new Color(0.92f, 0.92f, 0.9f, a);
            p.Quad.Visible = true;
        }
        if (_nextPuff < -PuffEvery) _nextPuff = 0;
    }
}
