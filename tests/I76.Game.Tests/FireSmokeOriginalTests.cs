using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>Fire &amp; Smoke at Original: the puffs where the rebuilt smoke does not draw are the ones from before the row.</summary>
public class FireSmokeOriginalTests
{
    [Fact]
    public void AtOriginalAPuffLivesItsOwnLifeAndGrowsToItsEndSize()
    {
        Assert.Equal(SmokeLinger.Min, SmokeLinger.SettingFor(false));
        Assert.Equal(4, SmokeLinger.Min);   // the factor on a puff's life is the setting over 4 s: 1
        Assert.Equal(GunSmoke.Level.Off, GunSmoke.LevelFor(false));
        // from its start to its end size on the ease-out the puffs had
        Assert.Equal(0.8f, SmokeFade.SizeOriginal(0.8f, 3f, 0f), 5);
        Assert.Equal(0.8f + 2.2f * 0.75f, SmokeFade.SizeOriginal(0.8f, 3f, 0.5f), 5);
        Assert.Equal(3f, SmokeFade.SizeOriginal(0.8f, 3f, 1f), 5);
    }

    [Fact]
    public void TheRowIsOriginalUntilChosen() => Assert.Equal(I76.Game.Shell.FireSmokeRow.Original, new I76.Game.Shell.ShellSettings().FireSmoke);
}
