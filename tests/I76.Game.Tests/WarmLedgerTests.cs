using I76.Game.Boot;
using Xunit;

namespace I76.Game.Tests;

/// <summary>The effects' rehearsal's record of what it made (Main.WarmSteps): what is still there once it is over is reported.</summary>
public class WarmLedgerTests
{
    /// <summary>The rehearsal's ledger reports the nodes still alive, in the order they were made, and nothing once all are gone.</summary>
    [Fact]
    public void TheLedgerReportsWhatIsStillThere()
    {
        var l = new WarmLedger();
        l.Made(3, "a"); l.Made(1, "b"); l.Made(2, "c"); l.Made(1, "b again");
        Assert.Equal(3, l.Count);
        Assert.True(l.Contains(1));
        Assert.Equal(["a", "c"], l.Leaks(id => id != 1));
        Assert.Empty(l.Leaks(_ => false));
    }
}
