using Godot;

namespace I76.Game.Sim;

/// <summary>
/// The modern look's smoke, drawn as a layer of its own. Every puff of every smoke (DamageSmoke, RocketSmoke, ChemClouds) hands
/// its MultiMesh buffer to <see cref="Submit"/> instead of drawing it; a CompositorEffect on the main camera then draws them all
/// after the opaque pass, into two half-size buffers (the damage_smoke_modern shader ported to GLSL, each puff soft against the
/// scene's depth, so a wall or a car in front still hides it), adding the puffs' optical depths and their depth-weighted colours
/// (SmokeSum: no order, no cap), and smoke_layer.gdshader lays the sum over the scene: many puffs build toward opaque, the smoke
/// by the eye held to SmokeSum.NearCap. The second buffer holds the smoke's depth-weighted distance and its near share per pixel,
/// which the lamp glares read to dim themselves when smoke lies in front of them.
///
/// Forward+ only (a CompositorEffect, and the RenderingDevice); in the Compatibility renderer, or if the effect cannot
/// be set up, <see cref="Active"/> stays false and each smoke draws itself as before, its puffs capped one by one
/// (the shader's a_cap). I76_SMOKE_LAYER=0 leaves the layer out; the layer is two thirds of the picture's size each way, half or the
/// whole of it ([port] smoke_layer_res, SmokeDial; I76_SMOKE_SCALE=N draws it at 1/N size for a run). Under the rebuilt smoke
/// (SmokeModel) the composite caps the stacked opacity (SmokeRules.Capped) from a third target, the tight young smoke's depth.
/// </summary>
public partial class SmokeLayer : Node3D
{
    /// <summary>The layer is drawing the smoke: the systems submit their puffs instead of drawing them.</summary>
    public static bool Active => _enabled && !_failed;
    /// <summary>The per-puff cap of the stand-in drawn without the layer (MirrorDraw: I76_MIRROR_SMOKE=billows), 0..1; the layer itself has none (SmokeSum).</summary>
    public static float Cap { get; } = float.TryParse(System.Environment.GetEnvironmentVariable("I76_SMOKE_CAP"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float c) ? Math.Clamp(c, 0f, 1f) : 0.65f;
    private static readonly bool CapHooked = System.Environment.GetEnvironmentVariable("I76_SMOKE_CAP") is { Length: > 0 };
    public static float SceneLight { get; set; } = 1f;
    /// <summary>The composite quad's layer, which the mirror's and the weapon camera's cull masks leave out (they have no layer to composite).</summary>
    public const uint QuadLayer = 1u << 7;
    /// <summary>The layer of the puffs drawn for the rear-view mirror alone (MirrorDraw).</summary>
    public const uint MirrorLayer = 1u << 8;
    /// <summary>The rear-view mirror's camera, which the layer's compositor does not run on (set by Cockpit).</summary>
    public static Camera3D? MirrorCamera { get; set; }
    /// <summary>The door mirrors' cameras (left, right; set by Cockpit): they show the mirror's puffs too, the rear mirror on or off.</summary>
    public static readonly Camera3D?[] DoorMirrorCameras = new Camera3D?[2];

    /// <summary>
    /// Where the mirrors look from this frame: the first mirror camera there is (rear, then the doors; all ride on the car), its far clip;
    /// null without one. The smokes pick the mirrors' puffs by distance from here, not by the main view's depth (which leaves out
    /// everything behind the car, what the mirrors show).
    /// </summary>
    public static (Vector3 Eye, float Far, Camera3D Cam, Vector3 Back)? MirrorEye()
    {
        foreach (var c in (ReadOnlySpan<Camera3D?>)[MirrorCamera, DoorMirrorCameras[0], DoorMirrorCameras[1]])
            if (c is not null && GodotObject.IsInstanceValid(c) && c.IsInsideTree()) return (c.GlobalPosition, c.Far, c, -c.GlobalBasis.Z);   // (the rear mirror looks back; a door's back and out)
        return null;
    }

    /// <summary>
    /// A puff for the mirrors (the MultiMesh buffer layout) at <paramref name="o"/>: as the main view would draw it, a haze puff's density
    /// eased by its distance from the mirror's eye as the main view's is by its depth. False: out of the mirrors' reach.
    /// </summary>
    public static bool MirrorPuff(float[] to, int o, Vector3 at, float size, float life, float dens, float dark, float seed, float reach, (Vector3 Eye, float Far, Camera3D Cam, Vector3 Back) eye)
    {
        float dist = at.DistanceTo(eye.Eye), far = MathF.Min(reach, eye.Far);
        if (dist < SmokeWindow.Near || dist > far + size * 0.5f) return false;
        // what lies ahead of the car no mirror shows: left out (a puff reaching back past the mirrors' plane is kept)
        if ((at - eye.Eye).Dot(eye.Back) < -(size + 3f)) return false;
        if (dens < 0.002f) return false;
        to[o] = size; to[o + 1] = 0; to[o + 2] = 0; to[o + 3] = at.X;
        to[o + 4] = 0; to[o + 5] = size; to[o + 6] = 0; to[o + 7] = at.Y;
        to[o + 8] = 0; to[o + 9] = 0; to[o + 10] = size; to[o + 11] = at.Z;
        to[o + 12] = life; to[o + 13] = dens; to[o + 14] = dark; to[o + 15] = seed;
        return true;
    }

    /// <summary>
    /// The global i76_smoke_cap for a frame: 0 while no view has smoke to composite, else 1 (the layer is in use; smoke_cap.gdshaderinc).
    /// Every composite (the main view's and each mirror's) reads the one global, so it must be set while the mirrors alone have puffs
    /// (<paramref name="mirrors"/>).
    /// </summary>
    public static float CapFor(bool main, bool mirrors) => main || mirrors ? 1f : 0f;

    /// <summary>The layer shown, and its cap given to the scene's shaders, as the puffs submitted now ask (none: hidden; the effects' rehearsal ends so).</summary>
    public void Settle()
    {
        if (_quad is null) return;
        int total, mirrorTotal;
        lock (Lock) { total = _fieldCount; mirrorTotal = _fieldCount; foreach (var s in Slots.Values) total += s.Count; foreach (var s in MirrorSlots.Values) mirrorTotal += s.Count; }
        _hasPuffs = total > 0;
        RenderingServer.GlobalShaderParameterSet(SmokeCapName, CapFor(_ready && total > 0, mirrorTotal > 0));
        _quad.Visible = _ready && total > 0;
    }

    /// <summary>The stand-in's per-puff cap now (the layer's hook, else at least 0.85: the density dialled in play), for MirrorDraw.</summary>
    public static float CapNow => CapHooked ? Cap : MathF.Max(Cap, 0.85f);

    // room for every smoke's pool at the longest [port] smoke_linger (SmokeLinger: the pools grow with it)
    private const int Capacity = 48000, Floats = 12, MaxLights = 16, UboFloats = 96 + MaxLights * 12 + 8;
    private static readonly float? ScaleHook = float.TryParse(System.Environment.GetEnvironmentVariable("I76_SMOKE_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sc) && sc >= 1 ? sc : null;
    /// <summary>The layer's size, 1/N of the picture each way: the hook, else the lever (SmokeDial's layer_res: half, two thirds, full).</summary>
    public static float Scale => ScaleHook ?? LayerRes.Divisor((int)SmokeTune.Get("layer_res", LayerRes.Default));
    private static bool _ready, _failed, _enabled;
    private static readonly object Lock = new();
    private static readonly Dictionary<object, (float[] Data, int Count)> Slots = [];

    /// <summary>
    /// A smoke's puffs for this frame, in its MultiMesh buffer layout (16 floats a puff: the basis with the size on its
    /// diagonal and the position in the last column of each row, then the custom data), far to near; replaces what the
    /// owner submitted before.
    /// </summary>
    public static void Submit(object owner, float[] buf, int count, System.Numerics.Vector3 tint)
    {
        lock (Lock)
        {
            Slots.TryGetValue(owner, out var slot);
            if (slot.Data is null || slot.Data.Length < count * Floats)
            {
                // a released smoke's array when one is large enough (a rocket's smoke comes and goes with the rocket)
                int need = Math.Max(count, 256) * Floats, at = Spare.FindIndex(a => a.Length >= need);
                if (at >= 0) { slot.Data = Spare[at]; Spare.RemoveAt(at); } else slot.Data = new float[need];
            }
            for (int j = 0; j < count; j++)
            {
                int o = j * 16, q = j * Floats;
                var d = slot.Data;
                d[q] = buf[o + 3]; d[q + 1] = buf[o + 7]; d[q + 2] = buf[o + 11]; d[q + 3] = buf[o];
                d[q + 4] = buf[o + 12]; d[q + 5] = buf[o + 13]; d[q + 6] = buf[o + 14]; d[q + 7] = buf[o + 15];
                d[q + 8] = tint.X; d[q + 9] = tint.Y; d[q + 10] = tint.Z; d[q + 11] = MathF.Max(SoftDistance, 0.3f * buf[o]);   // a wide puff meets the scene more softly
            }
            Slots[owner] = (slot.Data, count);
            // nothing for the main view now: nothing for the mirrors either, unless the smoke hands them their own after this (SubmitMirror)
            if (count == 0 && MirrorSlots.TryGetValue(owner, out var m)) MirrorSlots[owner] = (m.Data, 0);
        }
    }

    /// <summary>
    /// A smoke's puffs for the mirrors this frame (the same layout as <see cref="Submit"/>): every puff within the mirrors' reach of the car,
    /// whichever way the main view looks (SmokeLayer.MirrorPuff); the rear and door mirrors draw them through the same layer as the main view.
    /// </summary>
    public static void SubmitMirror(object owner, float[] buf, int count, System.Numerics.Vector3 tint)
    {
        lock (Lock) Fill(MirrorSlots, owner, buf, count, tint);
    }

    private static readonly Dictionary<object, (float[] Data, int Count)> MirrorSlots = [];

    /// <summary>The mirrors draw the real smoke layer (the default); I76_MIRROR_SMOKE=billows: the thinner stand-in (MirrorDraw), as before.</summary>
    public static bool MirrorsDrawLayer => Active && !MirrorBillowsHook;
    private static readonly bool MirrorBillowsHook = System.Environment.GetEnvironmentVariable("I76_MIRROR_SMOKE") == "billows";

    /// <summary>The layers of the mirrors' composite quads (rear, door left, door right).</summary>
    public static readonly uint[] MirrorQuadLayers = [1u << 10, 1u << 11, 1u << 12];
    public const uint MirrorQuads = (1u << 10) | (1u << 11) | (1u << 12);

    /// <summary>A mirror camera's cull mask with its smoke: its own composite quad (view 1 rear, 2 and 3 the doors), or the stand-in's puffs.</summary>
    public static uint MirrorMask(uint mask, int view) =>
        MirrorsDrawLayer ? (mask & ~MirrorLayer & ~MirrorQuads) | MirrorQuadLayers[view - 1] : (mask & ~MirrorQuads) | MirrorLayer;

    /// <summary>Whether a node is a mirror's composite quad or under one (kept for the mission once its camera has been seen).</summary>
    public static bool KeepsForMirror(Node n) =>
        n.Name.ToString().StartsWith("SmokeCompositeMirror", StringComparison.Ordinal) || (n.GetParent() is { } p && p.Name.ToString().StartsWith("SmokeCompositeMirror", StringComparison.Ordinal));

    /// <summary>The mirrors' layers: each mirror camera there is gets the layer's compositor and a composite quad of its own.</summary>
    private void MirrorViews()
    {
        int total;
        lock (Lock) { total = _fieldCount; foreach (var s in MirrorSlots.Values) total += s.Count; }
        _mirrorAbOff = MirrorAb && (long)(System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency / 1500) % 2 == 1;
        if (_mirrorAbOff) total = 0;
        for (int i = 1; i < Views.Length; i++)
        {
            var v = Views[i];
            var cam = i == 1 ? MirrorCamera : DoorMirrorCameras[i - 2];
            bool on = MirrorsDrawLayer && cam is not null && IsInstanceValid(cam) && cam.IsInsideTree();
            if (!on) { if (v.Quad is not null) v.Quad.Visible = false; continue; }
            // beside the camera's other effects (Mirror Rate Smooth's depth, MirrorDepth), not a compositor of its own over them
            v.Effect ??= new SmokeEffect(v);
            v.Slot.Keep(cam!, v.Effect, true);
            v.Far = cam!.Far;
            // its smoke's bits (the cockpit may have set the mask before the layer was up): its own quad, not the stand-in's puffs
            uint mask = MirrorMask(cam.CullMask, i);
            if (cam.CullMask != mask) cam.CullMask = mask;
            if (v.Quad is null)
            {
                v.Mat = new ShaderMaterial { Shader = _mat!.Shader, RenderPriority = CompositePriority };
                v.Quad = new MeshInstance3D
                {
                    Name = $"SmokeCompositeMirror{i}", Mesh = new QuadMesh { Size = Vector2.One }, MaterialOverride = v.Mat, Visible = false, Layers = MirrorQuadLayers[i - 1],
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, CustomAabb = new Aabb(new Vector3(-1e6f, -1e6f, -1e6f), new Vector3(2e6f, 2e6f, 2e6f)),
                };
                AddChild(v.Quad);
                v.SootMat = SootQuad(v.Quad, MirrorQuadLayers[i - 1]);
            }
            if (v.Version != v.Seen) { v.Seen = v.Version; v.Tex.TextureRdRid = v.T0; v.TexD.TextureRdRid = v.T1; v.TexY.TextureRdRid = v.T2; v.Mat!.SetShaderParameter(LayerName, v.Tex); v.Mat!.SetShaderParameter(LayerDName, v.TexD); v.Mat!.SetShaderParameter(LayerYName, v.TexY); v.SootMat?.SetShaderParameter(LayerDName, v.TexD); }
            Composite(v.Mat!, v.SootMat);
            // only in its own mirror's picture: a camera of another size (the weapon camera) that shows its layer draws nothing of it
            v.Mat!.SetShaderParameter(ViewSizeName, cam.GetViewport() is SubViewport sv ? (Vector2)sv.Size : Vector2.Zero);
            v.SootMat?.SetShaderParameter(ViewSizeName, cam.GetViewport() is SubViewport sv2 ? (Vector2)sv2.Size : Vector2.Zero);
            v.Quad.Visible = v.Version > 0 && total > 0;
            if (Stats && i == 1 && (++_mirrorStat % 120) == 0) GD.Print($"smoke mirror: view {i} quad {v.Quad.Visible} mask {cam.CullMask:x} comp {cam.Compositor?.CompositorEffects.Contains(v.Effect) == true} puffs {total} targets {v.Size.X}x{v.Size.Y} version {v.Version} far {cam.Far:0} at {(cam.GetViewport() as SubViewport)?.Size}");
        }
    }
    private static readonly StringName LayerName = "layer", LayerDName = "layer_d", LayerYName = "layer_y", ViewSizeName = "view_size", ShadeName = "shade_w", CapName = "cap", SootExtraName = "soot_extra";

    /// <summary>
    /// A composite's levers for the frame: the thick smoke's darkening is the parcels' own (shade_w) and the stacked opacity is
    /// capped (SmokeRules.CapYoung, CapOld).
    /// </summary>
    private static void Composite(ShaderMaterial mat, ShaderMaterial? soot)
    {
        // Fire & Smoke at Original: the composite as before the row (a soft cap on the stacked opacity, no darkening, no soot)
        bool rebuilt = FireSmoke.On;
        mat.SetShaderParameter(ShadeName, rebuilt ? ModelShade : 0f);
        if (ProbeHook is { Length: > 0 } probe)
        {
            float fix = float.TryParse(probe, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float pf) ? pf : -1f;
            mat.SetShaderParameter("probe", new Vector2(1f, fix));
            soot?.SetShaderParameter("probe_off", fix >= 0f);
        }
        mat.SetShaderParameter(CapName, rebuilt ? new Vector2(SmokeRules.CapYoung, SmokeRules.CapOld) : new Vector2(-OriginalCap, 0f));
        var extra = rebuilt ? SootExtra * SmokeRules.Brown : Vector3.Zero;
        mat.SetShaderParameter(SootExtraName, extra);
        soot?.SetShaderParameter(SootExtraName, extra);
    }
    /// <summary>The most opaque the smoke got before the row (the composite's soft cap at Original).</summary>
    public const float OriginalCap = 0.65f;
    private static int _mirrorStat;
    /// <summary>The mirrors' layers' size, 1/N of their pictures (I76_MIRROR_SMOKE_SCALE, 2 as the main view's by default).</summary>
    private static readonly float MirrorScale = int.TryParse(System.Environment.GetEnvironmentVariable("I76_MIRROR_SMOKE_SCALE"), out int ms) && ms >= 1 ? ms : 2;
    /// <summary>I76_MIRROR_SMOKE_AB=1: the mirrors' smoke drawn in alternate 1.5 s spans of the stopwatch (FrameProfiler's clock), for its cost within one run.</summary>
    private static readonly bool MirrorAb = System.Environment.GetEnvironmentVariable("I76_MIRROR_SMOKE_AB") == "1";
    private static volatile bool _mirrorAbOff;

    private static void Fill(Dictionary<object, (float[] Data, int Count)> slots, object owner, float[] buf, int count, System.Numerics.Vector3 tint)
    {
        slots.TryGetValue(owner, out var slot);
        if (slot.Data is null || slot.Data.Length < count * Floats)
        {
            int need = Math.Max(count, 256) * Floats, at = Spare.FindIndex(a => a.Length >= need);
            if (at >= 0) { slot.Data = Spare[at]; Spare.RemoveAt(at); } else slot.Data = new float[need];
        }
        for (int j = 0; j < count; j++)
        {
            int o = j * 16, q = j * Floats;
            var d = slot.Data;
            d[q] = buf[o + 3]; d[q + 1] = buf[o + 7]; d[q + 2] = buf[o + 11]; d[q + 3] = buf[o];
            d[q + 4] = buf[o + 12]; d[q + 5] = buf[o + 13]; d[q + 6] = buf[o + 14]; d[q + 7] = buf[o + 15];
            d[q + 8] = tint.X; d[q + 9] = tint.Y; d[q + 10] = tint.Z; d[q + 11] = MathF.Max(SoftDistance, 0.3f * buf[o]);   // a wide puff meets the scene more softly
        }
        slots[owner] = (slot.Data, count);
    }

    /// <summary>A smoke that leaves the tree: its slot is dropped (it holds the smoke, and what the smoke holds, as long as it is in the table).</summary>
    public static void Release(object owner)
    {
        lock (Lock)
        {
            if (Slots.Remove(owner, out var slot) && slot.Data is { } data && Spare.Count < MaxSpare) Spare.Add(data);
            if (MirrorSlots.Remove(owner, out var ms) && ms.Data is { } md && Spare.Count < MaxSpare) Spare.Add(md);
        }
    }

    /// <summary>The arrays of smokes released, kept for the next ones (at most <see cref="MaxSpare"/>).</summary>
    private static readonly List<float[]> Spare = [];
    private const int MaxSpare = 16;

    /// <summary>
    /// The composite's place among the transparent things: after the keyed cut-out faces (wheel discs, signs, fences:
    /// <see cref="KeyedPriority"/>, the lowest), before everything else. Those faces are anti-aliased by alpha to coverage, which
    /// puts them in the engine's alpha pass, after the opaque pass the layer reads its depth from and (at the default priority)
    /// after the composite: a wheel was drawn over the smoke in front of it. They now write their depth ahead of the opaque pass
    /// (depth_prepass_alpha), so the layer hides the smoke behind them, and are drawn before the composite, so the smoke in front
    /// of them covers them. The soot pass is one under the composite.
    /// </summary>
    public const int KeyedPriority = (int)Material.RenderPriorityMin, CompositePriority = (int)Material.RenderPriorityMin + 2;

    /// <summary>I76_SMOKE_PROBE (captures: measuring the smoke's real opacity on the screen): "black" draws the smoke black at its own opacity; a number draws it black at that fixed opacity wherever there is smoke (the frame to compare against).</summary>
    private static readonly string? ProbeHook = System.Environment.GetEnvironmentVariable("I76_SMOKE_PROBE");

    private const float SoftDistance = 1.5f;
    /// <summary>The composite's thick-smoke darkening under the rebuilt smoke (smoke_layer.gdshader's shade_w).</summary>
    private const float ModelShade = 0.35f;
    private ShaderMaterial? _sootMat;

    /// <summary>
    /// b3: the soot's pass under a composite quad (smoke_layer_soot.gdshader): a child of it (shown and hidden with it), drawn before
    /// it, multiplying the scene by soot's extra extinction of green and blue.
    /// </summary>
    private static ShaderMaterial SootQuad(MeshInstance3D quad, uint layers)
    {
        var mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/smoke_layer_soot.gdshader"), RenderPriority = CompositePriority - 1 };
        quad.AddChild(new MeshInstance3D
        {
            Name = "Soot", Mesh = new QuadMesh { Size = Vector2.One }, MaterialOverride = mat, Layers = layers,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, CustomAabb = new Aabb(new Vector3(-1e6f, -1e6f, -1e6f), new Vector3(2e6f, 2e6f, 2e6f)),
        });
        return mat;
    }

    /// <summary>Soot's extra extinction of red, green and blue per unit of its optical depth (the smoke's own depth is the red's).</summary>
    public static Vector3 SootExtra => new(0f, 0.1f, 0.28f);
    /// <summary>I76_SMOKE_DEPTH_VIEW=1: the layer draws each puff as a square showing the scene's depth as the layer reads it (a cycle of hues for each doubling of the distance, red where the scene is nearer than the puff), to check its depth test on a new GPU or backend.</summary>
    private static readonly bool DepthView = System.Environment.GetEnvironmentVariable("I76_SMOKE_DEPTH_VIEW") == "1";

    // ---- main thread: the compositor on the camera, the composite quad, the layer textures, the globals ----
    private MeshInstance3D? _quad;
    private ShaderMaterial? _mat;
    private readonly Texture2Drd _t0 = new(), _t1 = new(), _t2 = new();
    private int _seen;
    private CompositorEffect? _effect;
    private readonly CompositorShare.Slot _mainSlot = new();
    private DirectionalLight3D? _sun;
    private static volatile bool _hasPuffs;
    private static readonly float[] CabInv = new float[16];
    private static float _cabHalfX, _cabHalfY, _cabHalfZ;
    private static System.Numerics.Vector3 _toSun = new(0.3f, 0.8f, 0.5f);
    private static bool _off;
    private static readonly float[] _lights = new float[MaxLights * 12];
    private static int _lightCount;
    private static readonly Vector4[] LightVec = new Vector4[MaxLights * 3];
    private readonly List<Light3D> _lamps = [];
    private bool _lampsFound;

    public override void _Ready()
    {
        // the lamps: one search of the tree, then kept as lights come and go (a search of the whole tree, thousands of plant and
        // ground nodes, cost a millisecond a frame on average when it ran every sixth frame)
        GetTree().NodeAdded += OnNodeAdded;
        GetTree().NodeRemoved += OnNodeRemoved;
        _off = System.Environment.GetEnvironmentVariable("I76_SMOKE_LAYER") == "0";
        if (_off || RenderingServer.GetCurrentRenderingMethod() != "forward_plus" || RenderingServer.GetRenderingDevice() is null) { _failed = true; return; }
        _effect = new SmokeEffect(Views[0]);
        _mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/smoke_layer.gdshader"), RenderPriority = CompositePriority };
        GD.Print($"smoke layer: components {(SmokeSources.On ? "on" : "off")}, layer 1/{Scale:0.##}");
        _quad = new MeshInstance3D
        {
            Name = "SmokeComposite", Mesh = new QuadMesh { Size = Vector2.One }, MaterialOverride = _mat, Visible = false, Layers = QuadLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, CustomAabb = new Aabb(new Vector3(-1e6f, -1e6f, -1e6f), new Vector3(2e6f, 2e6f, 2e6f)),
        };
        AddChild(_quad);
        _sootMat = SootQuad(_quad, QuadLayer);
        _enabled = true;
    }

    private void OnNodeAdded(Node n)
    {
        if (_lampsFound && n is SpotLight3D or OmniLight3D && !_lamps.Contains((Light3D)n)) _lamps.Add((Light3D)n);
    }

    private void OnNodeRemoved(Node n)
    {
        if (n is SpotLight3D or OmniLight3D) _lamps.Remove((Light3D)n);
    }

    public override void _ExitTree()
    {
        GetTree().NodeAdded -= OnNodeAdded;
        GetTree().NodeRemoved -= OnNodeRemoved;
        // the mirrors' quads are this layer's children, freed with it: the views (kept for the process) make new ones in the next
        // mission (a second mission in one run, a roguetrip's next job, used the freed ones: ObjectDisposedException every frame)
        foreach (var v in Views) { v.Quad = null; v.Mat = null; v.SootMat = null; v.Seen = 0; }
    }

    public override void _Process(double delta)
    {
        using var _view = Hitch.Time(Hitch.Phase.Views);
        var cam = GetViewport().GetCamera3D();
        if (cam is not null && (cam.CullMask & (MirrorLayer | MirrorQuads)) != 0) cam.CullMask &= ~(MirrorLayer | MirrorQuads);   // the mirrors' own smoke is for their cameras alone
        if (_off || _failed || _quad is null)
        {
            // no layer (the Compatibility renderer, or I76_SMOKE_LAYER=0): the smokes draw themselves, lit by these lights
            GatherLights(cam);
            return;
        }
        if (cam is not null && _effect is not null) _mainSlot.Keep(cam, _effect, true);   // beside the heat shimmer's
        if (cam is not null) Views[0].Far = cam.Far;
        if (Views[0].Version != _seen)
        {
            _seen = Views[0].Version;
            _t0.TextureRdRid = Views[0].T0; _t1.TextureRdRid = Views[0].T1; _t2.TextureRdRid = Views[0].T2;
            _mat!.SetShaderParameter(LayerName, _t0);
            _mat!.SetShaderParameter(LayerDName, _t1);
            _mat!.SetShaderParameter(LayerYName, _t2);
            _sootMat?.SetShaderParameter(LayerDName, _t1);
            RenderingServer.GlobalShaderParameterSet("i76_smoke", _t1);
            _ready = true;
            GD.Print($"smoke layer: on, {Views[0].Size.X}x{Views[0].Size.Y}, depths added (near cap {SmokeSum.NearCap})");
        }
        int total, mirrorTotal;
        lock (Lock) { total = 0; mirrorTotal = 0; foreach (var s in Slots.Values) total += s.Count; foreach (var s in MirrorSlots.Values) mirrorTotal += s.Count; total += _fieldCount; mirrorTotal += _fieldCount; }
        _hasPuffs = total > 0;
        // the flag is the mirrors' composite's too: with smoke behind the car and none ahead (the cockpit looking forward) the main view has
        // no puffs, and a 0 there left every mirror's smoke at nothing (CapFor)
        RenderingServer.GlobalShaderParameterSet(SmokeCapName, CapFor(_ready && total > 0, mirrorTotal > 0));
        _quad.Visible = _ready && total > 0;
        Composite(_mat!, _sootMat);
        MirrorViews();
        _sun ??= SceneSun.Of(this);
        var toSun = _sun is null ? new Vector3(0.3f, 0.8f, 0.5f) : _sun.GlobalTransform.Basis.Z;
        var cabHalf = World.CabClip.Half;
        var cabInv = new Projection(World.CabClip.Inv);
        GatherLights(cam);
        lock (Lock)
        {
            _toSun = new System.Numerics.Vector3(toSun.X, toSun.Y, toSun.Z);
            _cabHalfX = cabHalf.X; _cabHalfY = cabHalf.Y; _cabHalfZ = cabHalf.Z;
            Write(cabInv, CabInv);
        }
    }

    // ---- render thread ----

    private const string Vert = """
        #version 450
        layout(set = 0, binding = 0, std140) uniform U {
            mat4 view; mat4 proj; mat4 invproj; mat4 invview; mat4 cab_inv;
            vec4 cab_half; vec4 sun_light; vec4 screen;
            vec4 lcount; vec4 lights[48];
            vec4 smoke_sun; vec4 smoke_amb;
        } u;
        layout(set = 0, binding = 1, std430) readonly buffer P { vec4 d[]; } p;
        layout(location = 0) out vec2 v_uv;
        layout(location = 1) flat out vec4 v_c;
        layout(location = 2) flat out vec4 v_t;
        layout(location = 3) out vec3 v_vpos;
        layout(location = 4) out vec3 v_lit;
        // the lamps' light scattered by the smoke at this point: spots and points in the light buffer (nearest first),
        // a soft isotropic part and a forward lobe (Henyey-Greenstein, g 0.55) that is strongest looking toward the lamp
        vec3 scatter(vec3 w, vec3 cam) {
            vec3 sum = vec3(0.0);
            vec3 toc = normalize(cam - w);
            for (int i = 0; i < int(u.lcount.x); i++) {
                vec4 a = u.lights[i * 3], b = u.lights[i * 3 + 1], c = u.lights[i * 3 + 2];
                vec3 d = w - a.xyz;
                float dist = max(length(d), 0.3);
                if (dist >= a.w) continue;
                vec3 dir = d / dist;
                float att = pow(1.0 - dist / a.w, c.w) * (a.w > 0.0 ? 1.0 : 0.0);
                if (b.w > 0.0) {   // a spot: b.xyz its axis, b.w its angle
                    float ang = acos(clamp(dot(dir, b.xyz), -1.0, 1.0));
                    att *= pow(clamp(1.0 - ang / b.w, 0.0, 1.0), 0.7);
                }
                const float g = 0.55;
                float cs = dot(dir, toc);
                float f = (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * cs, 1.5) / ((1.0 - g * g) / pow(1.0 - g, 3.0));
                sum += vec3(c.xyz) * att * (0.12 + f);
            }
            return sum;
        }
        void main() {
            int i = gl_InstanceIndex;
            vec4 a = p.d[i * 3], c = p.d[i * 3 + 1], t = p.d[i * 3 + 2];
            vec2 k = vec2(float(gl_VertexIndex & 1), float(gl_VertexIndex >> 1)) - 0.5;
            vec4 vp = u.view * vec4(a.xyz, 1.0);
            vp.xy += k * a.w;
            v_uv = vec2(k.x + 0.5, 0.5 - k.y);   // the quad's UV: (0, 0) at its top left
            v_c = c; v_t = t; v_vpos = vp.xyz;
            v_lit = u.lcount.x > 0.0 ? scatter((u.invview * vec4(vp.xyz, 1.0)).xyz, u.invview[3].xyz) : vec3(0.0);
            gl_Position = u.proj * vp;
        }
        """;

    // damage_smoke_modern.gdshader, the same maths
    private const string Frag = """
        #version 450
        layout(set = 0, binding = 0, std140) uniform U {
            mat4 view; mat4 proj; mat4 invproj; mat4 invview; mat4 cab_inv;
            vec4 cab_half; vec4 sun_light; vec4 screen;
            vec4 lcount; vec4 lights[48];
            vec4 smoke_sun; vec4 smoke_amb;
        } u;
        layout(set = 0, binding = 2) uniform sampler2D noise_tex;
        #ifdef MSAA
        layout(set = 0, binding = 3) uniform sampler2DMS depth_tex;
        #else
        layout(set = 0, binding = 3) uniform sampler2D depth_tex;
        #endif
        // the scene's distance per layer pixel, as scene_dist() gives it, made once a frame by the depth pass (DepthFrag)
        layout(set = 0, binding = 4) uniform sampler2D dist_tex;
        layout(location = 0) in vec2 v_uv;
        layout(location = 1) flat in vec4 v_c;
        layout(location = 2) flat in vec4 v_t;
        layout(location = 3) in vec3 v_vpos;
        layout(location = 4) in vec3 v_lit;
        layout(location = 0) out vec4 o0;
        layout(location = 1) out vec4 o1;
        layout(location = 2) out vec4 o2;
        // a scene texel's depth; with MSAA the nearest of its samples, read from the multisampled depth itself (the engine's
        // resolved copy averages them, and at this point of the frame some GPUs had not yet written it: all of it on Apple's)
        float depth_at(ivec2 p) {
        #ifdef MSAA
            float d = texelFetch(depth_tex, p, 0).r;
            for (int s = 1; s < int(u.screen.z); s++) {
                float e = texelFetch(depth_tex, p, s).r;
                d = u.screen.w > 0.0 ? max(d, e) : min(d, e);
            }
            return d;
        #else
            return texelFetch(depth_tex, p, 0).r;
        #endif
        }
        // the distance to the scene's nearest surface over every scene texel this layer pixel covers (SmokeDepth.Footprint),
        // not the one under its centre: a layer pixel on a car's or a ridge's outline is hidden by the nearer of the two, so
        // the upscaled layer never lays smoke over the outline
        float scene_dist() {
        #ifdef MSAA
            ivec2 dsz = textureSize(depth_tex);
        #else
            ivec2 dsz = textureSize(depth_tex, 0);
        #endif
            vec2 k = u.screen.xy * vec2(dsz);
            ivec2 lo = clamp(ivec2(floor((gl_FragCoord.xy - 0.5) * k)), ivec2(0), dsz - 1);
            ivec2 hi = clamp(ivec2(ceil((gl_FragCoord.xy + 0.5) * k)) - 1, lo, dsz - 1);
            float depth = depth_at(lo);
            for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++) {
                    float d = depth_at(lo + ((hi - lo) * ivec2(i, j) + 1) / 2);
                    depth = u.screen.w > 0.0 ? max(depth, d) : min(depth, d);   // screen.w: a larger depth is nearer (reversed z)
                }
            vec2 suv = gl_FragCoord.xy * u.screen.xy;
            vec4 vp = u.invproj * vec4(suv * 2.0 - 1.0, depth, 1.0);
            return -vp.z / vp.w;
        }
        void main() {
            if (u.cab_half.w > 0.0) {   // I76_SMOKE_DEPTH_VIEW: each puff a square showing the scene's distance as the layer reads it, a cycle of hues for each doubling, red where the scene hides the puff
                float sd = scene_dist();
                vec3 band = 0.5 + 0.5 * cos(6.2832 * (fract(log2(max(sd, 0.01))) + vec3(0.0, 0.33, 0.67)));
                o0 = sd < -v_vpos.z ? vec4(1.0, 0.0, 0.0, 1.0) : vec4(band * 0.6, 1.0);
                o1 = vec4(0.0); o2 = vec4(0.0);
                return;
            }
            if (u.cab_half.x > 0.0) {
                vec3 world = (u.invview * vec4(v_vpos, 1.0)).xyz;
                vec3 q = abs((u.cab_inv * vec4(world, 1.0)).xyz) - u.cab_half.xyz;
                float cd = smoothstep(0.0, 0.3, -max(q.x, max(q.y, q.z)));
                if (cd > 0.0 && cd >= fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))))) discard;
            }
            float life = v_c.x, seed = v_c.w;
            vec2 d = v_uv * 2.0 - 1.0;
            float ang = seed * 6.2832 + life * 0.6;
            vec2 r = mat2(vec2(cos(ang), sin(ang)), vec2(-sin(ang), cos(ang))) * d;
            float rad = length(d);
            float n = texture(noise_tex, (r * 2.2 + seed * 17.0 + vec2(0.0, life * 0.8)) * 0.125).r;
            float n2b = texture(noise_tex, (r * 5.0 - seed * 9.0) * 0.125).g;
            float shape = 1.0 - rad - (n - 0.5) * 0.8 - (n2b - 0.5) * (0.5 + 0.6 * v_c.z);
            float erode = mix(0.0, 0.55, smoothstep(0.35, 1.0, life));
            float a = smoothstep(erode, erode + mix(0.7, 0.35, v_c.z), shape + 0.12);
            a *= smoothstep(0.0, 0.04, life);
            a *= 1.0 - smoothstep(0.7, 0.98, rad);
            a *= v_c.y * (1.0 - 0.35 * min(life, 1.0)) * (0.55 + 0.9 * n);
            if (a < 0.004) discard;
            vec3 nrm = normalize(vec3(d.x, d.y, sqrt(max(1.0 - rad * rad, 0.05))) + vec3((n - 0.5) * 0.5));
            float hl = dot(nrm, normalize(u.sun_light.xyz)) * 0.5 + 0.5;
            float lit = mix(0.25 + 1.0 * hl * hl, 0.04 + 2.6 * pow(hl, 3.0), v_c.z);
            vec3 base = mix(vec3(0.62, 0.64, 0.66), vec3(0.028, 0.028, 0.03), pow(v_c.z, 0.7));
            base = mix(base, base * vec3(1.35, 1.0, 0.75) + vec3(0.004, 0.002, 0.0), v_c.z * fract(seed * 7.13));
            base *= (0.8 + 0.4 * n) * v_t.rgb;
            // Smoke Lighting (SmokeLight): the sun's colour and the sky's in place of the one white level
            vec3 col = base * lit * u.sun_light.w;
            if (u.smoke_sun.w > 0.0) {
                // the sphere's normal with the quad's up as the view's up (v_uv's y runs down), so the side toward the sun is the lit one
                float hs = dot(normalize(vec3(d.x, -d.y, sqrt(max(1.0 - rad * rad, 0.05))) + vec3((n - 0.5) * 0.5)), normalize(u.sun_light.xyz)) * 0.5 + 0.5;
                col = base * (u.smoke_amb.rgb * mix(0.25, 0.04, v_c.z) + u.smoke_sun.rgb * mix(hs * hs, 2.6 * pow(hs, 3.0), v_c.z));
            }
            // lit by the lamps: soot scatters little, steam and ash more
            col += mix(vec3(0.7), vec3(0.14), pow(v_c.z, 0.7)) * v_t.rgb * v_lit * (0.8 + 0.4 * n);
            // fresh soot: a dark puff blacker at its birth, its own colour again by the end of its life
            col *= 1.0 - u.lcount.z * v_c.z * v_c.z * clamp(1.0 - life, 0.0, 1.0);
            float dist = -v_vpos.z;
            a *= clamp(((u.lcount.y > 0.0 ? texelFetch(dist_tex, ivec2(gl_FragCoord.xy), 0).r : scene_dist()) - dist) / v_t.w, 0.0, 1.0);   // lcount.y: the depth pass ran
            if (u.cab_half.x > 0.0) a *= smoothstep(1.5, 5.0, dist);   // as damage_smoke_modern: puffs by the cockpit camera thin out
            // its optical depth (SmokeSum.Tau): the layer adds the depths and the depth-weighted colours, and the share by the eye apart
            float tau = -log(1.0 - clamp(a, 0.0, 0.995));
            float near = 1.0 - smoothstep(3.0, 8.0, dist);
            o0 = vec4(col * tau, tau);
            o1 = vec4(dist * tau * 0.015625, tau * near, 0.0, tau);
            o2 = vec4(tau * (1.0 - smoothstep(0.6, 1.0, life)), 0.0, 0.0, 0.0);   // a puff within its life counts as tight young smoke (the composite's cap, under the rebuilt smoke)
        }
        """;

    // the depth pass: scene_dist() once a layer pixel into an R32F target, which every puff then reads once (a puff's fragment read
    // the scene's depth ten times over, eight samples each under MSAA 8x, and the overlapping puffs of a column or a haze each did it again)
    private const string DepthVert = """
        #version 450
        void main() {
            vec2 p = vec2(float((gl_VertexIndex << 1) & 2), float(gl_VertexIndex & 2));
            gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
        }
        """;

    private const string DepthFrag = """
        #version 450
        layout(set = 0, binding = 0, std140) uniform U {
            mat4 view; mat4 proj; mat4 invproj; mat4 invview; mat4 cab_inv;
            vec4 cab_half; vec4 sun_light; vec4 screen;
            vec4 lcount; vec4 lights[48];
            vec4 smoke_sun; vec4 smoke_amb;
        } u;
        #ifdef MSAA
        layout(set = 0, binding = 3) uniform sampler2DMS depth_tex;
        #else
        layout(set = 0, binding = 3) uniform sampler2D depth_tex;
        #endif
        layout(location = 0) out float o0;
        // a scene texel's depth; with MSAA the nearest of its samples, read from the multisampled depth itself (the engine's
        // resolved copy averages them, and at this point of the frame some GPUs had not yet written it: all of it on Apple's)
        float depth_at(ivec2 p) {
        #ifdef MSAA
            float d = texelFetch(depth_tex, p, 0).r;
            for (int s = 1; s < int(u.screen.z); s++) {
                float e = texelFetch(depth_tex, p, s).r;
                d = u.screen.w > 0.0 ? max(d, e) : min(d, e);
            }
            return d;
        #else
            return texelFetch(depth_tex, p, 0).r;
        #endif
        }
        // the distance to the scene's nearest surface over every scene texel this layer pixel covers (SmokeDepth.Footprint),
        // not the one under its centre: a layer pixel on a car's or a ridge's outline is hidden by the nearer of the two, so
        // the upscaled layer never lays smoke over the outline
        float scene_dist() {
        #ifdef MSAA
            ivec2 dsz = textureSize(depth_tex);
        #else
            ivec2 dsz = textureSize(depth_tex, 0);
        #endif
            vec2 k = u.screen.xy * vec2(dsz);
            ivec2 lo = clamp(ivec2(floor((gl_FragCoord.xy - 0.5) * k)), ivec2(0), dsz - 1);
            ivec2 hi = clamp(ivec2(ceil((gl_FragCoord.xy + 0.5) * k)) - 1, lo, dsz - 1);
            float depth = depth_at(lo);
            for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++) {
                    float d = depth_at(lo + ((hi - lo) * ivec2(i, j) + 1) / 2);
                    depth = u.screen.w > 0.0 ? max(depth, d) : min(depth, d);   // screen.w: a larger depth is nearer (reversed z)
                }
            vec2 suv = gl_FragCoord.xy * u.screen.xy;
            vec4 vp = u.invproj * vec4(suv * 2.0 - 1.0, depth, 1.0);
            return -vp.z / vp.w;
        }
        void main() { o0 = scene_dist(); }
        """;

    private static readonly Rid[] _shaders = new Rid[2], _pipelines = new Rid[2], _dShaders = new Rid[2], _dPipelines = new Rid[2];
    private static Rid _sampler, _noiseSampler;
    private static long _fbFormat = -1, _dFbFormat = -1;
    private static readonly float[] Ubo = new float[UboFloats];
    private static float[] _flat = new float[Capacity * Floats];

    /// <summary>
    /// One camera's layer: the main view's (0), the rear mirror's (1), the door mirrors' (2, 3). Its own targets, buffers and uniform sets on
    /// the render thread; its own compositor, composite quad and material on the main thread. The mirrors draw the same smoke as the main
    /// view, picked by distance from them (SubmitMirror), the same shaders, cap and lighting.
    /// </summary>
    private sealed class View
    {
        public int Index;
        public Rid T0, T1, T2, D, Fb, FbD, Ubo, Ssbo, Set, SetDepth, SetNoise, SetDist, DSet, DSetDepth, SamplesOf;
        public int SetVariant = -1, DSetVariant = -1, Made, Version;
        public Vector2I Size;
        public bool Cleared = true;
        /// <summary>The view's camera's far limit (set on the main thread): where its smoke ends (SmokeFar).</summary>
        public volatile float Far = I76.Formats.Imaging.DrawDistance.FarClip;
        public byte[] PuffBytes = [];
        public Godot.Collections.Array<RDUniform>? SetUniforms;
        // the rebuilt smoke's (SmokeLayerModel.cs): its parcels' buffer, its uniforms and set
        public Rid MSsbo, NUbo, MSet, MSetDist, MSetNoise;
        // main thread
        public CompositorEffect? Effect;
        public readonly CompositorShare.Slot Slot = new();
        public MeshInstance3D? Quad;
        public ShaderMaterial? Mat, SootMat;
        public readonly Texture2Drd Tex = new(), TexD = new(), TexY = new();
        public int Seen;
    }
    private static readonly View[] Views = [new() { Index = 0 }, new() { Index = 1 }, new() { Index = 2 }, new() { Index = 3 }];

    private sealed partial class SmokeEffect : CompositorEffect
    {
        private readonly View _v;
        public SmokeEffect(View v)
        {
            _v = v;
            EffectCallbackType = EffectCallbackTypeEnum.PostOpaque;
            Enabled = true;
        }

        public override void _RenderCallback(int effectCallbackType, RenderData renderData)
        {
            if (_failed) return;
            // the multisampled depth's build of the shader is not there (the backend refused it): the engine's resolved copy then
            AccessResolvedDepth = !_msaaOk;
            try { Render(renderData, _v); }
            catch (Exception e) { _failed = true; GD.PrintErr($"smoke layer: {e}"); }
        }
    }

    private static void Render(RenderData renderData, View v)
    {
        var rd = RenderingServer.GetRenderingDevice();
        if (rd is null) return;
        // the buffers' wrapper released here, on the render thread: left to the collector it kept a freed viewport's buffers (the
        // mirrors' at a mission's end) alive until the finalizer thread deleted them, freeing GPU resources off the render thread
        using var held = renderData.GetRenderSceneBuffers();
        if (held is not RenderSceneBuffersRD buffers || renderData.GetRenderSceneData() is not RenderSceneDataRD scene) return;
        int count = 0;
        lock (Lock)
        {
            foreach (var s in (v.Index == 0 ? Slots : MirrorSlots).Values)
            {
                int n = Math.Min(s.Count, Capacity - count);
                Array.Copy(s.Data, 0, _flat, count * Floats, n * Floats);
                count += n;
            }
        }
        if (v.Index > 0 && _mirrorAbOff) count = 0;
        int fieldCount = TakeField();   // the rebuilt smoke's parcels (SmokeModel), none under the legacy model
        if (count == 0 && fieldCount == 0 && v.Cleared) return;
        var full = buffers.GetInternalSize();
        if (full.X <= 0 || full.Y <= 0) return;
        float scale = v.Index == 0 ? Scale : MirrorScale;   // the mirrors' layers at half size: small pictures, and three of them
        var size = new Vector2I(Math.Max(1, (int)(full.X / scale)), Math.Max(1, (int)(full.Y / scale)));
        if (!_shaders[0].IsValid && !Setup(rd)) return;
        if (!v.Ubo.IsValid) { v.Ubo = rd.UniformBufferCreate(UboFloats * 4); v.Ssbo = rd.StorageBufferCreate((uint)(Capacity * Floats * 4)); }
        if (size != v.Size || !v.T0.IsValid) MakeTargets(rd, v, size);
        // with MSAA the layer reads the multisampled depth itself, the nearest of each texel's samples, not the engine's resolved
        // copy: read after the opaque pass that copy was empty on Apple GPUs (Metal and MoltenVK alike) and at times in patches elsewhere
        int samples = SmokeDepth.Samples(buffers.GetMsaa3D());
        // without the multisampled build (the backend refused it), the engine's resolved copy (the effect asks for it from then on)
        if (samples > 1 && !_msaaOk) samples = 1;
        int variant = samples > 1 ? 1 : 0;
        var depth = buffers.GetDepthLayer(0, samples > 1);
        // no depth to read (the engine's buffers being remade, or no resolved copy yet): no smoke this frame
        if (!depth.IsValid) return;
        // the samples the depth was made with: a backend gives fewer than asked where the GPU has no more for its format
        // (D3D12 and Vulkan alike take the most it has), and a read past them is undefined
        if (samples > 1)
        {
            if (depth != v.SamplesOf) { v.SamplesOf = depth; v.Made = (int)(rd.TextureGetFormat(depth)?.Samples ?? RenderingDevice.TextureSamples.Samples1); }
            samples = SmokeDepth.Samples(buffers.GetMsaa3D(), v.Made);
        }

        // the camera: view, projection (as the scene's own shaders see it: clip y down), their inverses, the cab box, the sun
        var camT = scene.GetCamTransform();
        var proj = scene.GetViewProjection(0);
        var view = new Projection(camT.AffineInverse());
        Write(view, Ubo.AsSpan(0, 16)); Write(proj, Ubo.AsSpan(16, 16)); Write(proj.Inverse(), Ubo.AsSpan(32, 16)); Write(new Projection(camT), Ubo.AsSpan(48, 16));
        lock (Lock)
        {
            Array.Copy(CabInv, 0, Ubo, 64, 16);
            Ubo[80] = _cabHalfX; Ubo[81] = _cabHalfY; Ubo[82] = _cabHalfZ;
            var sv = camT.Basis.Inverse() * new Vector3(_toSun.X, _toSun.Y, _toSun.Z);
            Ubo[84] = sv.X; Ubo[85] = sv.Y; Ubo[86] = sv.Z;
        }
        lock (Lock) { Ubo[92] = _lightCount; Array.Copy(_lights, 0, Ubo, 96, _lightCount * 12); }
        // (the smoke at the scene's real night level, SmokeLight.Scale)
        float nightScale = SmokeLight.Scale;
        Ubo[87] = SceneLight * nightScale;
        {
            var ss = SmokeLight.Sun; var sa = SmokeLight.Ambient;
            int o = 96 + MaxLights * 12;
            Ubo[o] = ss.X * nightScale; Ubo[o + 1] = ss.Y * nightScale; Ubo[o + 2] = ss.Z * nightScale; Ubo[o + 3] = SmokeLight.On ? 1f : 0f;
            Ubo[o + 4] = sa.X * nightScale; Ubo[o + 5] = sa.Y * nightScale; Ubo[o + 6] = sa.Z * nightScale;
        }
        Ubo[83] = DepthView ? 1f : 0f;
        Ubo[93] = DepthPass ? 1f : 0f;
        Ubo[94] = 0.85f;   // lcount.z: a fresh dark puff's extra blackness (the value dialled in play)
        bool reversed = SmokeDepth.NearerIsLarger(proj);
        if (v.Index == 0 && reversed != _reversed) { _reversed = reversed; GD.Print($"smoke layer: scene depth {(reversed ? "reversed" : "forward")}, {buffers.GetMsaa3D()}, {full.X}x{full.Y}"); }
        Ubo[88] = 1f / size.X; Ubo[89] = 1f / size.Y; Ubo[90] = samples; Ubo[91] = reversed ? 1f : -1f;
        if (Stats && v.Index == 0) Measure(count, camT, proj, full);
        System.Buffer.BlockCopy(Ubo, 0, _uboBytes, 0, UboFloats * 4);
        rd.BufferUpdate(v.Ubo, 0, UboFloats * 4, _uboBytes);
        if (count > 0)
        {
            // grown, never remade to the exact size: a fight's count changes every frame, and a new array each time was most of the frame's garbage
            if (v.PuffBytes.Length < count * Floats * 4) v.PuffBytes = new byte[count * Floats * 4];
            System.Buffer.BlockCopy(_flat, 0, v.PuffBytes, 0, count * Floats * 4);
            rd.BufferUpdate(v.Ssbo, 0, (uint)(count * Floats * 4), v.PuffBytes);
        }

        // the uniform set is kept from frame to frame (it was made and freed every frame, four engine objects with
        // it) until the scene's depth texture or the noise is another, or the engine has dropped it with a texture it read
        var noise = RenderingServer.TextureGetRdTexture(DamageSmoke.Noise.GetRid());
        if (!v.Set.IsValid || depth != v.SetDepth || noise != v.SetNoise || variant != v.SetVariant || v.D != v.SetDist || !rd.UniformSetIsValid(v.Set))
        {
            if (v.Set.IsValid && rd.UniformSetIsValid(v.Set)) rd.FreeRid(v.Set);
            v.SetDepth = depth; v.SetNoise = noise; v.SetVariant = variant; v.SetDist = v.D;
            v.SetUniforms ??= [Buf(0, RenderingDevice.UniformType.UniformBuffer, v.Ubo), Buf(1, RenderingDevice.UniformType.StorageBuffer, v.Ssbo), Tex(2, _noiseSampler, noise), Tex(3, _sampler, depth), Tex(4, _sampler, v.D)];
            v.SetUniforms[4].ClearIds(); v.SetUniforms[4].AddId(_sampler); v.SetUniforms[4].AddId(v.D);
            v.SetUniforms[2].ClearIds(); v.SetUniforms[2].AddId(_noiseSampler); v.SetUniforms[2].AddId(noise);
            v.SetUniforms[3].ClearIds(); v.SetUniforms[3].AddId(_sampler); v.SetUniforms[3].AddId(depth);
            v.Set = rd.UniformSetCreate(v.SetUniforms, _shaders[variant], 0);
        }
        // a release build of the engine draws without checking the pipeline and the uniforms are there (a debug build refuses
        // the draw): a draw without either is the GPU's to fault on, so none then, and the layer stays clear
        // the depth pass's own set (the uniforms and the scene's depth)
        if (!v.DSet.IsValid || depth != v.DSetDepth || variant != v.DSetVariant || !rd.UniformSetIsValid(v.DSet))
        {
            if (v.DSet.IsValid && rd.UniformSetIsValid(v.DSet)) rd.FreeRid(v.DSet);
            v.DSetDepth = depth; v.DSetVariant = variant;
            v.DSet = _dShaders[variant].IsValid ? rd.UniformSetCreate([Buf(0, RenderingDevice.UniformType.UniformBuffer, v.Ubo), Tex(3, _sampler, depth)], _dShaders[variant], 0) : default;
        }
        bool drawable = _pipelines[variant].IsValid && v.Set.IsValid && rd.UniformSetIsValid(v.Set) && _dPipelines[variant].IsValid && v.DSet.IsValid && rd.UniformSetIsValid(v.DSet);
        if (!drawable && !_toldUndrawable) { _toldUndrawable = true; GD.PrintErr($"smoke layer: no {(variant == 1 ? "multisampled " : "")}pipeline or uniform set; no smoke drawn"); }
        if (Timed) rd.CaptureTimestamp(v.Index == 0 ? "Smoke Layer" : "Smoke Layer Mirror");
        bool field = fieldCount > 0 && drawable && FieldReady(rd, v, size, v.Far, fieldCount);
        if ((count > 0 && DepthPass || field) && drawable)
        {
            var dd = rd.DrawListBegin(v.FbD, RenderingDevice.DrawFlags.ClearColorAll, DistClear);
            rd.DrawListBindRenderPipeline(dd, _dPipelines[variant]);
            rd.DrawListBindUniformSet(dd, v.DSet, 0);
            rd.DrawListDraw(dd, false, 1, 3);
            rd.DrawListEnd();
        }
        var dl = rd.DrawListBegin(v.Fb, RenderingDevice.DrawFlags.ClearColorAll, ClearColors);
        if (count > 0 && drawable)
        {
            rd.DrawListBindRenderPipeline(dl, _pipelines[variant]);
            rd.DrawListBindUniformSet(dl, v.Set, 0);
            rd.DrawListDraw(dl, false, (uint)count, 4);
        }
        if (field) FieldDraw(rd, dl, v, fieldCount);
        if (Stats && v.Index == 0 && fieldCount > 0 && ++_statDraws % 120 == 60)
        {
            // I76_SMOKE_STATS: what the model's draw was given: the parcels drawn over the whole screen (the eye in or by them), the
            // screens the others' quads cover (the shader's own sizes, clipped to the screen), the widest parcel
            var inv = camT.AffineInverse();
            float ty = 1f / MathF.Abs(proj.Y.Y), tx = 1f / MathF.Abs(proj.X.X), screens = 0f, widest = 0f, widestAt = 0f;
            int whole = 0, old = 0;
            for (int k = 0; k < fieldCount; k++)
            {
                int o = k * SmokeField.Floats;
                var cv = inv * new Vector3(_fieldFlat[o], _fieldFlat[o + 1], _fieldFlat[o + 2]);
                float dist = cv.Length(), sh = _fieldFlat[o + 3], sv = _fieldFlat[o + 4], reach = SmokeField.Reach * MathF.Max(sh, sv);
                bool blob = _fieldFlat[o + 9] > 0f;
                if (blob) old++;
                if (sh > widest) { widest = sh; widestAt = dist; }
                if (blob && dist < 1.2f * reach) { whole++; continue; }
                if (-cv.Z < 0.2f) continue;
                if (blob && -cv.Z <= 1.05f * reach) { whole++; continue; }
                float hx = SmokeField.Reach * sh, hy = SmokeField.Reach * sv;
                // the quad's share of the screen, clipped to it
                float x0 = Math.Clamp((cv.X - hx) / (-cv.Z * tx), -1f, 1f), x1 = Math.Clamp((cv.X + hx) / (-cv.Z * tx), -1f, 1f);
                float y0 = Math.Clamp((cv.Y - hy) / (-cv.Z * ty), -1f, 1f), y1 = Math.Clamp((cv.Y + hy) / (-cv.Z * ty), -1f, 1f);
                screens += (x1 - x0) * (y1 - y0) * 0.25f;
            }
            GD.Print(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"smoke field draw: {fieldCount} parcels ({old} blobs), {whole} over the whole screen, the rest {screens:0.0} screens, widest {widest:0.0} m at {widestAt:0} m, far {v.Far:0}"));
        }
        rd.DrawListEnd();
        v.Cleared = count == 0 && fieldCount == 0;
        if (Timed) rd.CaptureTimestamp(v.Index == 0 ? "< Smoke Layer" : "< Smoke Layer Mirror");
    }

    /// <summary>
    /// I76_SMOKE_STATS=1: every 2 s the log's "smoke stats" line, the puffs the layer drew a frame (mean, most) and their overdraw (each
    /// puff's quad on the screen, unclipped and before the depth test, summed over the screen's area), for the cost of [port] smoke_linger.
    /// </summary>
    private static readonly bool Stats = System.Environment.GetEnvironmentVariable("I76_SMOKE_STATS") == "1";
    /// <summary>I76_SMOKE_DEPTH_PASS=0: each puff's fragment reads the scene's depth itself (ten texels, every MSAA sample), as before the depth pass, for a before | after.</summary>
    private static readonly bool DepthPass = System.Environment.GetEnvironmentVariable("I76_SMOKE_DEPTH_PASS") != "0";
    /// <summary>With I76_FRAME_PROFILE=1 (and --gpu-profile), the layer's passes are timed on their own (FrameProfiler's gpu.smoke).</summary>
    private static readonly bool Timed = System.Environment.GetEnvironmentVariable("I76_FRAME_PROFILE") == "1";

    private static int _statDraws;
    private static long _statFrames, _statPuffs;
    private static int _statMost;
    private static double _statCover;
    private static ulong _statFrom;

    private static void Measure(int count, Transform3D camT, Projection proj, Vector2I full)
    {
        var fwd = -camT.Basis.Z;
        float k = MathF.Abs(proj.Y.Y) * 0.5f * full.Y, screen = (float)full.X * full.Y;
        double cover = 0;
        for (int j = 0; j < count; j++)
        {
            int q = j * Floats;
            float d = fwd.Dot(new Vector3(_flat[q], _flat[q + 1], _flat[q + 2]) - camT.Origin);
            if (d < 0.05f) continue;
            float side = _flat[q + 3] * k / d;
            cover += Math.Min(side * side, screen);
        }
        _statFrames++; _statPuffs += count; _statMost = Math.Max(_statMost, count); _statCover += cover / screen;
        ulong now = Time.GetTicksMsec();
        if (_statFrom == 0) _statFrom = now;
        if (now - _statFrom < 2000) return;
        GD.Print($"smoke stats: {_statFrames} frames, puffs mean {_statPuffs / (double)_statFrames:0} most {_statMost}, overdraw mean {_statCover / _statFrames:0.00}");
        (_statFrames, _statPuffs, _statMost, _statCover, _statFrom) = (0, 0, 0, 0, now);
    }

    private static readonly byte[] _uboBytes = new byte[UboFloats * 4];
    private static readonly Color[] ClearColors = [new Color(0, 0, 0, 0), new Color(0, 0, 0, 0), new Color(0, 0, 0, 0)], DistClear = [new Color(0, 0, 0, 0)];
    private static bool? _reversed;
    private static bool _toldUndrawable;
    /// <summary>The multisampled depth texture last asked, and the samples it was made with (RenderingDevice.TextureSamples).</summary>
    /// <summary>The multisampled depth's build of the shader and its pipeline were made: with MSAA the layer reads the multisampled depth.</summary>
    private static volatile bool _msaaOk = true;

    private static RDUniform Buf(int binding, RenderingDevice.UniformType type, Rid id)
    {
        var u = new RDUniform { UniformType = type, Binding = binding };
        u.AddId(id);
        return u;
    }

    private static RDUniform Tex(int binding, Rid sampler, Rid tex)
    {
        var u = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = binding };
        u.AddId(sampler); u.AddId(tex);
        return u;
    }

    /// <summary>
    /// The scene's own lights that matter to smoke at night, as the renderer has them: every lit spot and point light
    /// (the cars' headlamps and brake lights, the sirens, the fire of a wreck, the flashes of a blast) within reach of the
    /// camera, the nearest MaxLights of them. The tree is searched every few frames, not every one.
    /// </summary>
    private void GatherLights(Camera3D? cam)
    {
        if (cam is null) { lock (Lock) _lightCount = 0; return; }
        if (!_lampsFound)
        {
            _lampsFound = true;
            _lamps.Clear();
            foreach (var n in GetTree().Root.FindChildren("*", "Light3D", true, false))
                if (n is SpotLight3D or OmniLight3D) _lamps.Add((Light3D)n);
        }
        var cp = cam.GlobalPosition;
        var near = new List<(float D2, Light3D L)>();
        foreach (var l in _lamps)
        {
            if (!IsInstanceValid(l) || !l.IsVisibleInTree() || l.LightEnergy < 0.05f) continue;
            float range = l is SpotLight3D sp ? sp.SpotRange : ((OmniLight3D)l).OmniRange;
            float d2 = l.GlobalPosition.DistanceSquaredTo(cp);
            if (d2 > (range + 40f) * (range + 40f)) continue;
            near.Add((d2, l));
        }
        near.Sort((a, b) => a.D2.CompareTo(b.D2));
        lock (Lock)
        {
            int n = Math.Min(near.Count, MaxLights);
            for (int i = 0; i < n; i++)
            {
                var l = near[i].L;
                int o = i * 12;
                var gp = l.GlobalPosition;
                var e = new Vector3(l.LightColor.R, l.LightColor.G, l.LightColor.B) * l.LightEnergy * LightGain;
                if (l is SpotLight3D s)
                {
                    var dir = -l.GlobalTransform.Basis.Z.Normalized();
                    _lights[o] = gp.X; _lights[o + 1] = gp.Y; _lights[o + 2] = gp.Z; _lights[o + 3] = s.SpotRange;
                    _lights[o + 4] = dir.X; _lights[o + 5] = dir.Y; _lights[o + 6] = dir.Z; _lights[o + 7] = Mathf.DegToRad(s.SpotAngle);
                    _lights[o + 11] = s.SpotAttenuation;
                }
                else
                {
                    var om = (OmniLight3D)l;
                    _lights[o] = gp.X; _lights[o + 1] = gp.Y; _lights[o + 2] = gp.Z; _lights[o + 3] = om.OmniRange;
                    _lights[o + 4] = 0; _lights[o + 5] = 0; _lights[o + 6] = 0; _lights[o + 7] = 0;
                    _lights[o + 11] = om.OmniAttenuation;
                }
                _lights[o + 8] = e.X; _lights[o + 9] = e.Y; _lights[o + 10] = e.Z;
            }
            _lightCount = n;
            for (int i = 0; i < MaxLights * 3; i++) LightVec[i] = i < n * 3 ? new Vector4(_lights[i * 4], _lights[i * 4 + 1], _lights[i * 4 + 2], _lights[i * 4 + 3]) : default;
        }
    }

    /// <summary>Hands the nearest lamps to a smoke material (damage_smoke_modern.gdshader) for it to light its own puffs.</summary>
    public static void Lights(ShaderMaterial m)
    {
        lock (Lock) { m.SetShaderParameter(LightsName, LightVec); m.SetShaderParameter(LightCountName, _lightCount); }
    }
    private static readonly StringName LightsName = "lights", LightCountName = "light_count", SmokeCapName = "i76_smoke_cap";

    /// <summary>
    /// Without the layer's cap, the opacity of overlapping puffs is guessed instead: the puffs (far to near, in the buffer
    /// layout, 16 floats each) are counted in a coarse grid of the camera's screen, and each puff's density is divided down
    /// where many lie on one spot, so a column seen end-on thins toward the cap instead of going solid.
    /// </summary>
    public static void Thin(float[] buf, int count, Camera3D? cam, float budget = ThinBudget)
    {
        if (cam is null || count == 0) return;
        const int W = 24, H = 14;
        Span<float> cell = stackalloc float[W * H];
        var ct = cam.GlobalTransform.AffineInverse();
        var vp = cam.GetViewport().GetVisibleRect().Size;
        float tan = MathF.Tan(Mathf.DegToRad(cam.Fov) * 0.5f), aspect = vp.X / Math.Max(vp.Y, 1f);
        Span<int> at = count <= 4096 ? stackalloc int[count] : new int[count];
        for (int j = 0; j < count; j++)
        {
            var v = ct * new Vector3(buf[j * 16 + 3], buf[j * 16 + 7], buf[j * 16 + 11]);
            at[j] = -1;
            if (v.Z > -0.1f) continue;
            float x = v.X / (-v.Z * tan * aspect) * 0.5f + 0.5f, y = 0.5f - v.Y / (-v.Z * tan) * 0.5f;
            if (x < 0 || y < 0 || x >= 1 || y >= 1) continue;
            at[j] = (int)(y * H) * W + (int)(x * W);
            cell[at[j]] += buf[j * 16 + 13] * ThinAlpha(buf[j * 16]) ;
        }
        for (int j = 0; j < count; j++)
            if (at[j] >= 0) buf[j * 16 + 13] *= Math.Min(1f, budget / Math.Max(cell[at[j]], 1e-3f));
    }

    private const float ThinBudget = 0.4f;
    private static float ThinAlpha(float size) => Math.Clamp(size * 0.5f, 0.3f, 3f);   // a bigger puff covers more of its cell

    /// <summary>How strongly the lamps' light shows in smoke (I76_SMOKE_LIGHT); a headlamp's energy is 14 for the road.</summary>
    private static readonly float LightGain = float.TryParse(System.Environment.GetEnvironmentVariable("I76_SMOKE_LIGHT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float lg) ? lg : 0.2f;

    private static void Write(Projection p, Span<float> to)
    {
        to[0] = p.X.X; to[1] = p.X.Y; to[2] = p.X.Z; to[3] = p.X.W;
        to[4] = p.Y.X; to[5] = p.Y.Y; to[6] = p.Y.Z; to[7] = p.Y.W;
        to[8] = p.Z.X; to[9] = p.Z.Y; to[10] = p.Z.Z; to[11] = p.Z.W;
        to[12] = p.W.X; to[13] = p.W.Y; to[14] = p.W.Z; to[15] = p.W.W;
    }

    private static bool Setup(RenderingDevice rd)
    {
        // two builds of the fragment shader: the scene's depth single-sampled, and multisampled (MSAA). A backend may refuse one
        // (its shader made from the SPIR-V is no shader): without the single-sampled one there is no layer, without the
        // multisampled one the layer reads the engine's resolved depth under MSAA, as it did before
        for (int v = 0; v < 2; v++)
        {
            var src = new RDShaderSource { Language = RenderingDevice.ShaderLanguage.Glsl, SourceVertex = Vert, SourceFragment = v == 0 ? Frag : Frag.Replace("#version 450", "#version 450\n#define MSAA") };
            var spirv = rd.ShaderCompileSpirVFromSource(src);
            string error = $"{spirv.CompileErrorVertex} {spirv.CompileErrorFragment}".Trim();
            if (error.Length == 0) _shaders[v] = rd.ShaderCreateFromSpirV(spirv);
            if (_shaders[v].IsValid) continue;
            GD.PrintErr($"smoke layer: the {(v == 1 ? "multisampled" : "single-sampled")} depth's shader was not made: {(error.Length > 0 ? error : "the backend refused it")}");
            if (v == 1) { _msaaOk = false; continue; }
            _failed = true;
            return false;
        }
        for (int v = 0; v < 2; v++)
        {
            if (v == 1 && !_msaaOk) continue;
            var src = new RDShaderSource { Language = RenderingDevice.ShaderLanguage.Glsl, SourceVertex = DepthVert, SourceFragment = v == 0 ? DepthFrag : DepthFrag.Replace("#version 450", "#version 450\n#define MSAA") };
            var spirv = rd.ShaderCompileSpirVFromSource(src);
            string error = $"{spirv.CompileErrorVertex} {spirv.CompileErrorFragment}".Trim();
            if (error.Length == 0) _dShaders[v] = rd.ShaderCreateFromSpirV(spirv);
            if (_dShaders[v].IsValid) continue;
            GD.PrintErr($"smoke layer: the {(v == 1 ? "multisampled" : "single-sampled")} depth pass was not made: {(error.Length > 0 ? error : "the backend refused it")}");
            if (v == 1) { _msaaOk = false; continue; }
            _failed = true;
            return false;
        }
        _sampler = rd.SamplerCreate(new RDSamplerState { MinFilter = RenderingDevice.SamplerFilter.Nearest, MagFilter = RenderingDevice.SamplerFilter.Nearest, RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge, RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge });
        _noiseSampler = rd.SamplerCreate(new RDSamplerState { MinFilter = RenderingDevice.SamplerFilter.Linear, MagFilter = RenderingDevice.SamplerFilter.Linear, RepeatU = RenderingDevice.SamplerRepeatMode.Repeat, RepeatV = RenderingDevice.SamplerRepeatMode.Repeat });
        return true;
    }

    private static void MakeTargets(RenderingDevice rd, View v, Vector2I size)
    {
        if (v.Fb.IsValid) rd.FreeRid(v.Fb);
        if (v.FbD.IsValid) rd.FreeRid(v.FbD);
        if (v.D.IsValid) rd.FreeRid(v.D);
        if (v.T0.IsValid) rd.FreeRid(v.T0);
        if (v.T1.IsValid) rd.FreeRid(v.T1);
        if (v.T2.IsValid) rd.FreeRid(v.T2);
        var fmt = new RDTextureFormat
        {
            Width = (uint)size.X, Height = (uint)size.Y, Format = RenderingDevice.DataFormat.R16G16B16A16Sfloat,
            UsageBits = RenderingDevice.TextureUsageBits.ColorAttachmentBit | RenderingDevice.TextureUsageBits.SamplingBit | (Stats ? RenderingDevice.TextureUsageBits.CanCopyFromBit : 0),
        };
        v.T0 = rd.TextureCreate(fmt, new RDTextureView());
        v.T1 = rd.TextureCreate(fmt, new RDTextureView());
        v.T2 = rd.TextureCreate(fmt, new RDTextureView());   // r: the tight young smoke's depth (the composite's cap)
        v.Fb = rd.FramebufferCreate([v.T0, v.T1, v.T2]);
        v.D = rd.TextureCreate(new RDTextureFormat
        {
            Width = (uint)size.X, Height = (uint)size.Y, Format = RenderingDevice.DataFormat.R32Sfloat,
            UsageBits = RenderingDevice.TextureUsageBits.ColorAttachmentBit | RenderingDevice.TextureUsageBits.SamplingBit,
        }, new RDTextureView());
        v.FbD = rd.FramebufferCreate([v.D]);
        var dFormat = rd.FramebufferGetFormat(v.FbD);
        if (dFormat != _dFbFormat || !_dPipelines[0].IsValid)
        {
            var plain = new RDPipelineColorBlendState();
            plain.Attachments.Add(new RDPipelineColorBlendStateAttachment());
            for (int k = 0; k < 2; k++)
            {
                if (_dPipelines[k].IsValid) rd.FreeRid(_dPipelines[k]);
                _dPipelines[k] = _dShaders[k].IsValid ? rd.RenderPipelineCreate(_dShaders[k], dFormat, -1, RenderingDevice.RenderPrimitive.Triangles, new RDPipelineRasterizationState(), new RDPipelineMultisampleState(), new RDPipelineDepthStencilState(), plain) : default;
            }
            _dFbFormat = dFormat;
        }
        var fbFormat = rd.FramebufferGetFormat(v.Fb);
        if (fbFormat != _fbFormat || !_pipelines[0].IsValid)
        {
            var blend = new RDPipelineColorBlendState();
            for (int i = 0; i < 3; i++)
                blend.Attachments.Add(new RDPipelineColorBlendStateAttachment
                {
                    EnableBlend = true,
                    // the depths and the depth-weighted colours add (SmokeSum): no order, no cap
                    SrcColorBlendFactor = RenderingDevice.BlendFactor.One, DstColorBlendFactor = RenderingDevice.BlendFactor.One, ColorBlendOp = RenderingDevice.BlendOperation.Add,
                    SrcAlphaBlendFactor = RenderingDevice.BlendFactor.One, DstAlphaBlendFactor = RenderingDevice.BlendFactor.One, AlphaBlendOp = RenderingDevice.BlendOperation.Add,
                });
            for (int k = 0; k < 2; k++)
            {
                if (_pipelines[k].IsValid) rd.FreeRid(_pipelines[k]);
                _pipelines[k] = _shaders[k].IsValid ? rd.RenderPipelineCreate(_shaders[k], fbFormat, -1, RenderingDevice.RenderPrimitive.TriangleStrips, new RDPipelineRasterizationState(), new RDPipelineMultisampleState(), new RDPipelineDepthStencilState(), blend) : default;
            }
            if (!_pipelines[1].IsValid && _msaaOk) { _msaaOk = false; GD.PrintErr("smoke layer: no pipeline for the multisampled depth's shader; the engine's resolved depth then"); }
            _fbFormat = fbFormat;
        }
        v.Size = size;
        v.Cleared = false;
        v.Version++;
    }
}

/// <summary>
/// How the smoke layer reads the scene's depth: each of its pixels (1/Scale of the scene's size each way, rounded down) takes
/// the nearest surface over the scene texels it covers, so the layer's pixels between them leave out no scene texel at the
/// right or bottom edge whatever the size, and the projection says which way the depth runs.
/// </summary>
public static class SmokeDepth
{
    /// <summary>The scene texels (first, last) along one axis that layer pixel <paramref name="px"/> covers, as the layer's shader takes them.</summary>
    public static (int Lo, int Hi) Footprint(int px, int layer, int scene)
    {
        double k = (double)scene / layer;
        int lo = Math.Clamp((int)Math.Floor(px * k), 0, scene - 1);
        int hi = Math.Clamp((int)Math.Ceiling((px + 1) * k) - 1, lo, scene - 1);
        return (lo, hi);
    }

    /// <summary>The scene texels the shader reads in a footprint along one axis (three, spread from first to last).</summary>
    public static int[] Taps(int lo, int hi) => [lo + ((hi - lo) * 0 + 1) / 2, lo + ((hi - lo) * 1 + 1) / 2, lo + ((hi - lo) * 2 + 1) / 2];

    /// <summary>The samples a scene texel has under the viewport's MSAA, which the layer reads for the nearest (1: the depth is single-sampled).</summary>
    public static int Samples(RenderingServer.ViewportMsaa msaa) => msaa switch
    {
        RenderingServer.ViewportMsaa.Msaa2X => 2,
        RenderingServer.ViewportMsaa.Msaa4X => 4,
        RenderingServer.ViewportMsaa.Msaa8X => 8,
        _ => 1,
    };

    /// <summary>
    /// The samples to read: the viewport's MSAA's, but no more than the depth texture was made with (<paramref name="made"/>, the
    /// texture's <see cref="RenderingDevice.TextureSamples"/>): the backends make fewer than asked where the GPU has no more for the
    /// format, and a sample past them is undefined.
    /// </summary>
    public static int Samples(RenderingServer.ViewportMsaa msaa, int made) => Math.Min(Samples(msaa), 1 << Math.Clamp(made, 0, 6));

    /// <summary>Whether a larger depth is nearer the eye under <paramref name="proj"/> (the reversed z of Godot's Forward+ projection).</summary>
    public static bool NearerIsLarger(Projection proj)
    {
        var a = proj * new Vector4(0, 0, -1, 1);
        var b = proj * new Vector4(0, 0, -2, 1);
        return a.Z / a.W > b.Z / b.W;
    }
}

/// <summary>
/// One smoke's puffs for the rear-view mirror: the mirror has a camera of its own, which the smoke layer's compositor does
/// not run on, so while the layer draws the smoke for the main view each smoke also draws itself plainly, on a layer only the
/// mirror's camera shows (SmokeLayer.MirrorLayer), with the lamps' light and the overlap thinned (SmokeLayer.Thin).
/// </summary>
public sealed class MirrorDraw
{
    private readonly MultiMesh _mm;
    private readonly ShaderMaterial _mat;
    private readonly float[] _buf;
    private readonly Node3D _node;

    private float[] _key = [];
    private int[] _idx = [];
    private static readonly StringName SceneLightName = "scene_light", SunViewName = "sun_view", ACapName = "a_cap";

    public MirrorDraw(Node parent, int capacity, System.Numerics.Vector3 tint)
    {
        _buf = new float[capacity * 16];
        _mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/damage_smoke_modern.gdshader") };
        _mat.SetShaderParameter("noise_tex", DamageSmoke.Noise);
        _mat.SetShaderParameter("tint", new Vector3(tint.X, tint.Y, tint.Z));
        _mat.SetShaderParameter("a_cap", 0.35f);
        _mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true,
            Mesh = new QuadMesh { Size = Vector2.One, Material = _mat }, InstanceCount = capacity, VisibleInstanceCount = 0,
        };
        _node = new MultiMeshInstance3D { Multimesh = _mm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 1000, Name = "MirrorBillows", Layers = SmokeLayer.MirrorLayer };
        parent.AddChild(_node);
    }

    /// <summary>Its node gone (the owner makes another when it wants one).</summary>
    public void Free() => _node.QueueFree();

    /// <summary>The puffs this frame (the MultiMesh buffer layout, far to near), as the mirror's camera sees them.</summary>
    public void Update(float[] src, int count, float sceneLight)
    {
        // any mirror camera (the rear's, or a door's with the rear mirror off); kept between the mirrors' updates (Mirror Rate draws a mirror
        // every few frames: emptied on the frames it was not drawn, it came out empty whenever this ran before the cockpit asked for a draw)
        if (SmokeLayer.MirrorEye() is not { } eye || count == 0)
        {
            _mm.VisibleInstanceCount = 0;
            return;
        }
        var cam = eye.Cam;
        count = Math.Min(count, _buf.Length / 16);
        // the mirror looks backward: its far-to-near order is the reverse of the main camera's more often than not, so sort by its own depth
        var ct = cam.GlobalTransform;
        if (_key.Length < count) (_key, _idx) = (new float[count], new int[count]);   // kept: they were two new arrays a frame
        var key = _key; var idx = _idx;
        for (int j = 0; j < count; j++)
        {
            key[j] = ct.Basis.Z.Dot(new Vector3(src[j * 16 + 3], src[j * 16 + 7], src[j * 16 + 11]) - ct.Origin);   // -depth along the view
            idx[j] = j;
        }
        Array.Sort(key, idx, 0, count);
        for (int j = 0; j < count; j++) Array.Copy(src, idx[j] * 16, _buf, j * 16, 16);
        // thinned where puffs pile up to the main layer's cap, each puff capped at it too: as dense as the main view draws the same smoke
        float cap = SmokeLayer.CapNow;
        SmokeLayer.Thin(_buf, count, cam, cap);
        _mat.SetShaderParameter(ACapName, cap);
        _mat.SetShaderParameter(SceneLightName, sceneLight);
        _sun ??= SceneSun.Of(_node);
        var toSun = _sun is null ? new Vector3(0.3f, 0.8f, 0.5f) : _sun.GlobalTransform.Basis.Z;
        _mat.SetShaderParameter(SunViewName, ct.Basis.Inverse() * toSun);
        SmokeLayer.Lights(_mat);
        _mm.Buffer = _buf;
        _mm.VisibleInstanceCount = count;
    }

    private DirectionalLight3D? _sun;
}

/// <summary>The smoke layer's size against the picture ([port] smoke_layer_res): half each way (as it was), two thirds (the default), or the whole.</summary>
public static class LayerRes
{
    /// <summary>Two thirds: the cockpit view inside a battle's smoke measured 0.69 ms a frame at 1920x1080 on a GTX 1080 Ti (half 0.47, full 1.48).</summary>
    public const int Default = 1;
    public static readonly string[] Words = ["half", "two-thirds", "full"];
    /// <summary>The picture's size over the layer's, each way.</summary>
    public static float Divisor(int choice) => choice switch { 1 => 1.5f, 2 => 1f, _ => 2f };
}
