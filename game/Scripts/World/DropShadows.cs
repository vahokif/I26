using Godot;
using I76.Game.Sim;

namespace I76.Game.World;

/// <summary>
/// The 1997 look's shadows, as the original draws them (it has no shadow map): every car and
/// scenery object whose centre lies within 50 units of the camera (view
/// depth) casts its light-facing faces along the light onto a plane laid on
/// the ground under it — a ray from its centre along the light, up to 128
/// units, to the ground; the plane through three heights 2 units around
/// the hit, and the projection is built along the
/// light. The 3D card filled the faces in palette colour 0xfe, flat and
/// opaque (T01: 27,27,27 over ground of every shade); the software renderer
/// darkened what lay under them through its shadow table, and both renderers
/// of the 1997 look do that (drop_shadow_1997.gdshader, SoftwarePalette.Shadow).
/// The original works per scene node; this casts each mesh as one.
/// </summary>
public partial class DropShadows : Node3D
{
    /// <summary>The ground height at a game-space (x, z).</summary>
    public required Func<float, float, float> Ground { get; init; }
    /// <summary>What a caster stands on: the height at a game-space (x, z) of the surface under a thing at height y (a bridge deck, else the terrain); the terrain's Ground without it.</summary>
    public Func<float, float, float, float>? Surface { get; init; }
    /// <summary>How many times <see cref="Ground"/> has fallen back so far (a drawn ground's page not made yet): a drape made meanwhile is not kept.</summary>
    public Func<int>? GroundMisses { get; init; }
    /// <summary>The floating origin: Godot space is game space minus it (Z mirrored).</summary>
    public required Func<System.Numerics.Vector3> Origin { get; init; }
    /// <summary>The meshes that cast now: the cars' parts and the scenery's (Static: it stays where it is).</summary>
    public required Func<IEnumerable<(Mesh Mesh, Transform3D Xf, bool Static)>> Casters { get; init; }
    /// <summary>Toward the light, in Godot space (i76_light_dir).</summary>
    public required Func<Vector3> Light { get; init; }
    /// <summary>The 1997 look at night: the light a caster centred at a global point takes its shadow from, null for the moon (NightLights).</summary>
    public Func<Vector3, Vector3?>? LightAt { get; init; }
    /// <summary>The modern look's feathered shadow: how dark where all layers meet (0..1).</summary>
    public float Strength { get; set; } = 0.55f;

    private const int Layers = 10;
    /// <summary>
    /// Where the shadows draw among the transparent things: the 1997 look's first of all, the modern look's layers after the skid marks
    /// (SkidMarks.Priority), so a shadow falls on a mark as on the ground under it.
    /// </summary>
    public const int FlatPriority = -120, SoftPriority = -100;
    private const float Spread = 0.09f;
    // the parameter names once: a string literal makes a new engine name every call
    private static readonly StringName LayerAlpha = "layer_alpha", Jitter = "jitter", SpreadName = "spread", FadeFrom = "fade_from", FadeTo = "fade_to",
        UseGround = "use_ground", AllFaces = "all_faces", PlaneName = "plane", CasterLight = "caster_light";
    private bool _soft;
    private ShaderMaterial? _soft0;
    private readonly ShaderMaterial[] _softMats = new ShaderMaterial[Layers];

    /// <summary>The modern look's soft layers instead of the 1997's one flat polygon.</summary>
    public bool Soft
    {
        get => _soft;
        set
        {
            // the looks lay the drapes on different ground (the heightfield, the modern look's own)
            if (_soft != value) { _draped.Clear(); _planes.Clear(); }
            _soft = value;
            for (int i = 0; i < _pool.Count; i++) _pool[i].MaterialOverride = _slots[i].Mat = _soft ? _soft0 : _mat;
        }
    }

    private float _strengthSet = float.NaN;
    private void SetStrength(float s)
    {
        _strengthSet = s;
        float a = 1f - Mathf.Pow(1f - Mathf.Clamp(s, 0f, 0.95f), 1f / Layers);
        foreach (var m in _softMats) m.SetShaderParameter(LayerAlpha, a);
        _far.SetShaderParameter(LayerAlpha, Mathf.Clamp(s, 0f, 0.95f));
    }

    /// <summary>
    /// What a pool slot's node was last given, so that a frame sets only what changed: a static caster's mesh, transform,
    /// plane and flags are the same frame after frame, and each set is an engine call (an instance parameter's a lookup
    /// and a buffer write besides).
    /// </summary>
    private sealed class Slot
    {
        public Material? Mat;
        public Mesh? Mesh;
        public Transform3D Xf;
        public Vector4 Plane, Light;
        public float UseGround = -1, AllFaces = -1;
        public bool Visible, LightSet;
        public float Margin;
    }
    private readonly List<Slot> _slots = [];

    private const float Reach = 50f;
    /// <summary>How far the modern look casts (m): Shadow Detail Low a moderate distance, High far; never past the camera's far plane. Shadows beyond <see cref="FeatherReach"/> are one flat layer and small casters drop out (<see cref="MinAngle"/>).</summary>
    public float SoftReach { get; set; } = 130f;
    private const float FeatherReach = 120f, MinAngle = 0.012f;
    private float _fadeAt = -1;
    private ShaderMaterial _far = null!;
    private readonly List<MeshInstance3D> _pool = [];
    private ShaderMaterial _mat = null!;

    private static Shader[]? _layerShaders;
    private static Shader? _farShader;

    /// <summary>
    /// The shaders (one per layer, as the stencil reference is in the code), made once for the run: a new Shader is compiled again,
    /// tens of ms for the set. On any thread (a mission building under its briefing makes them ahead of the node).
    /// </summary>
    public static void PrepareShaders()
    {
        if (_layerShaders is { } done && done.All(s => s is not null) && _farShader is not null) return;
        var code = GD.Load<Shader>("res://Shaders/drop_shadow_soft.gdshader").Code;
        var layers = _layerShaders ?? new Shader[Layers];
        for (int i = 0; i < Layers; i++) layers[i] ??= new Shader { Code = code.Replace("compare_not_equal, 1;", $"compare_not_equal, {i + 1};") };
        _farShader ??= new Shader { Code = code };
        _layerShaders = layers;
    }

    /// <summary>Made by <see cref="ReadySteps"/>, a step at a time, by whoever added it (a mission loading under its briefing), not all in <see cref="_Ready"/>.</summary>
    public bool Staged { get; init; }

    public override void _Ready()
    {
        if (!Staged) foreach (var _ in ReadySteps()) { }
    }

    /// <summary>What <see cref="_Ready"/> makes (the layers' materials), a null after each; all of it before the node is processed.</summary>
    public IEnumerable<object?> ReadySteps()
    {
        // first of the transparent things: it writes the opaque frame back darkened, which would wipe out a skid mark (or anything
        // else drawn on the ground) drawn before it; the original darkened whatever lay under it
        _mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/drop_shadow_1997.gdshader"), RenderPriority = FlatPriority };
        PrepareShaders();
        yield return null;
        for (int i = 0; i < Layers; i++)
        {
            // a Vogel disc: layer i at radius sqrt((i + .5) / n), turned by the golden angle
            float r = Mathf.Sqrt((i + 0.5f) / Layers), a = i * 2.39996f;
            // the stencil reference is a literal in the shader, so one shader per layer
            var m = new ShaderMaterial { Shader = _layerShaders![i] };
            m.SetShaderParameter(Jitter, new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r);
            m.SetShaderParameter(SpreadName, Spread);
            // the layer's own stencil reference: one pixel is covered once per layer
            // layer-major draw order across all casters (priority first), so one layer's stencil value covers a pixel once for every part
            m.RenderPriority = SoftPriority + i;
            if (i > 0) _softMats[i - 1].NextPass = m;
            _softMats[i] = m;
            yield return null;
        }
        _far = new ShaderMaterial { Shader = _farShader };   // one layer, with the first one's stencil reference
        _far.SetShaderParameter(Jitter, Vector2.Zero);
        _far.SetShaderParameter(SpreadName, Spread);
        _far.RenderPriority = SoftPriority;
        _soft0 = _softMats[0];
        SetStrength(Strength);
    }

    private readonly List<MeshInstance3D> _warm = [];

    /// <summary>
    /// The effects' rehearsal behind the loading card (Boot/Main.WarmSteps): these meshes (a car's parts) cast at <paramref name="at"/>,
    /// as a car's would, with the near shadow's layers and the far one's in the modern look, the flat one in 1997's. A car's shadow
    /// draws its parts' own vertex formats with these materials: the first other car to come within reach compiled 10 pipelines in that
    /// frame (about 1.5 s into a melee, a 30 ms frame). Nodes of their own, not the pool's; <see cref="EndWarm"/> frees them.
    /// </summary>
    public void Warm(IEnumerable<Mesh> meshes, Vector3 at)
    {
        if (_mat is null) return;
        var plane = new Vector4(0, 1, 0, at.Y - 1f);
        foreach (var mesh in meshes)
            foreach (var mat in _soft ? new Material[] { _soft0!, _far } : [_mat])
            {
                var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                AddChild(mi);
                mi.GlobalPosition = at;
                mi.SetInstanceShaderParameter(UseGround, 0f);
                mi.SetInstanceShaderParameter(AllFaces, 1f);
                mi.SetInstanceShaderParameter(PlaneName, plane);
                if (!_soft) mi.SetInstanceShaderParameter(CasterLight, new Vector4(0, 1, 0, 1));
                _warm.Add(mi);
            }
    }

    public void EndWarm()
    {
        foreach (var mi in _warm) if (IsInstanceValid(mi)) mi.QueueFree();
        _warm.Clear();
    }

    private float GroundY(Vector3 godot)
    {
        var o = Origin();
        var g = Coords.ToGame(godot) + o;
        return Ground(g.X, g.Z) - o.Y;
    }

    /// <summary>
    /// The most shadow instances a frame adds to the pool (the casters past it are left for the next frames: <see cref="Growing"/>).
    /// A mission loading under its briefing grows the first view's pool over a few frames instead of all in one; unlimited otherwise.
    /// </summary>
    public int GrowPerFrame { get; set; } = int.MaxValue;
    /// <summary>The last frame stopped at <see cref="GrowPerFrame"/>.</summary>
    public bool Growing { get; private set; }

    public override void _Process(double delta)
    {
        int used = 0, grown = 0;
        Growing = false;
        var origin = Origin();
        var light = Light().Normalized();
        if (origin != _drapedOrigin || light.DistanceTo(_drapedLight) > 0.002f) { _draped.Clear(); _planes.Clear(); _drapedOrigin = origin; _drapedLight = light; }   // the floating origin or the light moved
        _frame++;
        if (_soft && Strength != _strengthSet) SetStrength(Strength);
        if (Visible && GetViewport().GetCamera3D() is { } cam)
        {
            var eye = cam.GlobalPosition;
            var fwd = -cam.GlobalBasis.Z;
            var l = Light().Normalized();
            float reach = _soft ? Mathf.Min(SoftReach, cam.Far) : Reach;
            if (_soft && reach != _fadeAt) SetFade(_fadeAt = reach);
            _builds = 0;
            foreach (var (mesh, xf, isStatic) in Casters())
            {
                bool far = false;
                var centre = xf * mesh.GetAabb().GetCenter();
                if (_soft)
                {
                    // the modern look: how near the caster's bounds come to the eye, whichever way it looks. The original's view depth of the centre
                    // (below) dropped a bridge's or a building's shadow whenever the camera turned and the centre fell behind it, though the shadow lay in view (#91)
                    var world = xf * mesh.GetAabb();
                    var closest = new Vector3(Mathf.Clamp(eye.X, world.Position.X, world.End.X), Mathf.Clamp(eye.Y, world.Position.Y, world.End.Y), Mathf.Clamp(eye.Z, world.Position.Z, world.End.Z));
                    float dist = closest.DistanceTo(eye);
                    if (dist >= reach) continue;
                    far = dist > FeatherReach;
                    if (far && world.Size.Length() < dist * MinAngle) continue;   // too small on the screen to read from here
                }
                else
                {
                    float depth = (centre - eye).Dot(fwd);
                    if (depth <= 0 || depth >= reach) continue;
                }
                if (_soft && isStatic && _builds >= MaxBuilds && !DrapedReady(mesh, xf)) continue;   // built a few a frame, so the first sight of a town does not stall
                var cl = !_soft && LightAt?.Invoke(centre) is { } near ? near : l;
                if ((_soft && isStatic ? StaticPlane(mesh, xf, centre, cl) : Plane(centre, cl, !isStatic)) is not { } plane) continue;
                if (used == _pool.Count)
                {
                    if (grown++ >= GrowPerFrame) { Growing = true; break; }
                    var mi = new MeshInstance3D { MaterialOverride = _soft ? _soft0 : _mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                    AddChild(mi);
                    _pool.Add(mi);
                    _slots.Add(new Slot { Mat = mi.MaterialOverride, Visible = true });
                }
                var s = _pool[used];
                var last = _slots[used++];
                var draped = isStatic && cl == l ? Draped(mesh, xf, l) : null;   // under a car's own light at night the sun's drape would be wrong: the plane
                var want = !_soft ? _mat : far ? _far : _soft0;
                if (last.Mat != want) s.MaterialOverride = last.Mat = want;
                var shown = draped ?? mesh;
                if (last.Mesh != shown) s.Mesh = last.Mesh = shown;
                float useGround = draped is null ? 0f : 1f, allFaces = isStatic ? 0f : 1f;
                if (last.UseGround != useGround) s.SetInstanceShaderParameter(UseGround, last.UseGround = useGround);
                if (last.AllFaces != allFaces) s.SetInstanceShaderParameter(AllFaces, last.AllFaces = allFaces);
                if (last.Xf != xf) s.GlobalTransform = last.Xf = xf;
                if (last.Plane != plane) s.SetInstanceShaderParameter(PlaneName, last.Plane = plane);
                // the engine leaves out what is off the screen by the caster's own bounds, and a tower's or a balloon's shadow lies far from it:
                // the shadow went as the camera turned from what cast it (#267)
                float margin = ShadowDrape.CullMargin(new(plane.X, plane.Y, plane.Z, plane.W), N(centre), (xf * mesh.GetAabb()).Size.Y / 2, N(cl));
                if (last.Margin != margin) s.ExtraCullMargin = last.Margin = margin;
                if (!_soft)
                {
                    var cl4 = new Vector4(cl.X, cl.Y, cl.Z, 1f);
                    if (!last.LightSet || last.Light != cl4) { s.SetInstanceShaderParameter(CasterLight, cl4); last.Light = cl4; last.LightSet = true; }
                }
                if (!last.Visible) s.Visible = last.Visible = true;
            }
        }
        for (int i = used; i < _pool.Count; i++) if (_slots[i].Visible) _pool[i].Visible = _slots[i].Visible = false;
    }

    // the modern look's static casters' planes, each found again every few frames (a spread of them a frame): the drawn ground they
    // lie on changes only slowly, with the terrain's morph as the camera moves, and a scene has hundreds of them
    private readonly Dictionary<(Mesh, Vector3), (Vector4? Plane, int At)> _planes = [];
    private int _frame;
    private const int PlaneEvery = 8;

    private Vector4? StaticPlane(Mesh mesh, Transform3D xf, Vector3 centre, Vector3 l)
    {
        var key = (mesh, xf.Origin);
        bool seen = _planes.TryGetValue(key, out var known);
        if (seen && _frame - known.At < PlaneEvery) return known.Plane;
        if (_planes.Count > 4096) _planes.Clear();
        int misses = GroundMisses?.Invoke() ?? 0;
        var p = Plane(centre, l, false);
        // laid partly on the stand-in ground (the drawn ground's page on its way): found again next frame; a new one at a frame of its own
        // in the next few, so a town's planes do not all fall due together
        int at = (GroundMisses?.Invoke() ?? 0) != misses ? _frame - PlaneEvery : seen ? _frame : _frame - (int)((uint)key.GetHashCode() % PlaneEvery);
        _planes[key] = (p, at);
        return p;
    }

    private const int MaxBuilds = 3;
    private int _builds;

    private void SetFade(float reach)
    {
        foreach (var m in _softMats) { m.SetShaderParameter(FadeFrom, reach * 0.7f); m.SetShaderParameter(FadeTo, reach); }
        _far.SetShaderParameter(FadeFrom, reach * 0.7f); _far.SetShaderParameter(FadeTo, reach);
    }

    private bool DrapedReady(Mesh mesh, Transform3D xf)
    {
        var aabb = mesh.GetAabb();
        return Mathf.Max(aabb.Size.X, aabb.Size.Z) < 8f || _draped.ContainsKey((mesh, xf.Origin));
    }

    private readonly Dictionary<(Mesh, Vector3), ArrayMesh?> _draped = [];
    private System.Numerics.Vector3 _drapedOrigin;
    private Vector3 _drapedLight;

    /// <summary>
    /// A static caster of any size (a ramp, a bridge, a building on a slope) as a copy of its mesh whose each vertex
    /// carries where its own ray along the light meets the terrain, and its height above the terrain beneath it
    /// (CUSTOM0 xyz, w): the plane through one point is a poor stand-in over a whole ramp or bridge, where the
    /// ground falls away or rises beside it (the shadow floated in the air, or stood up the bank), and what lies
    /// under the ground casts nothing. Both looks: the 1997 look's one plane through the centre of a bridge over a canyon stood
    /// up the canyon wall as a black slab (Seminole). Cached per mesh and place; rebuilt when the light moves.
    /// </summary>
    private ArrayMesh? Draped(Mesh mesh, Transform3D xf, Vector3 l)
    {
        var aabb = mesh.GetAabb();
        if (Mathf.Max(aabb.Size.X, aabb.Size.Z) < 8f) return null;
        var key = (mesh, xf.Origin);
        if (_draped.TryGetValue(key, out var hit)) return hit;
        if (_draped.Count > 2048) _draped.Clear();
        _builds++;
        int misses = GroundMisses?.Invoke() ?? 0;
        var result = new ArrayMesh();
        for (int i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            if (mesh is ArrayMesh am && am.SurfaceGetPrimitiveType(i) != Mesh.PrimitiveType.Triangles) continue;
            var arrays = mesh.SurfaceGetArrays(i);
            if (arrays[(int)Mesh.ArrayType.Vertex].As<Vector3[]>() is not { Length: > 0 } verts) continue;
            var norms = arrays[(int)Mesh.ArrayType.Normal].As<Vector3[]>();
            var index = arrays[(int)Mesh.ArrayType.Index].As<int[]>();
            int tris = (index is { Length: > 0 } ? index.Length : verts.Length) / 3;
            // each triangle cut small, and each corner given its own point on the ground; a triangle whose corners fall either side of a cliff's rim
            // would hang across the gap as a sheet (the shadow floating under Seminole's bridge, a ramp's on Rift's rim), so one whose sides do not
            // follow the ground is left out (ShadowDrape.Drape)
            var pv = new List<Vector3>(); var pn = new List<Vector3>(); var pc = new List<float>();
            for (int t = 0; t < tris; t++)
            {
                int i0 = index is { Length: > 0 } ? index[t * 3] : t * 3, i1 = index is { Length: > 0 } ? index[t * 3 + 1] : t * 3 + 1, i2 = index is { Length: > 0 } ? index[t * 3 + 2] : t * 3 + 2;
                Vector3 Nrm(int k) => norms is { Length: > 0 } ? norms[k] : Vector3.Up;
                foreach (var tri in ShadowDrape.Split((N(verts[i0]), N(Nrm(i0))), (N(verts[i1]), N(Nrm(i1))), (N(verts[i2]), N(Nrm(i2))), ShadowDrape.MaxEdge))
                {
                    if (ShadowDrape.Drape(N(xf * V(tri[0].P)), N(xf * V(tri[1].P)), N(xf * V(tri[2].P)), N(l), GroundN) is not { } hits) continue;
                    for (int k = 0; k < 3; k++) { pv.Add(V(tri[k].P)); pn.Add(V(tri[k].N)); pc.Add(hits[k].P.X); pc.Add(hits[k].P.Y); pc.Add(hits[k].P.Z); pc.Add(hits[k].H); }
                }
            }
            if (pv.Count == 0) continue;
            var cut = new Godot.Collections.Array();
            cut.Resize((int)Mesh.ArrayType.Max);
            cut[(int)Mesh.ArrayType.Vertex] = pv.ToArray();
            cut[(int)Mesh.ArrayType.Normal] = pn.ToArray();
            cut[(int)Mesh.ArrayType.Custom0] = pc.ToArray();
            result.AddSurfaceArrays(Mesh.PrimitiveType.Triangles, cut, (Mesh.ArrayFormat)((uint)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift));
        }
        var r = result.GetSurfaceCount() > 0 ? result : null;
        // laid partly on the stand-in ground (the drawn ground's pages on their way): made again on a later frame
        if ((GroundMisses?.Invoke() ?? 0) == misses) _draped[key] = r;
        return r;
    }

    private float SurfaceN(float x, float y, float z)
    {
        var o = Origin();
        var g = Coords.ToGame(new Vector3(x, y, z)) + o;
        return (Surface?.Invoke(g.X, g.Y, g.Z) ?? Ground(g.X, g.Z)) - o.Y;
    }

    private static System.Numerics.Vector3 N(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 V(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private float GroundN(float x, float z) => GroundY(new Vector3(x, 0, z));

    /// <summary>ShadowDrape.Plane in Godot space; a car's plane may be a bridge deck's (the structure query is too dear for every prop in reach, which stand on the terrain).</summary>
    private Vector4? Plane(Vector3 centre, Vector3 l, bool onStructures) =>
        ShadowDrape.Plane(N(centre), N(l), onStructures ? SurfaceN : (x, _, z) => GroundN(x, z)) is { } p ? new Vector4(p.X, p.Y, p.Z, p.W) : null;
}
