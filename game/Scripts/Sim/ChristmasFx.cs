using Godot;
using I76.Formats.Festive;

namespace I76.Game.Sim;

/// <summary>
/// The Christmas weapons' effects (docs/hidden-content.md §7), in both looks: a present going off throws coloured paper and gold stars that flutter down, a snowball bursts
/// into a puff of flakes and lumps. Pieces are squares tumbling on their own (a snow puff's soft discs in the modern look), kept in one mesh; made
/// at the first of them, so a game without the weapons has nothing of this.
/// </summary>
public partial class ChristmasFx : Node3D
{
    private struct Piece
    {
        public Vector3 At, Vel, Axis;
        public float Angle, Spin, Size, Age, Life, Drag, Fall, Floor;
        public Color Colour;
        public bool Puff;
    }

    private const int Most = 1400;
    private readonly List<Piece> _pieces = [];
    private MultiMeshInstance3D _paper = null!, _snow = null!;
    private StandardMaterial3D _snowMat = null!;
    /// <summary>The drawn ground's height (Godot y) under a Godot point.</summary>
    public Func<Vector3, float>? GroundAt { get; init; }
    public bool Modern { get; set; } = true;
    /// <summary>The scene's light on the pieces, 0..1.</summary>
    public float SceneLight { get; init; } = 1f;

    private static readonly Color[] Paper =
    [
        new(0.92f, 0.10f, 0.12f), new(0.10f, 0.62f, 0.24f), new(1f, 0.80f, 0.18f), new(0.16f, 0.38f, 0.92f), new(0.96f, 0.96f, 0.94f), new(0.78f, 0.22f, 0.86f), new(1f, 0.46f, 0.10f),
    ];

    public static bool Is(string effect) => effect.Equals(Christmas.GiftBurst, StringComparison.OrdinalIgnoreCase) || effect.Equals(Christmas.SnowPuff, StringComparison.OrdinalIgnoreCase);

    public override void _Ready()
    {
        var quad = new QuadMesh { Size = Vector2.One };
        MultiMeshInstance3D Make(string name, StandardMaterial3D mat)
        {
            var n = new MultiMeshInstance3D
            {
                Name = name, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = quad, InstanceCount = Most, VisibleInstanceCount = 0 },
                CustomAabb = new Aabb(new Vector3(-4000, -1000, -4000), new Vector3(8000, 2000, 8000)),
            };
            AddChild(n);
            return n;
        }
        _paper = Make("Paper", new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled });
        _snowMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoTexture = Soft(),
        };
        _snow = Make("Snow", _snowMat);
    }

    /// <summary>A soft round blot, white, its alpha falling to the edge.</summary>
    private static ImageTexture Soft()
    {
        const int n = 48;
        var img = Image.CreateEmpty(n, n, false, Image.Format.Rgba8);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float d = new Vector2(x + 0.5f - n / 2f, y + 0.5f - n / 2f).Length() / (n / 2f);
                img.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp(1.15f * (1 - d * d), 0, 1)));
            }
        return ImageTexture.CreateFromImage(img);
    }

    private static Vector3 Any() => new Vector3(GD.Randf() * 2 - 1, GD.Randf() * 2 - 1, GD.Randf() * 2 - 1).Normalized();

    private void Add(Piece p) { if (_pieces.Count < Most) _pieces.Add(p); }

    /// <summary>A present went off at a point: a fountain of paper out of a pale golden flash.</summary>
    public void Burst(Vector3 at)
    {
        float floor = GroundAt?.Invoke(at) ?? at.Y;
        for (int i = 0; i < 14; i++)
            Add(new Piece
            {
                At = at + Vector3.Up * 0.4f + Any() * 0.5f, Vel = (Any() + Vector3.Up * 0.8f) * (2f + 3f * GD.Randf()), Axis = Any(), Size = 0.8f + 0.9f * GD.Randf(), Life = 0.35f + 0.45f * GD.Randf(),
                Drag = 3.5f, Fall = -0.5f, Floor = floor - 1, Colour = i % 3 == 0 ? new Color(1f, 0.97f, 0.88f) : new Color(1f, 0.86f, 0.52f), Puff = true,
            });
        for (int i = 0; i < 230; i++)
        {
            var dir = (Any() * new Vector3(1, 0.5f, 1) + Vector3.Up * 0.9f).Normalized();
            Add(new Piece
            {
                At = at + Vector3.Up * 0.3f + Any() * 0.3f, Vel = dir * (4f + 11f * GD.Randf()), Axis = Any(), Angle = GD.Randf() * Mathf.Tau, Spin = 6f + 14f * GD.Randf(),
                Size = 0.09f + 0.13f * GD.Randf(), Life = 2.2f + 2.2f * GD.Randf(), Drag = 1.9f + GD.Randf(), Fall = 4.2f, Floor = floor, Colour = Paper[(int)(GD.Randi() % (uint)Paper.Length)],
            });
        }
    }

    /// <summary>A snowball burst at a point, flying along <paramref name="dir"/>: a white puff and lumps thrown on.</summary>
    public void Puff(Vector3 at, Vector3 dir)
    {
        float floor = GroundAt?.Invoke(at) ?? at.Y;
        var back = dir.LengthSquared() > 0.1f ? -dir.Normalized() : Vector3.Up;
        for (int i = 0; i < 12; i++)
            Add(new Piece
            {
                At = at + back * 0.25f + Any() * 0.18f, Vel = (Any() + back * 0.6f + Vector3.Up * 0.5f) * (1.2f + 2.2f * GD.Randf()), Axis = Any(), Size = 0.28f + 0.36f * GD.Randf(), Life = 0.4f + 0.45f * GD.Randf(),
                Drag = 3.2f, Fall = 0.6f, Floor = floor - 1, Colour = new Color(0.95f, 0.97f, 1f), Puff = true,
            });
        for (int i = 0; i < 46; i++)
            Add(new Piece
            {
                At = at + back * 0.15f + Any() * 0.12f, Vel = (Any() + back * 0.7f + Vector3.Up * 0.7f) * (2f + 5f * GD.Randf()), Axis = Any(), Angle = GD.Randf() * Mathf.Tau, Spin = 8f,
                Size = 0.05f + 0.09f * GD.Randf(), Life = 0.7f + 0.8f * GD.Randf(), Drag = 0.8f, Fall = 9.8f, Floor = floor, Colour = new Color(0.93f, 0.95f, 1f),
            });
    }

    /// <summary>Reindeer Dust falling from a flying car at a point: gold and white sparks that hang in the air behind it.</summary>
    public void Dust(Vector3 at, Vector3 vel)
    {
        for (int i = 0; i < 2; i++)
            Add(new Piece
            {
                At = at + Any() * 0.18f, Vel = vel * 0.15f + Any() * 0.7f, Axis = Any(), Angle = GD.Randf() * Mathf.Tau, Spin = 9f, Size = 0.05f + 0.06f * GD.Randf(), Life = 0.8f + 1.1f * GD.Randf(),
                Drag = 1.8f, Fall = 0.9f, Floor = at.Y - 200, Colour = GD.Randf() < 0.3f ? new Color(1f, 0.98f, 0.86f) : new Color(1f, 0.80f, 0.26f),
            });
        if (GD.Randf() < 0.35f)
            Add(new Piece
            {
                At = at + Any() * 0.1f, Vel = vel * 0.1f, Axis = Any(), Size = 0.22f + 0.2f * GD.Randf(), Life = 0.7f, Drag = 2f, Fall = 0.2f, Floor = at.Y - 200, Colour = new Color(1f, 0.84f, 0.40f), Puff = true,
            });
    }

    /// <summary>Snow shaken off a ball in flight.</summary>
    public void Shed(Vector3 at) => Add(new Piece
    {
        At = at + Any() * 0.1f, Vel = Any() * 0.5f, Axis = Any(), Angle = GD.Randf() * Mathf.Tau, Spin = 5f, Size = Modern ? 0.16f : 0.07f, Life = 0.45f, Drag = 2f, Fall = 2f, Floor = at.Y - 50, Colour = new Color(0.95f, 0.97f, 1f), Puff = Modern,
    });

    /// <summary>The floating origin moved: everything in the air goes with the world.</summary>
    public void Shift(Vector3 by) { for (int i = 0; i < _pieces.Count; i++) { var p = _pieces[i]; p.At += by; p.Floor += by.Y; _pieces[i] = p; } }

    public override void _Process(double delta)
    {
        float dt = Mathf.Min((float)delta, 0.1f);
        var cam = GetViewport()?.GetCamera3D();
        var face = cam?.GlobalBasis ?? Basis.Identity;
        float light = Mathf.Clamp(SceneLight, 0.3f, 1f);
        int np = 0, ns = 0;
        for (int i = _pieces.Count - 1; i >= 0; i--)
        {
            var p = _pieces[i];
            p.Age += dt;
            if (p.Age >= p.Life) { _pieces[i] = _pieces[^1]; _pieces.RemoveAt(_pieces.Count - 1); continue; }
            p.Vel += Vector3.Down * (p.Fall * dt);
            p.Vel *= MathF.Exp(-p.Drag * dt);
            p.At += p.Vel * dt;
            if (p.At.Y < p.Floor + 0.02f) { p.At.Y = p.Floor + 0.02f; p.Vel = Vector3.Zero; p.Spin = 0; }
            p.Angle += p.Spin * dt;
            _pieces[i] = p;
        }
        foreach (var p in _pieces)
        {
            float k = p.Age / p.Life;
            var c = p.Colour * light;
            if (p.Puff && Modern)
            {
                float s = p.Size * (0.6f + 1.4f * k);
                c.A = 0.7f * (1 - k);
                _snow.Multimesh.SetInstanceTransform(ns, new Transform3D(face.Scaled(Vector3.One * s), p.At));
                _snow.Multimesh.SetInstanceColor(ns++, c);
                continue;
            }
            // the 1997 look has no soft edges: a puff is a scatter of small white squares
            float size = p.Puff ? p.Size * 0.28f * (1 - k) : p.Size * Mathf.Min(1f, (1 - k) * 5f);
            c.A = 1;
            var basis = p.Puff ? face : new Basis(p.Axis, p.Angle);
            _paper.Multimesh.SetInstanceTransform(np, new Transform3D(basis.Scaled(Vector3.One * size), p.At));
            _paper.Multimesh.SetInstanceColor(np++, c);
        }
        _paper.Multimesh.VisibleInstanceCount = np;
        _snow.Multimesh.VisibleInstanceCount = ns;
    }
}
