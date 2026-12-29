using Godot;

namespace I76.Game.Ui;

/// <summary>
/// The modern look's drawn gunsight ring in the light where it stands (docs/deviations.md "Gunsight ring in the light"): the original
/// draws the ring as the cockpit's art, unlit, so it shone as painted in a bridge's shadow and at night; here it takes the light that falls
/// on the car at the ring, as the hood under it does. The light is measured by the scene itself, not modelled again: a probe (<see cref="Probe"/>),
/// a scrap of white lying level on the car at the ring's centre seen by its own 2x2 view, lit by the sun through the shadow map (a cliff's,
/// a bridge's, the car's own roof) and the cloud overhead (cloud_shadow.gdshaderinc), whose two numbers the ring's material
/// (reticle_lit.gdshader) reads straight off the GPU, with no read back. <see cref="Level"/> is the rule the shader follows.
/// The 1997 look keeps the ring unlit, as the original's; so does the 2D dash's ring (Hud: drawn on the screen's art, which is not lit either).
/// </summary>
public static class RingLight
{
    /// <summary>
    /// The least of the ring's light, as a share of its painted colour (linear): what it keeps by night and in the deepest shade, so it can still
    /// be aimed with (about a grey of 66 for the day palette's 137, before the display curve).
    /// </summary>
    public const float Floor = 0.2f;

    /// <summary>The probe's values are written divided by this (ring_light_probe.gdshader), so a bright sun stays in range.</summary>
    public const float ProbeScale = 8f;

    /// <summary>I76_RING_LIGHT=0: the modern look's ring unlit, as before (a before | after); anything else lit.</summary>
    public static readonly bool On = System.Environment.GetEnvironmentVariable("I76_RING_LIGHT") != "0";

    /// <summary>I76_RING_LIGHT_LOG=1: the probe read back about twice a second and its numbers and the level logged ("ring-light:").</summary>
    public static readonly bool Log = System.Environment.GetEnvironmentVariable("I76_RING_LIGHT_LOG") == "1";

    /// <summary>
    /// The ring's level, a share of its painted colour in linear light, <see cref="Floor"/> to 1. By day the light at the ring (the sun there,
    /// <paramref name="sunHere"/>, through shadow and cloud, plus the sky's fill <paramref name="sky"/>) as a share of the light in the open
    /// (<paramref name="sunOpen"/> plus the sky): 1 in the sun, so the ring shows its palette's colours there as before, down to the sky's share
    /// in a full shadow (about a quarter under a high sun). By night the floor: the moon is a fiftieth of the sun and the night's sky light no
    /// measure of it (the cloud shadow's fill is set for the shade's depth), so the ring keeps only what it needs to be aimed with. Never under
    /// the floor. The light terms are luminances per unit albedo.
    /// </summary>
    public static float Level(float sunHere, float sunOpen, float sky, bool night, float floor = Floor)
    {
        if (night) return floor;
        sky = MathF.Max(sky, 0f);
        float open = MathF.Max(sunOpen, 0f) + sky;
        if (open <= 1e-6f) return floor;
        float share = (MathF.Max(sunHere, 0f) + sky) / open;
        return Math.Clamp(share, floor, 1f);
    }

    /// <summary>
    /// The probe: a 2x2 view sharing the world, an orthographic camera 0.3 m above a 20 cm square lying level on the car at the ring's centre
    /// (wider than the camera's 5 cm view; drawn in no other view: ring_light_probe.gdshader), in an environment of its own (no sky, ambient,
    /// fog, glow or occlusion; a linear tonemap at exposure 1, kept in floating point). Its camera reaches a metre, so the sun's shadow map it
    /// draws covers the square and the casters toward the sun, the square at 0.3 of the reach, short of where the engine fades the shadow out
    /// (from 0.8 of it: a reach just past the square left a mesa's shadow a quarter of its depth). Drawn only while the drawn ring shows.
    /// </summary>
    public sealed class Probe
    {
        /// <summary>The probe's layer (no other node's): its camera sees it alone.</summary>
        public const uint Layer = 1u << 18;
        /// <summary>
        /// What the probe's camera takes in besides its square: a camera's cull mask also picks the lights that reach it (the sun's, the first
        /// layer) and the shadow casters it draws into its shadow map (the terrain's casters, the cars, the cockpit, the scenery): everything
        /// but the smoke's quad and the mirror's own puffs and the sky's fog. Nothing on them comes between the camera and the square, a hand's
        /// breadth over the ring.
        /// </summary>
        private const uint Casters = 0xFFFFFu & ~(I76.Game.Sim.SmokeLayer.QuadLayer | I76.Game.Sim.SmokeLayer.MirrorLayer | I76.Game.World.TerrainNode.SkyFogLayer);
        private const int Size = 2;
        private const float Above = 0.3f;
        /// <summary>
        /// The probe is drawn every this many frames. Its view draws every shadow caster and every effect whose bounds reach its slab (the
        /// smoke's and fire's, whose bounds are the map): measured at 1280x720 on M01, 0.32 ms of GPU and 0.15 ms of CPU a draw.
        /// </summary>
        private const int Every = 3;

        private readonly SubViewport _view;
        private readonly Camera3D _cam;
        private readonly MeshInstance3D _patch;
        private bool _on;
        private int _frame, _tick;

        public Probe(Node parent)
        {
            _view = new SubViewport
            {
                Name = "RingLightProbe", Size = new Vector2I(Size, Size), UseHdr2D = true, TransparentBg = false, Msaa3D = Viewport.Msaa.Disabled,
                ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Disabled, UseTaa = false, UseDebanding = false, UseOcclusionCulling = false,
                PositionalShadowAtlasSize = 0, AudioListenerEnable3D = false, HandleInputLocally = false, GuiDisableInput = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            };
            var env = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black, AmbientLightSource = Godot.Environment.AmbientSource.Disabled,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled, TonemapMode = Godot.Environment.ToneMapper.Linear, TonemapExposure = 1f,
            };
            _cam = new Camera3D
            {
                Name = "Eye", Projection = Camera3D.ProjectionType.Orthogonal, Size = 0.05f, Near = 0.05f, Far = 1f, CullMask = Layer | Casters, Current = true,
                Environment = env, Attributes = new CameraAttributesPractical { AutoExposureEnabled = false, ExposureMultiplier = 1f },
            };
            _patch = new MeshInstance3D
            {
                Name = "Patch", Mesh = new PlaneMesh { Size = new Vector2(0.2f, 0.2f) }, Layers = Layer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/ring_light_probe.gdshader") },
            };
            _view.AddChild(_cam);
            _view.AddChild(_patch);
            parent.AddChild(_view);
        }

        /// <summary>The probe's picture, for the ring's material.</summary>
        public Texture2D Texture => _view.GetTexture();

        /// <summary>
        /// Places the probe at <paramref name="at"/> (world) lying level on a car whose frame is <paramref name="car"/> (its up and right), and
        /// draws it from now on; <paramref name="on"/> false stops drawing it.
        /// </summary>
        public void Place(bool on, Vector3 at, Basis car)
        {
            if (on != _on)
            {
                _on = on;
                _tick = 0;
                if (!on) _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
            if (!on) return;
            // drawn every third frame (the light under a bridge's edge lags by two frames at most), the picture kept between
            if (_tick++ % Every == 0) _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            var up = car.Y.Normalized();
            var right = (car.X - up * car.X.Dot(up)).Normalized();
            if (!right.IsFinite() || right.LengthSquared() < 0.5f) right = up.Cross(Vector3.Forward).Normalized();
            var back = right.Cross(up);   // right-handed: x right, y up, z back
            _patch.GlobalTransform = new Transform3D(new Basis(right, up, back), at);
            // the camera looks down at it (its -z down the car's up), its x the car's right
            _cam.GlobalTransform = new Transform3D(new Basis(right, back * -1f, up), at + up * Above);
            if (Log && ++_frame % 30 == 0) LogNow();
        }

        private void LogNow()
        {
            if (_view.GetTexture()?.GetImage() is not { } img || img.GetWidth() < 1) return;
            var p = img.GetPixel(0, 0);
            float here = p.R * ProbeScale, open = p.G * ProbeScale;
            var fill = I76.Game.World.ObjectLight.TryGet("i76_cloud_fill", out var f) ? f.AsVector3() : Vector3.Zero;
            GD.Print($"ring-light: sun here {here:0.0000} open {open:0.0000} sky {0.2126f * fill.X + 0.7152f * fill.Y + 0.0722f * fill.Z:0.0000}");
        }
    }
}
