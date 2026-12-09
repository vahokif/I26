using I76.Formats.Assembly;
using I76.Formats.Tests;
using I76.Game.Boot;
using I76.Net;
using I76.Sim.Missions;
using I76.Sim.Session;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The Smooth Terrain rule a mission's build takes (and draws its terrain for, the smoothed or the classic one): a network game's
/// host's over the joiner's own setting, a restored snapshot's over the setting, else --smooth-terrain / --no-smooth-terrain, else Play Options'.
/// </summary>
public class SmoothTerrainRuleTests
{
    private static JoinAccept Accept(bool smooth) => new(2, 17, "m05", 1234, "vppirna1.vcf", false, 0, 0, 5, [], []) { SmoothTerrain = smooth };

    [Fact]
    public void SinglePlayerTakesTheOptionElseTheSetting()
    {
        Assert.True(SmoothTerrainRule.For(null, null, null, () => true));
        Assert.False(SmoothTerrainRule.For(null, null, null, () => false));
        Assert.False(SmoothTerrainRule.For(null, null, false, () => true));
        Assert.True(SmoothTerrainRule.For(null, null, true, () => false));
    }

    [Fact]
    public void AClientDrawsTheHostsTerrain()
    {
        Assert.True(SmoothTerrainRule.For(Accept(true), null, false, () => false));
        Assert.False(SmoothTerrainRule.For(Accept(false), null, true, () => true));
    }

    /// <summary>A new player's single-player game (the map editor's playtest too) plays on the smoothed ground; --no-smooth-terrain turns it off.</summary>
    [Fact]
    public void ANewPlayersGameIsOn()
    {
        Assert.True(SmoothTerrainRule.For(null, null, null, () => new I76.Game.Shell.ShellSettings().SmoothTerrain));
        Assert.False(SmoothTerrainRule.For(null, null, false, () => new I76.Game.Shell.ShellSettings().SmoothTerrain));
    }

    /// <summary>A join accept that never set the rule reads off (the original's ground), whatever the joiner's own default.</summary>
    [Fact]
    public void AnAcceptWithoutTheRuleIsOff()
    {
        var accept = new JoinAccept(2, 17, "m05", 1234, "vppirna1.vcf", false, 0, 0, 5, [], []);
        Assert.False(accept.SmoothTerrain);
        Assert.False(SmoothTerrainRule.For(accept, null, null, () => new I76.Game.Shell.ShellSettings().SmoothTerrain));
    }

    [InstallFact]
    public void ARestoreDrawsTheSnapshotsTerrain()
    {
        var vfs = TestInstall.Vfs;
        foreach (bool smooth in new[] { false, true })
        {
            var asm = new ModelAssembler(vfs);
            var w = new MissionWorld(vfs, asm, TestInstall.Install.Resolve("miss16", "a01.msn")!);
            var snap = new SimSession(MissionSetup.Build(vfs, w, asm, smoothTerrain: smooth)).Snapshot();
            Assert.Equal(smooth, SmoothTerrainRule.For(null, snap, !smooth, () => !smooth));
        }
        // a header it cannot read: the setting
        Assert.True(SmoothTerrainRule.For(null, [1, 2, 3], null, () => true));
    }
}
