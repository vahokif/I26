using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>Play Options' Smooth Terrain and the host's: off for a new player (the original's ground), a Play Options row by its plain name.</summary>
public class SmoothTerrainSettingTests
{
    [Fact]
    public void ANewPlayerHasItOff()
    {
        var s = new ShellSettings();
        Assert.False(s.SmoothTerrain);
        Assert.False(s.HostSmoothTerrain);
    }

    [Fact]
    public void ItIsAPlayOptionsRow() => Assert.Contains("Smooth Terrain", PlayOptionsScreen.PortRows);
}
