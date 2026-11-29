using I76.Sim.Views;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// Play Options' Chase HUD Position (docs/playing.md, docs/deviations.md): Original draws the external instruments' frame as
/// the original laid it out; Bottom moves the top row (radar, weapons housing, damage panel) down to the bottom edge with the
/// other row (HudScale.Arrange). Checked at every size of both rows and at 4:3, 16:10, 16:9 and 21:9: on the screen, no panel
/// over another, the upper part of the view clear and the car's column clear above the dials.
/// </summary>
public class HudPositionTests
{
    /// <summary>Window widths in 480-line units: 4:3, 16:10, 16:9, 2560x1080 and 3440x1440.</summary>
    public static readonly float[] Widths = [640, 768, 1280 / 720f * 480, 2560 / 1080f * 480, 3440 / 1440f * 480];

    public static TheoryData<float, float, float> Cases()
    {
        var d = new TheoryData<float, float, float>();
        foreach (var w in Widths)
            foreach (var t in HudScale.Fractions)
                foreach (var b in HudScale.Fractions)
                    d.Add(w, t, b);
        return d;
    }

    private static bool Overlap((float X, float Y, float W, float H) a, (float X, float Y, float W, float H) b) =>
        a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

    [Fact] public void ANewPlayerHasTheOriginalsPlace() => Assert.Equal(ChaseHudPosition.Original, default(ChaseHudPosition));

    [Fact] public void TwoPlacesAreOffered() => Assert.Equal(["Original", "Bottom"], HudScale.PositionNames);

    /// <summary>shell.cfg's [port] hud_position: "bottom" read back as Bottom; absent (read as "") or anything else is the original's.</summary>
    [Theory]
    [InlineData("bottom", ChaseHudPosition.Bottom)]
    [InlineData("Bottom", ChaseHudPosition.Bottom)]
    [InlineData("original", ChaseHudPosition.Original)]
    [InlineData("", ChaseHudPosition.Original)]
    [InlineData(null, ChaseHudPosition.Original)]
    [InlineData("top", ChaseHudPosition.Original)]
    public void AFileKeepsItsPlace(string? stored, ChaseHudPosition p) => Assert.Equal(p, HudScale.ParsePosition(stored));

    [Theory]
    [InlineData(ChaseHudPosition.Original)]
    [InlineData(ChaseHudPosition.Bottom)]
    public void APlaceRoundTrips(ChaseHudPosition p) => Assert.Equal(p, HudScale.ParsePosition(HudScale.PositionKey(p)));

    /// <summary>The 1997 look draws the original's layout whatever is chosen, as it does the sizes; the modern look the choice.</summary>
    [Theory]
    [InlineData(ChaseHudPosition.Original)]
    [InlineData(ChaseHudPosition.Bottom)]
    public void The1997LookKeepsTheOriginalsPlace(ChaseHudPosition chosen)
    {
        Assert.Equal(ChaseHudPosition.Original, HudScale.PositionForLook(true, chosen));
        Assert.Equal(chosen, HudScale.PositionForLook(false, chosen));
        // and the frame it then draws is the original's, at the original's sizes
        var (t, b) = HudScale.ForLook(true, 0, 0);
        var drawn = HudScale.Arrange(Widths[2], t, b, HudScale.PositionForLook(true, chosen));
        for (int i = 0; i < drawn.Length; i++)
        {
            var (x, y, w, h) = HudScale.Slots[i];
            Assert.Equal((x + (Widths[2] - 640) / 2, (float)y, (float)w, (float)h), drawn[i]);
        }
    }

    /// <summary>Original is the frame as it was before the position existed: each row shrunk about the middle line and its own edge, centred.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void OriginalIsTheShrunkFrameCentred(float width, float top, float bottom)
    {
        var a = HudScale.Arrange(width, top, bottom, ChaseHudPosition.Original, out var how);
        Assert.Equal(HudArrangement.Original, how);
        for (int i = 0; i < a.Length; i++)
        {
            var (x, y, w, h) = HudScale.Slots[i];
            var (sx, sy, sw, sh) = HudScale.Shrink(x, y, w, h, HudScale.TopRow(i) ? top : bottom);
            Assert.Equal((sx + (width - 640) / 2, sy, sw, sh), a[i]);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void BottomLeavesTheBottomRowWhereItWas(float width, float top, float bottom)
    {
        var o = HudScale.Arrange(width, top, bottom, ChaseHudPosition.Original);
        var a = HudScale.Arrange(width, top, bottom, ChaseHudPosition.Bottom);
        for (int i = 0; i < a.Length; i++)
            if (!HudScale.TopRow(i)) Assert.Equal(o[i], a[i]);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void BottomKeepsEveryPanelOnTheScreenAndOffTheOthers(float width, float top, float bottom)
    {
        var a = HudScale.Arrange(width, top, bottom, ChaseHudPosition.Bottom, out var how);
        Assert.NotEqual(HudArrangement.Original, how);
        for (int i = 0; i < a.Length; i++)
        {
            if (!HudScale.TopRow(i)) continue;
            var p = a[i];
            Assert.True(p.X >= -0.01f && p.X + p.W <= width + 0.01f, $"slot {i} off the side ({how})");
            Assert.True(p.Y >= 0 && p.Y + p.H <= HudScale.FrameHeight + 0.01f, $"slot {i} off the top or the foot ({how})");
            Assert.Equal(HudScale.Slots[i].W * top, p.W, 3);           // at its row's size
            for (int j = 0; j < a.Length; j++)
                if (j != i) Assert.False(Overlap(p, a[j]), $"slot {i} over slot {j} ({how}, {width:0}, {top}/{bottom})");
        }
    }

    /// <summary>The point of Bottom: nothing in the top third of the view at any size, nothing above the middle on a 16:9 or wider
    /// window, and the car's column clear down to its rear bumper.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void BottomClearsTheRoadAhead(float width, float top, float bottom)
    {
        var a = HudScale.Arrange(width, top, bottom, ChaseHudPosition.Bottom, out var how);
        float cx = width / 2;
        foreach (var p in a)
        {
            Assert.True(p.Y >= HudScale.FrameHeight / 3, $"a panel in the top third ({how}, {width:0}, {top}/{bottom}: {p.Y:0})");
            if (width >= 1280 / 720f * 480 - 0.01f) Assert.True(p.Y >= HudScale.FrameHeight / 2 - 0.01f, $"a panel above the middle ({how}: {p.Y:0})");
            if (p.X < cx + HudScale.CarHalfWidth && p.X + p.W > cx - HudScale.CarHalfWidth)
                Assert.True(p.Y >= HudScale.CarFoot - 0.01f, $"a panel over the car ({how}, {width:0}, {top}/{bottom})");
        }
    }

    /// <summary>Bottom is never higher than Original: the top row comes down, and at full size every panel is below the frame's middle
    /// unless the window is 4:3 and only towers fit.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void BottomIsLowerThanTheOriginal(float width, float top, float bottom)
    {
        var o = HudScale.Arrange(width, top, bottom, ChaseHudPosition.Original);
        var a = HudScale.Arrange(width, top, bottom, ChaseHudPosition.Bottom);
        foreach (int i in new[] { HudScale.Radar, HudScale.Weapons, HudScale.Damage }) Assert.True(a[i].Y > o[i].Y);
    }

    /// <summary>Which layout a window gets: one band when everything fits beside the bottom row, the row parted around the car on
    /// a 16:9 window at the original's sizes, towers on a 4:3 one.</summary>
    [Theory]
    [InlineData(640f, 1f, 1f, HudArrangement.Towers)]
    [InlineData(853.3333f, 1f, 1f, HudArrangement.Parted)]
    [InlineData(1137.7778f, 1f, 1f, HudArrangement.Parted)]
    [InlineData(853.3333f, 0.5f, 0.5f, HudArrangement.Band)]
    [InlineData(640f, 0.5f, 0.5f, HudArrangement.Row)]
    [InlineData(640f, 0.25f, 1f, HudArrangement.Row)]
    [InlineData(853.3333f, 1f, 0.25f, HudArrangement.Row)]
    [InlineData(1137.7778f, 0.5f, 1f, HudArrangement.Band)]
    [InlineData(640f, 0.25f, 0.25f, HudArrangement.Band)]
    public void EachWindowGetsItsLayout(float width, float top, float bottom, HudArrangement expected)
    {
        HudScale.Arrange(width, top, bottom, ChaseHudPosition.Bottom, out var how);
        Assert.Equal(expected, how);
    }

    /// <summary>Parted at 16:9: the radar and the weapons housing left of the car and the damage panel right of it, top edges in line, all
    /// standing a gap over the dials.</summary>
    [Fact]
    public void PartedStandsOnTheDials()
    {
        float w = 1280 / 720f * 480;
        var a = HudScale.Arrange(w, 1, 1, ChaseHudPosition.Bottom);
        Assert.True(a[HudScale.Radar].X < a[HudScale.Weapons].X);
        Assert.True(a[HudScale.Weapons].X + a[HudScale.Weapons].W <= w / 2 - HudScale.CarHalfWidth + 0.01f);
        Assert.True(a[HudScale.Damage].X >= w / 2 + HudScale.CarHalfWidth - 0.01f);
        Assert.Equal(a[HudScale.Radar].Y, a[HudScale.Weapons].Y);
        Assert.Equal(373 - HudScale.Gap, a[HudScale.Weapons].Y + a[HudScale.Weapons].H, 3);
        Assert.Equal(373 - HudScale.Gap, a[HudScale.Damage].Y + a[HudScale.Damage].H, 3);
    }

    /// <summary>A band stands on the bottom edge, the radar and weapons housing just left of the bottom row and the damage panel just right.</summary>
    [Fact]
    public void ABandStandsOnTheFoot()
    {
        float w = 1280 / 720f * 480;
        var a = HudScale.Arrange(w, 0.5f, 0.5f, ChaseHudPosition.Bottom);
        foreach (int i in new[] { HudScale.Radar, HudScale.Weapons, HudScale.Damage }) Assert.Equal(HudScale.FrameHeight, a[i].Y + a[i].H, 3);
        Assert.Equal(a[HudScale.Compass].X - HudScale.Gap, a[HudScale.Weapons].X + a[HudScale.Weapons].W, 3);
        Assert.Equal(a[HudScale.Specials].X + a[HudScale.Specials].W + HudScale.Gap, a[HudScale.Damage].X, 3);
    }
}
