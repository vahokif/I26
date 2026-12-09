using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Play Options' Smooth Terrain and the host's: on for a new player, a Play Options row by its plain name. shell.cfg keeps the choice
/// both ways, so an explicit off survives a restart; a file without the key (a new player's, or one from when the key was written only
/// when on) comes up on.
/// </summary>
public class SmoothTerrainSettingTests
{
    [Fact]
    public void ANewPlayerHasItOn()
    {
        var s = new ShellSettings();
        Assert.True(s.SmoothTerrain);
        Assert.True(s.HostSmoothTerrain);
    }

    [Fact]
    public void AHostedGameHasItOnUnlessTheFormSaysOff() => Assert.True(new NetLaunch(0).SmoothTerrain);

    [Theory]
    [InlineData(null, true)]     // absent: the default, a file from when it was off by default too
    [InlineData(true, true)]
    [InlineData(false, false)]   // an explicit off
    public void AFileKeepsItsChoice(bool? stored, bool on) => Assert.Equal(on, ShellSettings.SmoothTerrainFrom(stored));

    /// <summary>Save writes both keys whatever they hold, and each reads back as written: an off is not left out to read back as on.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AChoiceSurvivesARestart(bool play, bool host)
    {
        var keys = new ShellSettings { SmoothTerrain = play, HostSmoothTerrain = host }.SmoothTerrainKeys().ToDictionary(k => k.Key, k => k.On);
        Assert.Equal(2, keys.Count);
        Assert.Equal(play, ShellSettings.SmoothTerrainFrom(keys["smooth_terrain"]));
        Assert.Equal(host, ShellSettings.SmoothTerrainFrom(keys["host_smooth_terrain"]));
    }

    [Fact]
    public void ItIsAPlayOptionsRow() => Assert.Contains("Smooth Terrain", PlayOptionsScreen.PortRows);
}
