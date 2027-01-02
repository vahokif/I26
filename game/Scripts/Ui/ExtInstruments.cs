using Godot;
using I76.Game.Sim;
using I76.Net.Hud;
using I76.Sim.Views;

namespace I76.Game.Ui;

/// <summary>
/// The external instruments:
/// with Graphic Detail's Ext. Instrum. Disp. on, every view but the cockpit
/// gets the 2D dash's panels laid flat over it: radar, damage panel, compass,
/// speedometer, tachometer, PRND21, specials and weapons, each the top-left
/// w×h of its live texture at its place on the 640x480 frame (mode 5's row of
/// the layout table). The original draws them at their own size whatever the
/// display; here the 640x480 frame is scaled with the window's height and
/// centred, as the CB handset is, nearest-neighbour in both looks. Palette
/// index 255 is transparent. Play Options' Chase HUD Top Part and Bottom Part draw either row of the external set smaller
/// (I76.Sim.Views.HudScale), and Chase HUD Position at Bottom moves the top row down beside or over the bottom row
/// (HudScale.Arrange); the 2D dash and the CB handset are always full size and in place, and so is the whole set in the 1997 look,
/// whose frame is the original's own (HudScale.ForLook, HudScale.PositionForLook).
///
/// The same panels are the cockpit's 2D dash (dash3d == 0, F1 twice): all nine
/// (the mirror too, from its live view), the reticles, and none of
/// them while the head is turned from forward; the CB handset is the Hud's. The maps keep their rows bottom-up, so each
/// region is the stored image's last rows, drawn flipped.
/// </summary>
public partial class ExtInstruments : Control
{
    public required Func<Cockpit?> Pit { get; init; }
    /// <summary>The cockpit view is current: the 2D dash rather than the external instruments.</summary>
    public required Func<bool> InCockpit { get; init; }
    /// <summary>Play Options' Chase HUD Top Part and Bottom Part: the size the two rows of panels are drawn at over an external view.
    /// Not asked in the cockpit — the 2D dash is the car's own instrument board and is drawn as the original drew it.</summary>
    public Func<(float Top, float Bottom)>? RowScale { get; init; }
    /// <summary>Play Options' Chase HUD Position over an external view; the 2D dash is always the original's.</summary>
    public Func<ChaseHudPosition>? Position { get; init; }

    private (float Top, float Bottom) Row => InCockpit() || RowScale is not { } s ? (1f, 1f) : s();
    private ChaseHudPosition Pos => InCockpit() || Position is not { } p ? ChaseHudPosition.Original : p();

    private static ExtInstruments? _live;
    private bool Compact => HudPreferences.Compact && !InCockpit();
    public Rect2? CompactHandsetRect(Vector2 size) => Compact ? CompactRects(size.X, size.Y, HudPreferences.WidthPercent)[^1] : null;

    private static readonly int[] CompactOrder = [0, 7, 6, 2, 3, 4, 5, 1];

    /// <summary>The whole strip, including its reserved handset, fitted to a share of window width (0: legacy compact size).</summary>
    public static Rect2[] CompactRects(float w, float h, int widthPercent)
    {
        const float gap = 6, margin = 8;
        // Reserve a half-size handset beside the panels, including while it is lowered.
        float total = HudScale.Slots.Sum(s => s.W) + 128 + gap * HudScale.Slots.Length;
        float k = widthPercent > 0
            ? Mathf.Min(w * Math.Clamp(widthPercent, 30, 100) / 100f, w - margin * 2) / total
            : Mathf.Min(h / 480f * 0.48f, (w - margin * 2) / total);
        var rects = new Rect2[HudScale.Slots.Length + 1];
        float x = (w - total * k) / 2;
        foreach (int i in CompactOrder)
        {
            var s = HudScale.Slots[i];
            rects[i] = new Rect2(x, h - margin - s.H * k, s.W * k, s.H * k);
            x += (s.W + gap) * k;
        }
        rects[^1] = new Rect2(x, h - margin - 64 * k, 128 * k, 64 * k);
        return rects;
    }

    /// <summary>
    /// The 2D instruments' places in window pixels while they are drawn (the external ones in a chase view, or the 2D dash), or
    /// none: the network HUD keeps its side columns clear of them (HudLayout.TopInstruments).
    /// </summary>
    public static HudRect[] Blocks(float w, float h, bool mirror = true)
    {
        if (_live is not { } l || !l.IsInsideTree() || l.Pit() is not { } pit) return [];
        bool cockpit = l.InCockpit();
        if (l.Visible && l.Compact)
            return CompactRects(w, h, HudPreferences.WidthPercent).Select(r => new HudRect(r.Position.X, r.Position.Y, r.Size.X, r.Size.Y)).ToArray();
        if (cockpit && pit.Binoculars) return [];
        // the 3D cockpit's instruments are the car's model at the same places; the 2D dash and the chase view's own set are these panels
        if (cockpit && pit.Dash3D) return HudLayout.TopInstruments(w, h, mirror && pit.MirrorFace is not null, dash3d: true);
        var (top, _) = l.Row;   // the chase view's own set at its chosen size and place; the 2D dash reports (1, 1) and Original
        return l.Visible ? HudLayout.TopInstruments(w, h, mirror && cockpit && pit.MirrorFace is not null, top: top, position: l.Pos) : [];
    }

    /// <summary>
    /// The 2D instruments standing on the window's foot while they are drawn (the bottom row, and the top row too with Chase HUD
    /// Position at Bottom), or none: the network HUD's chat and CB rows and the checkpoint notice stand above them (HudLayout.LowInstruments).
    /// The 3D cockpit's are the car's model, not counted.
    /// </summary>
    public static HudRect[] LowBlocks(float w, float h)
    {
        if (_live is not { } l || !l.IsInsideTree() || !l.Visible || l.Pit() is not { } pit) return [];
        if (l.InCockpit() && (pit.Binoculars || pit.Dash3D)) return [];
        var (top, bottom) = l.Row;
        return HudLayout.LowInstruments(w, h, top, bottom, l.Pos);
    }

    public override void _EnterTree() => _live = this;
    public override void _ExitTree() { if (_live == this) _live = null; }

    private ColorRect? _mirror;
    private ShaderMaterial? _mirrorMat;

    /// <summary>The panels of HudScale.Slots, in its (draw) order; a null panel is the radar's current frame. The compass is not clipped:
    /// the whole texture, its transparent foot off the frame.</summary>
    private static readonly string?[] Panels = [null, "zsy_.map", "zcm_.map", "zspeedo6.map", "ztach6.map", "zgear101.map", "zbks_.map", "zbk_.map"];

    public override void _Ready()
    {
        AnchorRight = 1; AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
        TextureFilter = TextureFilterEnum.Nearest;
        _mirrorMat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/mirror_2d.gdshader") };
        _mirror = new ColorRect { Name = "Mirror", Material = _mirrorMat, MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        AddChild(_mirror);
    }

    public override void _Process(double delta)
    {
        if (!Visible) return;
        QueueRedraw();
        // slot 7, the mirror (hud on, so the 2D dash only), at (465, 125), not while the head is turned. The original's
        // 175x55 clip ran off the 640 frame's right edge and cut the bezel; here the whole 256x64 art is drawn, moved
        // left until its right end is on the frame (x 384)
        var pit = Pit();
        bool show = InCockpit() && pit is not null && !pit.LookingAway && pit.MirrorFace is not null;
        _mirror!.Visible = show;
        if (!show) return;
        var (view, art) = pit!.MirrorFace!.Value;
        float k = GetViewportRect().Size.Y / 480f;
        _mirror.Position = new Vector2((GetViewportRect().Size.X - 640 * k) / 2 + (640 - 256) * k, 125 * k);
        _mirror.Size = new Vector2(256, 64) * k;
        _mirrorMat!.SetShaderParameter("art", art);
        _mirrorMat.SetShaderParameter("view", view);
        _mirrorMat.SetShaderParameter("view_nearest", view);
        _mirrorMat.SetShaderParameter("faithful", pit.Faithful);
    }

    public override void _Draw()
    {
        if (Pit() is not { } pit) return;
        var size = GetViewportRect().Size;
        if (Compact)
        {
            DrawCompact(pit, size);
            return;
        }
        float k = size.Y / 480f;
        // panels drawn from a texture pack (more texels than the slot's original pixels) are filtered; the originals nearest
        var filter = pit.Panels.Scale("zsy_.map") > 1 ? TextureFilterEnum.Linear : TextureFilterEnum.Nearest;
        if (TextureFilter != filter) TextureFilter = filter;
        var origin = new Vector2((size.X - 640 * k) / 2, 0);
        bool dash = InCockpit();
        var (topRow, bottomRow) = Row;
        // Play Options' Chase HUD parts and position: each row at its size, the top row where the position puts it (the frame as
        // the original laid it out in the dash)
        var at = HudScale.Arrange(size.X / k, topRow, bottomRow, Pos);
        for (int i = 0; i < Panels.Length; i++)
        {
            if (dash && pit.LookingAway) break;   // The nine panels wait for the head to come forward
            var panel = Panels[i];
            var (_, _, w, h) = HudScale.Slots[i];
            // a panel not drawn into yet is the original's empty descriptor: its slot is skipped
            if ((panel is null ? pit.RadarTexture : pit.Panels.Texture(panel)) is not { } tex) continue;
            // the slot is the original's pixels; a panel drawn from a pack (ps texels a pixel) is read at its scale
            int th = tex.GetHeight(), ps = panel is null ? pit.RadarScale : pit.Panels.Scale(panel);
            var (sx, sy, sw, sh) = at[i];
            float s = sw / w;
            // y flipped about the slot: local row 0 (stored row th − h·ps, the picture's row h − 1) lands at the slot's foot
            DrawSetTransformMatrix(new Transform2D(new Vector2(k * s, 0), new Vector2(0, -k * s), new Vector2(sx, sy + sh) * k));
            DrawTextureRectRegion(tex, new Rect2(0, 0, w, h), new Rect2(0, th - h * ps, w * ps, h * ps));
        }
        DrawSetTransformMatrix(Transform2D.Identity);
        // the reticles are drawn whatever the head does, the 2D dash only
        if (dash && pit.Reticle() is { } r)
            DrawTextureRect(r.Tex, new Rect2(origin + new Vector2(r.X, r.Y) * k, new Vector2(32, 32) * k), false);
    }
    private void DrawCompact(Cockpit pit, Vector2 size)
    {
        TextureFilter = pit.Faithful ? TextureFilterEnum.Nearest : TextureFilterEnum.LinearWithMipmapsAnisotropic;
        var rects = CompactRects(size.X, size.Y, HudPreferences.WidthPercent);
        for (int i = 0; i < Panels.Length; i++)
        {
            var panel = Panels[i];
            var (_, _, w, h) = HudScale.Slots[i];
            if ((panel is null ? pit.RadarTexture : pit.Panels.Texture(panel)) is not { } tex) continue;
            int s = panel is null ? pit.RadarScale : pit.Panels.Scale(panel);
            var r = rects[i];
            float k = r.Size.X / w;
            DrawSetTransformMatrix(new Transform2D(new Vector2(k, 0), new Vector2(0, -k),
                r.Position + new Vector2(0, r.Size.Y)));
            DrawTextureRectRegion(tex, new Rect2(0, 0, w, h),
                new Rect2(0, tex.GetHeight() - h * s, w * s, h * s));
        }
        DrawSetTransformMatrix(Transform2D.Identity);
    }
}
