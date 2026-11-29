namespace I76.Sim.Views;

/// <summary>
/// The port's Chase HUD rows (Play Options): how big the 2D instrument panels over an external view are drawn. The original
/// draws them at full size in both halves of its 640x480 instrument frame — the top row the radar, the weapon housing and the
/// damage panel, the bottom row the compass, the speedometer, the tacho, the gear strip and the specials — and here either row
/// can be drawn at a quarter, a half or full size. A row shrinks as a row: each panel keeps its place in it, so the panels come
/// closer to one another as they get smaller instead of spreading out to the corners. The cockpit's own dash is never scaled (its panels are the car's
/// interior), and neither is the CB handset. The rows are the modern look's choice: the 1997 look draws the original's frame at the original's own
/// sizes whatever is set (<see cref="ForLook"/>), as it has no cloud shadows and no haze. View only: nothing the simulation decides follows it.
/// Play Options' Chase HUD Position moves the top row down to the bottom edge with the other (<see cref="Arrange"/>).
/// </summary>
public static class HudScale
{
    /// <summary>The offered sizes, as a fraction of the original's; the index is a choice (see <see cref="Names"/>).</summary>
    public static readonly float[] Fractions = [0.25f, 0.5f, 1f];
    public static readonly string[] Names = ["1/4", "1/2", "1/1"];

    /// <summary>Play Options' defaults: both rows as the original drew them.</summary>
    public const int TopDefault = 2, BottomDefault = 2;

    /// <summary>The instrument frame the panels are laid out in, as the original laid it out.</summary>
    public const float FrameWidth = 640, FrameHeight = 480;

    public static int Clamp(int choice) => System.Math.Clamp(choice, 0, Fractions.Length - 1);

    /// <summary>The size a choice draws at.</summary>
    public static float Of(int choice) => Fractions[Clamp(choice)];

    /// <summary>A choice's size as the whole number shell.cfg keeps: the denominator (4, 2 or 1).</summary>
    public static int Denominator(int choice) => (int)System.Math.Round(1 / Of(choice));

    /// <summary>
    /// The sizes the two rows are drawn at in a look. The 1997 look draws the instrument frame as the original laid it out — both rows at their own
    /// size whatever Play Options say, as it has neither cloud shadows nor haze — and the modern look draws them at the chosen sizes. The choices
    /// are only read, never changed: they keep what the player set and the modern look finds them again on the next F12.
    /// </summary>
    public static (float Top, float Bottom) ForLook(bool mode1997, int top, int bottom) =>
        mode1997 ? (1f, 1f) : (Of(top), Of(bottom));

    /// <summary>The choice for a shell.cfg [port] value (the denominator); anything not offered is <paramref name="fallback"/>.</summary>
    public static int Parse(int denominator, int fallback)
    {
        for (int i = 0; i < Fractions.Length; i++)
            if (Denominator(i) == denominator) return i;
        return Clamp(fallback);
    }

    /// <summary>
    /// A slot of the 640x480 frame shrunk to <paramref name="s"/> about the frame's middle line and its row's own edge: the top row
    /// hangs from the top of the frame and the bottom row stands on the bottom, so a smaller row eats screen towards the middle of
    /// the view and not at its edges. Scaling a row about one line keeps the panels in their order and their gaps shrink with them,
    /// which is what makes a small row read as one small instrument panel and not as five loose ones. 1 leaves the slot where the
    /// original drew it.
    /// </summary>
    public static (float X, float Y, float W, float H) Shrink(float x, float y, float w, float h, float s)
    {
        if (s == 1f) return (x, y, w, h);
        float ay = y + h / 2 < FrameHeight / 2 ? 0 : FrameHeight;
        const float ax = FrameWidth / 2;
        return (ax + (x - ax) * s, ay + (y - ay) * s, w * s, h * s);
    }

    /// <summary>
    /// The external instruments' eight slots in the 640x480 frame, in draw order (ExtInstruments names their panels in the same
    /// order): the radar, the damage panel, the compass, the speedometer, the tachometer, the gear strip, the specials and the
    /// weapons housing.
    /// </summary>
    public static readonly (int X, int Y, int W, int H)[] Slots =
    [
        (0, 0, 174, 119), (392, 0, 241, 123), (15, 433, 64, 64), (220, 373, 80, 80),
        (350, 373, 80, 80), (220, 452, 213, 30), (458, 404, 183, 79), (190, 0, 183, 127),
    ];

    public const int Radar = 0, Damage = 1, Compass = 2, Speedo = 3, Tacho = 4, Gear = 5, Specials = 6, Weapons = 7;

    /// <summary>The slot hangs from the top of the frame (the radar, the weapons housing, the damage panel).</summary>
    public static bool TopRow(int slot) => Slots[slot].Y + Slots[slot].H / 2 < FrameHeight / 2;

    /// <summary>Play Options' Chase HUD Position as shell.cfg keeps it ([port] hud_position, written only when not Original).</summary>
    public static readonly string[] PositionNames = ["Original", "Bottom"];

    public static ChaseHudPosition ParsePosition(string? s) =>
        string.Equals(s, "bottom", System.StringComparison.OrdinalIgnoreCase) ? ChaseHudPosition.Bottom : ChaseHudPosition.Original;

    public static string PositionKey(ChaseHudPosition p) => p == ChaseHudPosition.Bottom ? "bottom" : "original";

    /// <summary>The position a look draws: the 1997 look keeps the original's frame whatever is chosen, as it does for the sizes.</summary>
    public static ChaseHudPosition PositionForLook(bool mode1997, ChaseHudPosition chosen) => mode1997 ? ChaseHudPosition.Original : chosen;

    /// <summary>The space between two panels the Bottom position puts side by side or one on another, in 480-line units.</summary>
    public const float Gap = 6;

    /// <summary>
    /// The chase view's car, as the Bottom position keeps it clear: the column this far either side of the screen's middle, down
    /// to <see cref="CarFoot"/> (the F2 camera draws the car about 100 units wide with its rear bumper near 313 of 480).
    /// </summary>
    public const float CarHalfWidth = 60, CarFoot = 320;

    /// <summary>
    /// Every slot's place on the screen, in 480-line units from the window's top-left corner (the frame scaled with the window's
    /// height; <paramref name="width"/> is the window's width in those units), each row drawn at its size.
    /// Original: the frame centred, as the original laid it out (and as <see cref="Shrink"/> shrinks it).
    /// Bottom: the bottom row where it is, and the top row's three panels moved down to stand with it, the first of these that
    /// fits:
    /// <list type="number">
    /// <item><b>Band</b>: beside the bottom row on the bottom edge, the radar and the weapons housing to its left and the damage
    /// panel to its right, when the window is wide enough for one band;</item>
    /// <item><b>Row</b>: the three as a row, centred, standing just above the bottom row, when that keeps under the car;</item>
    /// <item><b>Parted</b>: that row opened in the middle so the car shows between: the radar and the weapons housing to the
    /// left of the car, the damage panel to its right, each standing on the bottom row (up to half as far again from the car's
    /// column as the window allows);</item>
    /// <item><b>Towers</b>: on a window too narrow for that, the radar over the compass's side, the weapons housing over the
    /// specials (the two weapon lists one over the other), and the damage panel over whichever side stays lower.</item>
    /// </list>
    /// No panel of one row overlaps another, all stay on the screen, and the car's column stays clear above the dials.
    /// </summary>
    public static (float X, float Y, float W, float H)[] Arrange(float width, float top, float bottom, ChaseHudPosition position) =>
        Arrange(width, top, bottom, position, out _);

    /// <inheritdoc cref="Arrange(float, float, float, ChaseHudPosition)"/>
    public static (float X, float Y, float W, float H)[] Arrange(float width, float top, float bottom, ChaseHudPosition position, out HudArrangement how)
    {
        float ox = (width - FrameWidth) / 2;
        var r = new (float X, float Y, float W, float H)[Slots.Length];
        for (int i = 0; i < Slots.Length; i++)
        {
            var (x, y, w, h) = Slots[i];
            var (sx, sy, sw, sh) = Shrink(x, y, w, h, TopRow(i) ? top : bottom);
            r[i] = (sx + ox, sy, sw, sh);
        }
        how = HudArrangement.Original;
        if (position != ChaseHudPosition.Bottom) return r;

        float cx = width / 2;
        var placed = new List<int>();
        for (int i = 0; i < Slots.Length; i++) if (!TopRow(i)) placed.Add(i);
        float lb = float.MaxValue, rb = float.MinValue;
        foreach (int i in placed) { lb = System.Math.Min(lb, r[i].X); rb = System.Math.Max(rb, r[i].X + r[i].W); }
        int[] left = [Radar, Weapons], right = [Damage], all = [Radar, Weapons, Damage];

        // a group's panels side by side from x, a gap apart; returns its width
        float Lay(int[] g, float x)
        {
            foreach (int i in g) { r[i].X = x; x += r[i].W + Gap; }
            return x - Gap - r[g[0]].X;
        }
        float Width(int[] g) => g.Sum(i => r[i].W) + Gap * (g.Length - 1);
        // the highest a panel over [x0, x1] may reach down to: a gap above everything placed under it, or the frame's foot
        float Floor(float x0, float x1)
        {
            float f = FrameHeight;
            foreach (int i in placed)
                if (r[i].X < x1 + Gap && r[i].X + r[i].W + Gap > x0) f = System.Math.Min(f, r[i].Y - Gap);
            return f;
        }
        // a group stands on what is under it as a row: top edges in line, as the original's top row hangs
        float Stand(int[] g)
        {
            float t = g.Min(i => Floor(r[i].X, r[i].X + r[i].W) - r[i].H);
            foreach (int i in g) { r[i].Y = t; placed.Add(i); }
            return t;
        }

        float wl = Width(left), wr = Width(right);
        if (lb - Gap - wl >= 0 && rb + Gap + wr <= width)
        {
            how = HudArrangement.Band;
            Lay(left, lb - Gap - wl);
            Lay(right, rb + Gap);
            foreach (int i in all) r[i].Y = FrameHeight - r[i].H;
            return r;
        }
        Lay(all, cx - Width(all) / 2);
        if (Width(all) <= width && all.Min(i => Floor(r[i].X, r[i].X + r[i].W) - r[i].H) >= CarFoot)
        {
            how = HudArrangement.Row;
            Stand(all);
            return r;
        }
        if (cx - CarHalfWidth - wl >= 0 && cx + CarHalfWidth + wr <= width)
        {
            // as far apart as the window allows, up to half as much again, so a car swinging through a bend stays between them
            how = HudArrangement.Parted;
            float c = System.Math.Clamp(System.Math.Min(cx - wl, width - cx - wr), CarHalfWidth, 1.5f * CarHalfWidth);
            Lay(left, cx - c - wl);
            Lay(right, cx + c);
            Stand(left);
            Stand(right);
            return r;
        }
        // towers: each side's panel aligned with the bottom row's own edge, but never into the car's column or off the screen
        how = HudArrangement.Towers;
        float frameL = ox + FrameWidth / 2 - FrameWidth / 2 * bottom, frameR = ox + FrameWidth / 2 + FrameWidth / 2 * bottom;
        float LeftX(float w) => System.Math.Max(0, System.Math.Min(frameL, cx - CarHalfWidth - w));
        float RightX(float w) => System.Math.Min(width, System.Math.Max(frameR, cx + CarHalfWidth + w)) - w;
        void On(int i, float x) { r[i].X = x; r[i].Y = Floor(x, x + r[i].W) - r[i].H; placed.Add(i); }
        On(Radar, LeftX(r[Radar].W));
        On(Weapons, RightX(r[Weapons].W));
        float dl = LeftX(r[Damage].W), dr = RightX(r[Damage].W);
        On(Damage, Floor(dl, dl + r[Damage].W) >= Floor(dr, dr + r[Damage].W) ? dl : dr);
        return r;
    }
}

/// <summary>Play Options' Chase HUD Position: where the external instruments' top row goes over a chase view.</summary>
public enum ChaseHudPosition
{
    /// <summary>The original's: hung from the top of the frame.</summary>
    Original,
    /// <summary>Down at the bottom edge with the other row, so the road ahead is clear.</summary>
    Bottom,
}

/// <summary>Which of <see cref="HudScale.Arrange(float, float, float, ChaseHudPosition)"/>'s layouts a window and the sizes got.</summary>
public enum HudArrangement { Original, Band, Row, Parted, Towers }
