using I76.Sim.Views;
using I76.Net.Hud;
using I76.Sim.Missions;
using Xunit;

namespace I76.Net.Tests;

/// <summary>The network HUD's logic, shared by both looks: the feed's rate cap, the score window's order, pages and boot numbers, the 1997 look's places.</summary>
public class HudTests
{
    private static List<PlayerRow> Rows(int n, Func<int, int>? team = null) =>
        [.. Enumerable.Range(0, n).Select(i => new PlayerRow((byte)i, $"p{i}", (byte)(team?.Invoke(i) ?? 0), i * 10, i, 0, 50, 100 + i, true))];

    private static string Team(int t) => $"t{t}";

    [Fact] public void FeedShowsFourBulkLinesEveryTwoSecondsAndCountsTheRest()
    {
        var f = new HudFeed();
        for (int i = 0; i < 10; i++) f.Add(new FeedEntry(FeedKind.Join, $"j{i}", 0.1 * i));
        Assert.Equal(4, f.Lines.Count);
        Assert.Equal(6, f.More);
        // chat and notices are never capped
        for (int i = 0; i < 10; i++) Assert.True(f.Add(new FeedEntry(FeedKind.Chat, $"c{i}", 1)));
        Assert.True(f.Add(new FeedEntry(FeedKind.Notice, "*** flag", 1)));
        // a new window two seconds after the first line opens
        Assert.True(f.Add(new FeedEntry(FeedKind.Kill, "k", 2.0)));
        // the "more" count goes after ten seconds without another
        f.Expire(0.9 + HudFeed.Life + 0.01);
        Assert.Equal(0, f.More);
    }

    [Fact] public void FeedKeepsChatForTheHistoryAndDropsOldEvents()
    {
        var f = new HudFeed();
        f.Add(new FeedEntry(FeedKind.Kill, "k", 0));
        for (int i = 0; i < HudFeed.KeepChat + 5; i++) f.Add(new FeedEntry(FeedKind.Chat, $"c{i}", 0));
        f.Expire(100);
        Assert.Equal(HudFeed.KeepChat, f.Lines.Count);
        Assert.All(f.Lines, l => Assert.Equal(FeedKind.Chat, l.Kind));
        Assert.Equal("c5", f.Lines[0].Text);
        // the 1997 look's console: the last seven younger than ten seconds
        Assert.Empty(f.Recent(100, HudFeed.Life, 7));
        Assert.Equal(8, f.Recent(100, double.MaxValue, 8).Count);
    }

    [Fact] public void ChatStaysLongerThanTheConsolesOtherLines()
    {
        var f = new HudFeed();
        f.Add(new FeedEntry(FeedKind.Kill, "k", 0));
        f.Add(new FeedEntry(FeedKind.Chat, "hello", 0));
        // after the other lines' ten seconds only the chat is still shown, and it is until its own span is over
        var shown = f.Recent(HudFeed.Life + 1, HudFeed.ChatLife, 30, l => l.Kind == FeedKind.Chat || HudFeed.Life + 1 - l.At <= HudFeed.Life);
        Assert.Equal(["hello"], shown.Select(l => l.Text));
        Assert.True(HudFeed.ChatLife > HudFeed.Life);
        Assert.Empty(f.Recent(HudFeed.ChatLife + 1, HudFeed.ChatLife, 30));
    }

    [Fact] public void FadeIsWholeUntilTheLastPartOfALinesLife()
    {
        Assert.Equal(1f, HudFeed.Alpha(0, 10));
        Assert.Equal(1f, HudFeed.Alpha(8.5, 10));
        Assert.Equal(0.5f, HudFeed.Alpha(9.25, 10), 3);
        Assert.Equal(0f, HudFeed.Alpha(10, 10));
    }

    [Fact] public void RanksAreCompetitionRanks() => Assert.Equal([1, 2, 2, 4], ScoreTable.Ranks([9, 5, 5, 1]));

    [Fact] public void ClassicWindowIsSlotOrderTenRowsAPageWithOwnRowKept()
    {
        var c = new ScoreContext(MeleeKind.Combat, false, 25, false, ScoreOrder.Slot, ScoreTable.ClassicRows);
        var v = ScoreTable.Players(Rows(32), c, 0, Team);
        Assert.Equal(4, v.Pages);
        Assert.Equal(11, v.Lines.Count);                     // ten and one's own, kept in view
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 25], v.Lines.Select(l => l.Slot));
        Assert.True(v.Lines[^1].Pinned);
        Assert.Equal(">", v.Lines[^1].Mark);
        Assert.Empty(v.Numbered);
        // a page past the end is clamped
        Assert.Equal(3, ScoreTable.Players(Rows(32), c, 9, Team).Page);
    }

    [Fact] public void HostNumbersNineOthersAPageAndMarksItsOwnH()
    {
        var c = new ScoreContext(MeleeKind.Combat, false, 0, true, ScoreOrder.Slot, ScoreTable.ClassicRows);
        var v = ScoreTable.Players(Rows(20), c, 1, Team);
        Assert.Equal(3, v.Pages);                            // 19 others, nine a page
        Assert.Equal("H", v.Lines.Single(l => l.Slot == 0).Mark);
        Assert.Equal([10, 11, 12, 13, 14, 15, 16, 17, 18], v.Numbered.Select(n => (int)n.Slot));
        Assert.Equal("1", v.Lines.Single(l => l.Slot == 10).Mark);
        Assert.Equal("9", v.Lines.Single(l => l.Slot == 18).Mark);
        Assert.True(v.Lines.Single(l => l.Slot == 0).IsHost);
    }

    [Fact] public void ModernWindowRanksBestFirstAndNumbersInThatOrder()
    {
        var c = new ScoreContext(MeleeKind.Combat, false, 0, true, ScoreOrder.Ranked, ScoreTable.ModernRows);
        var v = ScoreTable.Players(Rows(12), c, 0, Team);
        Assert.Equal([11, 10, 9, 8, 7, 6, 5, 4, 3, 0], v.Lines.Select(l => l.Slot));   // the host's own row in its ranked place
        Assert.Equal(11, v.Numbered[0].Slot);
        Assert.Equal(1, v.Lines[0].Rank);
        // a client's page is two columns of sixteen
        var cc = c with { Host = false, MySlot = 0 };
        var p = ScoreTable.Players(Rows(48), cc, 0, Team);
        Assert.Equal(2, p.Pages);
        Assert.Equal(33, p.Lines.Count);
        Assert.Equal(0, p.Lines[^1].Slot);
    }

    [Fact] public void TeamPlayGroupsByTeamWithTotalsAndCtfCapturesAreNotSummed()
    {
        var rows = Rows(8, i => 1 + i % 2);
        var c = new ScoreContext(MeleeKind.Combat, true, 0, false, ScoreOrder.Ranked, ScoreTable.ModernRows);
        var v = ScoreTable.Players(rows, c, 0, Team);
        Assert.Equal(ScoreLineKind.Team, v.Lines[0].Kind);
        Assert.Equal(2, v.Lines[0].Team);                   // odd slots score more
        Assert.Equal(10 + 30 + 50 + 70, v.Lines[0].Score);
        Assert.Equal(10, v.Lines.Count);
        Assert.Equal(1, v.Lines[1].Rank);
        var ctf = rows.Select(r => r with { Kills = r.Team == 1 ? 3 : 1 }).ToList();
        var t = ScoreTable.Teams(ctf, MeleeKind.Ctf, Team);
        Assert.Equal(3, t[0].Kills);
        Assert.Equal(1, t[1].Kills);
    }

    [Fact] public void ClassicPlacesAreTheOriginalsFromTheLeftEdge()
    {
        var c = HudLayout.ClassicConsole(1920, 1080, 5);
        Assert.Equal(50 * 2.25f, c.X);
        Assert.Equal(150 * 2.25f, c.Y);
        var e = HudLayout.ClassicEntry(1920, 1080);
        Assert.Equal(360 * 2.25f, e.Y);
        Assert.Equal(c.X, e.X);
        // a 4K window doubles the modern look; a narrow one scales by its width
        Assert.Equal(2f, HudLayout.ModernScale(3840, 2160));
        Assert.Equal(1280 / 1440f, HudLayout.ModernScale(1280, 1024), 3);
        Assert.Equal([16, 16], HudLayout.Columns(32, 16));
        Assert.Equal([9], HudLayout.Columns(9, 16));
        Assert.Equal([17, 16], HudLayout.Columns(33, 16));
    }

    // #120: a 2560x1440 window on a second monitor right of a 1920 one: the platform reports its safe area in desktop coordinates
    [Fact]
    public void PlatformSafeAreaIsTakenInTheWindowsOwnCoordinates()
    {
        var onSecond = HudLayout.PlatformSafe(new HudRect(1920, 0, 2560, 1400), 1920, 0, 2560, 1440);
        Assert.Equal(new HudRect(0, 0, 2560, 1400), onSecond);
        Assert.Equal(0f, HudLayout.Safe(2560, 1440, onSecond).X - 36f);   // the frame's own 2.5 % margin, not 1920
        Assert.Null(HudLayout.PlatformSafe(new HudRect(0, 0, 1920, 1080), 1920, 0, 2560, 1440));   // another monitor's
        Assert.Null(HudLayout.PlatformSafe(new HudRect(0, 0, 0, 0), 0, 0, 2560, 1440));
        Assert.Equal(new HudRect(10, 30, 1900, 1050), HudLayout.PlatformSafe(new HudRect(10, 30, 1900, 1050), 0, 0, 1920, 1080));
    }

    [Theory]
    [InlineData(1920, 1080)] [InlineData(2560, 1080)] [InlineData(1440, 1080)] [InlineData(1280, 720)] [InlineData(3440, 1440)]
    public void SideColumnsClearTheInstrumentsOrGoToTheTop(float w, float h)
    {
        var safe = HudLayout.Safe(w, h);
        var inst = HudLayout.TopInstruments(w, h, false);
        float s = HudLayout.ModernScale(w, h), colW = 340 * s;
        float left = HudLayout.ColumnTop(inst, safe.X, safe.X + colW, safe.Y, 12 * s);
        float right = HudLayout.ColumnTop(inst, safe.Right - 300 * s, safe.Right, safe.Y, 12 * s);
        float k = h / 480f, ox = (w - 640 * k) / 2;
        foreach (var (top, x0, x1) in new[] { (left, safe.X, safe.X + colW), (right, safe.Right - 300 * s, safe.Right) })
        {
            Assert.True(top >= safe.Y);
            foreach (var b in inst)
                if (b.X < x1 && b.Right > x0) Assert.True(top >= b.Bottom, "overlaps an instrument");
            Assert.True(top <= 130 * k + 12 * s + 0.01f, "never lower than the instruments' foot");
        }
        // a window wide enough that the radar starts right of the left column: that column is at the top
        if (ox > safe.X + colW) Assert.Equal(safe.Y, left);
    }

    [Fact] public void NoInstrumentsMeansTheSafeTop()
    {
        var safe = HudLayout.Safe(1920, 1080);
        Assert.Equal(safe.Y, HudLayout.ColumnTop([], 0, 1920, safe.Y, 10));
        Assert.Equal(safe.Y, HudLayout.UnderAll([], safe.Y, 10));
    }

    [Fact] public void TheThreeDDashReachesFurtherLeft()
    {
        var two = HudLayout.TopInstruments(1920, 1080, true);
        var three = HudLayout.TopInstruments(1920, 1080, true, dash3d: true);
        Assert.True(three[0].X < two[0].X);
        Assert.Equal(two[0].Right, three[0].Right, 2);
        Assert.Equal(two[1], three[1]);
    }

    [Fact] public void TheMirrorOnlyJoinsTheTwoDDash()
    {
        Assert.Equal(3, HudLayout.TopInstruments(1920, 1080, false).Length);
        var all = HudLayout.TopInstruments(1920, 1080, true);
        Assert.Equal(4, all.Length);
        Assert.Equal(189 * 2.25f, HudLayout.UnderAll(all, 0, 0), 2);
        // the radar's foot at 1080 lines: 119 of 480 lines
        Assert.Equal(119 * 2.25f, HudLayout.TopInstruments(1920, 1080, false)[0].Bottom, 2);
    }

    /// <summary>Play Options' Chase HUD Top Part: the three panels drawn smaller, the row shrinking as a row about the frame's middle
    /// line so its panels stay as close to one another as they were, and the columns beside them may start higher. The mirror is the
    /// cockpit's own and stays where it is.</summary>
    [Fact] public void AShrunkTopRowLetsTheColumnsUp()
    {
        var full = HudLayout.TopInstruments(1920, 1080, false);
        var half = HudLayout.TopInstruments(1920, 1080, false, top: 0.5f);
        Assert.Equal(full[0].Y, half[0].Y, 2);                     // the row still hangs from the top of the frame
        Assert.Equal(full[0].Bottom / 2, half[0].Bottom, 2);       // and ends half as far down
        Assert.True(half[0].X > full[0].X && half[0].X < full[2].X);   // the row comes in towards the middle line, panels and gaps alike
        Assert.Equal(full[2].W / 2, half[2].W, 2);                 // the damage panel is half as wide and nearer the middle
        Assert.True(half[2].Right < full[2].Right);
        Assert.True(HudLayout.UnderAll(half, 0, 0) < HudLayout.UnderAll(full, 0, 0));
        Assert.Equal(HudLayout.TopInstruments(1920, 1080, true)[3], HudLayout.TopInstruments(1920, 1080, true, top: 0.5f)[3]);
    }

    /// <summary>Chase HUD Position at Bottom: nothing hangs from the top, so the strip, the kill feed and the host's prompt go to the safe top.</summary>
    [Theory]
    [InlineData(1920, 1080)] [InlineData(2560, 1080)] [InlineData(1440, 1080)] [InlineData(1280, 720)]
    public void AtTheBottomTheTopIsFree(float w, float h)
    {
        var safe = HudLayout.Safe(w, h);
        var inst = HudLayout.TopInstruments(w, h, false, position: ChaseHudPosition.Bottom);
        Assert.Empty(inst);
        Assert.Equal(safe.Y, HudLayout.ColumnTop(inst, safe.X, safe.Right, safe.Y, 12));
        Assert.Equal(safe.Y, HudLayout.UnderAll(inst, safe.Y, 12));
        // the 3D cockpit's own are the car's, wherever the chase view's go
        Assert.Equal(3, HudLayout.TopInstruments(w, h, false, dash3d: true, position: ChaseHudPosition.Bottom).Length);
    }

    /// <summary>The instruments on the window's foot: the bottom row's five, and with Bottom the top row's three too, cut at the foot.</summary>
    [Fact]
    public void TheLowInstrumentsAreTheBottomRowAndWhatCameDown()
    {
        var o = HudLayout.LowInstruments(1920, 1080);
        var b = HudLayout.LowInstruments(1920, 1080, position: ChaseHudPosition.Bottom);
        Assert.Equal(5, o.Length);
        Assert.Equal(8, b.Length);
        foreach (var r in b) Assert.True(r.Bottom <= 1080.01f && r.Y >= 0);
        Assert.Equal(373 * 2.25f, o.Min(r => r.Y), 2);                   // the dials' top at 1080 lines
        Assert.Equal(240 * 2.25f, b.Min(r => r.Y), 2);                   // the parted row's top: the middle of the window
    }

    [Fact] public void NoLowInstrumentsMeansTheSafeFoot() => Assert.Equal(1000, HudLayout.ColumnBottom([], 0, 100, 1000, 10));

    public static TheoryData<float, float, float, float, int> ChatCases()
    {
        var d = new TheoryData<float, float, float, float, int>();
        foreach (var (w, h) in new[] { (1920f, 1080f), (2560f, 1080f), (1440f, 1080f), (1280f, 720f), (1024f, 768f) })
            foreach (var t in new[] { 0.25f, 0.5f, 1f })
                foreach (var b in new[] { 0.25f, 0.5f, 1f })
                    foreach (var cb in new[] { 0, 2, 5 })
                        d.Add(w, h, t, b, cb);
        return d;
    }

    /// <summary>
    /// The modern network HUD's chat and CB rows over the instruments on the window's foot (HudLayout.ChatColumn): with Chase HUD
    /// Position at Bottom at every size and window, the chat's column from its history's top down through the CB rows never runs
    /// into a panel, and the kill feed keeps its rows above it.
    /// </summary>
    [Theory]
    [MemberData(nameof(ChatCases))]
    public void TheChatStandsAboveTheInstruments(float w, float h, float top, float bottom, int cbRows)
    {
        var safe = HudLayout.Safe(w, h);
        float s = HudLayout.ModernScale(w, h), gap = 12 * s, colW = Math.Min(640 * s, safe.W);
        var low = HudLayout.LowInstruments(w, h, top, bottom, ChaseHudPosition.Bottom);
        float feedTop = HudLayout.ColumnTop(HudLayout.TopInstruments(w, h, false, top: top, position: ChaseHudPosition.Bottom), safe.X, safe.X + 400 * s, safe.Y, gap);
        var (foot, limit) = HudLayout.ChatColumn(low, safe, h, s, feedTop, cbRows);
        float cbFoot = cbRows > 0 ? foot + 10 * s + cbRows * 35 * s - 5 * s : foot;
        Assert.True(foot <= h * 0.80f + 0.01f);
        Assert.True(cbFoot <= safe.Bottom + 0.01f, "the CB rows run off the safe frame");
        foreach (var r in low)
            if (r.X < safe.X + colW && r.Right > safe.X)
                Assert.True(cbFoot <= r.Y - gap + 0.01f, $"the chat or the CB rows over a panel at ({r.X:0},{r.Y:0})");
        Assert.True(limit >= feedTop + 160 * s - 0.01f || foot >= h * 0.80f - 0.01f, "the kill feed lost its rows");
    }

    /// <summary>The original's place is kept on a wide window: with the top row at the top and no more than two CB rows, the chat's foot
    /// is at 80% of the window and its history climbs 350 units, as before the position existed. On a 4:3 window the chat's column
    /// reaches over the speedometer, and the chat stands above it.</summary>
    [Fact]
    public void A4By3ChatStandsOverTheSpeedometer()
    {
        var safe = HudLayout.Safe(1440, 1080);
        var (foot, _) = HudLayout.ChatColumn(HudLayout.LowInstruments(1440, 1080), safe, 1080, 1, safe.Y, 0);
        Assert.Equal(373 * 2.25f - 12, foot, 2);
    }

    [Theory]
    [InlineData(1920, 1080)] [InlineData(2560, 1080)] [InlineData(1280, 720)]
    public void TheOriginalPlaceKeepsTheChatWhereItWas(float w, float h)
    {
        var safe = HudLayout.Safe(w, h);
        float s = HudLayout.ModernScale(w, h);
        var (foot, limit) = HudLayout.ChatColumn(HudLayout.LowInstruments(w, h), safe, h, s, safe.Y, 2);
        Assert.Equal(h * 0.80f, foot, 2);
        Assert.Equal(h * 0.80f - 350 * s, limit, 2);
    }

    [Fact] public void RacePlaceSharesTies() => Assert.Equal(2, ScoreTable.Place(3, [4, 3, 3, 1]));
}
