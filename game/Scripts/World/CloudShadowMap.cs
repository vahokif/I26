using Godot;

namespace I76.Game.World;

/// <summary>
/// The cloud-shadow map (docs/cloud-shadows.md): the volumetric layer's shade worked out once a texel over a square of the
/// layer's middle around the eye, so the world's shaders take a point's shade with one fetch instead of reading the cover
/// and the noise themselves. The square is in the cloud's own frame (game x, z with the wind's drift taken off), where the
/// cover stands still: a texel's value holds while the sun stands where it is, so there is no lag behind the wind and the
/// map is drawn again only when the eye's place in that frame has moved <see cref="Slack"/> from its middle, or the sun,
/// the layer or the softness changed. It is drawn into the back of two viewports and shown from the next frame, so the
/// world never reads a half-drawn map; its middle is snapped to whole texels, so a redraw does not move the shade.
/// </summary>
public partial class CloudShadowMap : Node
{
    /// <summary>Texels across (I76_CLOUD_MAP_SIZE), and metres across: past 30 km the haze has taken all but 0.5% of a shade.</summary>
    public static readonly int Size = System.Math.Clamp(int.TryParse(System.Environment.GetEnvironmentVariable("I76_CLOUD_MAP_SIZE"), out int n) ? n : 2048, 128, 4096);
    public const float Width = 72000f;

    /// <summary>How far the eye may move from the map's middle before it is drawn again: what is left still reaches 30 km.</summary>
    public const float Slack = Width / 2f - 30000f;

    /// <summary>I76_CLOUD_MAP=0: no map, every shader reads the cover itself (the A/B for the map).</summary>
    public static readonly bool Enabled = System.Environment.GetEnvironmentVariable("I76_CLOUD_MAP") != "0";

    /// <summary>I76_CLOUD_MAP_REDRAW=1: draw the map again every other frame whatever has moved (to measure what a redraw costs).</summary>
    private static readonly bool AlwaysRedraw = System.Environment.GetEnvironmentVariable("I76_CLOUD_MAP_REDRAW") == "1";

    private static int _version;   // bumped when what the texels hold changes (the sun, the layer)

    /// <summary>The texels no longer hold: draw the map again on the next frame.</summary>
    public static void Invalidate() => _version++;

    private readonly SubViewport[] _views = new SubViewport[2];
    private readonly ShaderMaterial[] _mats = new ShaderMaterial[2];
    private int _front = -1, _pending = -1, _drawnVersion = -1;
    private Vector2 _pendingCentre, _centre;

    public override void _Ready()
    {
        var shader = GD.Load<Shader>("res://Shaders/cloud_shadow_map.gdshader");
        for (int i = 0; i < 2; i++)
        {
            // a float target (HDR 2D): the shade is a fraction, not a colour, and no sRGB step may touch it
            var v = _views[i] = new SubViewport
            {
                Size = new Vector2I(Size, Size), Disable3D = true, UseHdr2D = true, TransparentBg = false,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, RenderTargetClearMode = SubViewport.ClearMode.Never,
            };
            _mats[i] = new ShaderMaterial { Shader = shader };
            v.AddChild(new ColorRect { Size = new Vector2(Size, Size), Material = _mats[i] });
            AddChild(v);
        }
    }

    /// <summary>The cloud's frame at the eye this frame: draw a map around it when the one shown no longer reaches.</summary>
    public void Follow(Vector2 eyeInCloud)
    {
        if (!Enabled) return;
        if (_pending >= 0)
        {
            // drawn last frame: show it
            _front = _pending;
            _pending = -1;
            _centre = _pendingCentre;
            RenderingServer.GlobalShaderParameterSet("i76_cloud_map", _views[_front].GetTexture());
            RenderingServer.GlobalShaderParameterSet("i76_cloud_map_box", new Vector4(_centre.X, _centre.Y, Width, 1f));
            return;
        }
        if (_front >= 0 && _drawnVersion == _version && (eyeInCloud - _centre).Length() <= Slack && !AlwaysRedraw) return;
        var c = CloudShadow.MapCentre(eyeInCloud, Size, Width);
        int back = _front == 0 ? 1 : 0;
        _mats[back].SetShaderParameter("centre", c);
        _mats[back].SetShaderParameter("width", Width);
        _views[back].RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        _pending = back;
        _pendingCentre = c;
        _drawnVersion = _version;
    }

    /// <summary>The sky went flat: the shaders read no map until one is drawn again.</summary>
    public void Hide()
    {
        _front = _pending = -1;
        RenderingServer.GlobalShaderParameterSet("i76_cloud_map_box", Vector4.Zero);
    }
}
