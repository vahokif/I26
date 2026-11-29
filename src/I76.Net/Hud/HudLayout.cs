using I76.Sim.Views;

namespace I76.Net.Hud;

/// <summary>A rectangle in window pixels (the game layer turns it into Godot's).</summary>
public readonly record struct HudRect(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
}

/// <summary>
/// Where the network game's readouts sit, as plain maths (tested without Godot). The 1997 look keeps the original's
/// windows at their 640x480 places (the console and the score window at (50, 150), the chat entry at (50, 360)),
/// scaled by the window's height and measured from the window's left edge, so on a wide
/// window they sit at the left as on the original's screen instead of inside a centred 4:3 box. The modern look scales
/// with the window's height against 1080 lines, inside a safe margin.
/// </summary>
public static class HudLayout
{
    /// <summary>The 1997 look's scale: window lines per 480 (never under a half).</summary>
    public static float ClassicScale(float h) => Math.Max(0.5f, h / 480f);

    /// <summary>The original's console window: (50, 150) of 640x480, 80 columns wide.</summary>
    public static HudRect ClassicConsole(float w, float h, int lines)
    {
        float k = ClassicScale(h);
        return new HudRect(50 * k, 150 * k, Math.Min(w - 50 * k, 640 * k), lines * ClassicLine * k);
    }

    /// <summary>The original's chat entry window: (50, 360) of 640x480, one line.</summary>
    public static HudRect ClassicEntry(float w, float h)
    {
        float k = ClassicScale(h);
        return new HudRect(50 * k, 360 * k, Math.Min(w - 50 * k, 640 * k), 1.3f * ClassicLine * k);
    }

    /// <summary>The original's score window: the console's place, nine lines; the port's pages run longer.</summary>
    public static HudRect ClassicBoard(float w, float h, int lines) => ClassicConsole(w, h, lines);

    /// <summary>The score window's line <paramref name="i"/> (0 the heads), the width of the window: the locked window's pointer picks by it.</summary>
    public static HudRect ClassicRow(float w, float h, int i)
    {
        var b = ClassicBoard(w, h, 1);
        return new HudRect(b.X, b.Y + i * b.H, b.W, b.H);
    }

    /// <summary>The score window's tab stops in 640x480 pixels (16, 270, 350, 430), and the port's ping and status after them.</summary>
    public static readonly float[] ClassicTabs = [0, 16, 270, 350, 430, 500, 560];

    /// <summary>A console line's height at 480 lines, and the face's size.</summary>
    public const float ClassicLine = 20, ClassicFont = 18;

    /// <summary>The modern look's scale: window lines per 1080 (a 4K window draws twice as large, a 720p one two thirds).</summary>
    public static float ModernScale(float w, float h) => Math.Max(0.5f, Math.Min(h / 1080f, w / 1440f));

    /// <summary>
    /// The platform's safe area (desktop coordinates: on a window on a second monitor it starts at that monitor's origin) as the window sees it,
    /// taking the window's own position off; null where it does not sit on this window (another monitor's, or none reported).
    /// </summary>
    public static HudRect? PlatformSafe(HudRect? area, float windowX, float windowY, float w, float h)
    {
        if (area is not { } a || a.W <= 0 || a.W > w + 1) return null;
        var rel = new HudRect(a.X - windowX, a.Y - windowY, a.W, a.H);
        return rel.X < w * 0.25f && rel.Y < h * 0.25f && rel.Right > w * 0.75f && rel.Bottom > h * 0.75f ? rel : null;
    }

    /// <summary>The modern look's safe frame: 2.5% of the shorter side in from every edge, more if the platform reports a safe area further in.</summary>
    public static HudRect Safe(float w, float h, HudRect? platform = null)
    {
        float m = 0.025f * Math.Min(w, h);
        float x = m, y = m, r = w - m, b = h - m;
        if (platform is { } p)
        {
            x = Math.Max(x, p.X); y = Math.Max(y, p.Y);
            r = Math.Min(r, p.Right); b = Math.Min(b, p.Bottom);
        }
        return new HudRect(x, y, Math.Max(0, r - x), Math.Max(0, b - y));
    }

    /// <summary>
    /// The 2D instruments that hang from the top of the frame, in window pixels (the
    /// 640x480 frame scaled with the window's height and centred): the radar (0,0,174x119), the weapons housing
    /// (190,0,183x127) and the damage panel (392,0,241x123); with <paramref name="mirror"/> (the 2D dash only) the
    /// rear-view mirror too, (384,125,256x64). The bottom ones (speedometer, gear, specials, compass) are not the top
    /// columns' business. With <paramref name="dash3d"/> (the 3D cockpit, whose instruments are the car's model) the same places
    /// as measured on its default dash: the radar's bezel reaches 31 units further left, and the mirror sits at (463,138,225x72).
    /// <paramref name="top"/> is Play Options' Chase HUD Top Part (I76.Sim.Views.HudScale): the three panels drawn smaller, the row shrunk
    /// about the frame's middle line and its own top edge, so the columns know how far down they may start and how far in the panels
    /// reach. The mirror is the cockpit's own and stays where it is. With Chase HUD Position at Bottom (<paramref name="position"/>)
    /// nothing hangs from the top: the three are down with the bottom row (<see cref="LowInstruments"/>).
    /// </summary>
    public static HudRect[] TopInstruments(float w, float h, bool mirror, bool dash3d = false, float top = 1f,
        ChaseHudPosition position = ChaseHudPosition.Original)
    {
        float k = h / 480f, ox = (w - 640 * k) / 2;
        HudRect R(float x, float y, float rw, float rh) => new(ox + x * k, y * k, rw * k, rh * k);
        HudRect T(float x, float y, float rw, float rh)
        {
            var (x0, y0, w0, h0) = HudScale.Shrink(x, y, rw, rh, top);
            return R(x0, y0, w0, h0);
        }
        var r = new List<HudRect>();
        if (dash3d || position != ChaseHudPosition.Bottom)
            r.AddRange([dash3d ? T(-31, 0, 205, 119) : T(0, 0, 174, 119), T(190, 0, 183, 127), T(392, 0, 241, 123)]);
        if (mirror) r.Add(dash3d ? R(463, 138, 225, 72) : R(384, 125, 256, 64));
        return [.. r];
    }

    /// <summary>
    /// The 2D instruments that stand on the bottom of the window, in window pixels: the bottom row (compass, speedometer, tacho, gear
    /// strip, specials) at its size, and with Chase HUD Position at Bottom the top row's three panels where
    /// <see cref="HudScale.Arrange(float, float, float, ChaseHudPosition)"/> put them. Cut at the window's foot (the compass's
    /// art runs past it). The chat and the CB rows stand above these.
    /// </summary>
    public static HudRect[] LowInstruments(float w, float h, float top = 1f, float bottom = 1f, ChaseHudPosition position = ChaseHudPosition.Original)
    {
        float k = h / 480f;
        var a = HudScale.Arrange(w / k, top, bottom, position);
        var r = new List<HudRect>();
        for (int i = 0; i < a.Length; i++)
            if (position == ChaseHudPosition.Bottom || !HudScale.TopRow(i))
                r.Add(new HudRect(a[i].X * k, a[i].Y * k, a[i].W * k, Math.Min(a[i].H, HudScale.FrameHeight - a[i].Y) * k));
        return [.. r];
    }

    /// <summary>
    /// Where a column spanning [<paramref name="x0"/>, <paramref name="x1"/>] may start: the safe frame's top, or just
    /// under the lowest of the <paramref name="blocks"/> that overlap it sideways (by <paramref name="gap"/>), so a
    /// column beside the instruments, or on a side with none drawn, goes right to the top.
    /// </summary>
    public static float ColumnTop(IEnumerable<HudRect> blocks, float x0, float x1, float safeTop, float gap)
    {
        float top = safeTop;
        foreach (var b in blocks)
            if (b.X < x1 && b.Right > x0) top = Math.Max(top, b.Bottom + gap);
        return top;
    }

    /// <summary>
    /// Where a column spanning [<paramref name="x0"/>, <paramref name="x1"/>] must end, standing up from the bottom: the safe frame's
    /// foot, or <paramref name="gap"/> above the highest of the <paramref name="blocks"/> that overlap it sideways.
    /// </summary>
    public static float ColumnBottom(IEnumerable<HudRect> blocks, float x0, float x1, float safeBottom, float gap)
    {
        float foot = safeBottom;
        foreach (var b in blocks)
            if (b.X < x1 && b.Right > x0) foot = Math.Min(foot, b.Y - gap);
        return foot;
    }

    /// <summary>
    /// The modern network HUD's chat at the bottom left (<paramref name="s"/> its scale, <see cref="ModernScale"/>): its foot, and the
    /// highest its history climbs to, which is where the kill feed above it must stop. The foot is at 80% of the window, with the CB
    /// panel's <paramref name="cbRows"/> under it, unless the instruments standing on the window's foot (<paramref name="low"/>,
    /// <see cref="LowInstruments"/>) reach up into the chat's column: then the chat and the CB rows stand above them, and the history
    /// leaves the kill feed (from <paramref name="feedTop"/>) four of its rows.
    /// </summary>
    public static (float Foot, float Limit) ChatColumn(IEnumerable<HudRect> low, HudRect safe, float h, float s, float feedTop, int cbRows)
    {
        float w = Math.Min(640 * s, safe.W), cb = cbRows > 0 ? 10 * s + cbRows * 35 * s - 5 * s : 0;
        float foot = Math.Min(h * 0.80f, ColumnBottom(low, safe.X, safe.X + w, safe.Bottom, 12 * s) - cb);
        float limit = foot - 350 * s;
        if (foot < h * 0.80f) limit = Math.Max(limit, feedTop + 160 * s);
        return (foot, limit);
    }

    /// <summary>The lowest bottom edge of all <paramref name="blocks"/> (plus <paramref name="gap"/>), or the safe top when none: the centred prompt's place.</summary>
    public static float UnderAll(IEnumerable<HudRect> blocks, float safeTop, float gap) => ColumnTop(blocks, float.MinValue, float.MaxValue, safeTop, gap);

    /// <summary>Splits <paramref name="n"/> rows into columns of at most <paramref name="perColumn"/> (balanced), returning each column's count.</summary>
    public static int[] Columns(int n, int perColumn, int maxColumns = 2)
    {
        int cols = Math.Clamp((n + perColumn - 1) / Math.Max(1, perColumn), 1, maxColumns);
        var r = new int[cols];
        for (int i = 0; i < cols; i++) r[i] = n / cols + (i < n % cols ? 1 : 0);
        return r;
    }
}
