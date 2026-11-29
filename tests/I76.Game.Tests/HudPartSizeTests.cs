using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Play Options' Chase HUD Top Part and Chase HUD Bottom Part (docs/playing.md, docs/deviations.md): how big each half of the
/// 2D instruments over a chase view is drawn, and Chase HUD Position, where the top one goes. Both rows default to the original's
/// size and place. The cockpit's own dash is never scaled or moved, and the 1997 look draws both rows as the original did.
/// </summary>
public class HudPartSizeTests
{
    [Fact] public void TheTopRowStartsAtTheOriginalsOwnSize() => Assert.Equal(2, new ShellSettings().HudTopRow);
    [Fact] public void TheBottomRowStartsAtTheOriginalsOwnSize() => Assert.Equal(2, new ShellSettings().HudBottomRow);
    [Fact] public void HalfAndWholeAreWhatTheySay()
    {
        Assert.Equal(1f, I76.Sim.Views.HudScale.Of(new ShellSettings().HudTopRow));
        Assert.Equal(1f, I76.Sim.Views.HudScale.Of(new ShellSettings().HudBottomRow));
    }

    /// <summary>The offered sizes, in the order a click steps through them.</summary>
    [Fact] public void ThreeSizesAreOfferedToBothRows() => Assert.Equal(["1/4", "1/2", "1/1"], I76.Sim.Views.HudScale.Names);

    [Fact] public void TheTopRowIsAPlayOptionsRow() => Assert.Contains(PlayOptionsScreen.HudTopPartRow, PlayOptionsScreen.PortRows);
    [Fact] public void TheBottomRowIsAPlayOptionsRow() => Assert.Contains(PlayOptionsScreen.HudBottomPartRow, PlayOptionsScreen.PortRows);
    [Fact] public void ThePositionIsAPlayOptionsRow() => Assert.Contains(PlayOptionsScreen.HudPositionRow, PlayOptionsScreen.PortRows);

    /// <summary>The position row sits with the two size rows, before them.</summary>
    [Fact]
    public void ThePositionRowLeadsTheSizeRows()
    {
        int at = System.Array.IndexOf(PlayOptionsScreen.PortRows, PlayOptionsScreen.HudPositionRow);
        Assert.Equal(PlayOptionsScreen.HudTopPartRow, PlayOptionsScreen.PortRows[at + 1]);
        Assert.Equal(PlayOptionsScreen.HudBottomPartRow, PlayOptionsScreen.PortRows[at + 2]);
    }

    [Fact] public void ANewPlayerHasTheOriginalsPlace() => Assert.Equal(I76.Sim.Views.ChaseHudPosition.Original, new ShellSettings().HudPosition);

    /// <summary>A new player sees the original's frame in both looks; a player who chose small rows at the bottom still gets the
    /// original's in the 1997 look (HudScale.ForLook, HudScale.PositionForLook), and the choice is kept for the modern one.</summary>
    [Fact]
    public void ANewPlayerSeesTheOriginalsFrameInBothLooks()
    {
        var s = new ShellSettings();
        Assert.Equal((1f, 1f), I76.Sim.Views.HudScale.ForLook(false, s.HudTopRow, s.HudBottomRow));
        Assert.Equal((1f, 1f), I76.Sim.Views.HudScale.ForLook(true, s.HudTopRow, s.HudBottomRow));
        s.HudTopRow = 0; s.HudBottomRow = 1; s.HudPosition = I76.Sim.Views.ChaseHudPosition.Bottom;
        Assert.Equal((1f, 1f), I76.Sim.Views.HudScale.ForLook(true, s.HudTopRow, s.HudBottomRow));
        Assert.Equal(I76.Sim.Views.ChaseHudPosition.Original, I76.Sim.Views.HudScale.PositionForLook(true, s.HudPosition));
        Assert.Equal(I76.Sim.Views.ChaseHudPosition.Bottom, I76.Sim.Views.HudScale.PositionForLook(false, s.HudPosition));
    }

    /// <summary>The file keeps the denominator the row is named for (1/2 is 2), and the default is not written.</summary>
    [Theory]
    [InlineData(4, 0)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    public void AFileKeepsItsDenominator(int denominator, int choice)
    {
        Assert.Equal(choice, I76.Sim.Views.HudScale.Parse(denominator, 1));
        Assert.Equal(denominator, I76.Sim.Views.HudScale.Denominator(choice));
    }
}
