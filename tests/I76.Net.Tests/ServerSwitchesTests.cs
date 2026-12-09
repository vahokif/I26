using I76.ServerTool;
using Xunit;

namespace I76.Net.Tests;

/// <summary>i26-server's Smooth Terrain: on by default, off with --no-smooth-terrain; --smooth-terrain still taken, the later of the two counting.</summary>
public class ServerSwitchesTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(true, "--arena", "m05")]
    [InlineData(true, "--smooth-terrain")]
    [InlineData(false, "--no-smooth-terrain")]
    [InlineData(false, "--arena", "m05", "--no-smooth-terrain", "--port", "7676")]
    [InlineData(false, "--smooth-terrain", "--no-smooth-terrain")]
    [InlineData(true, "--no-smooth-terrain", "--smooth-terrain")]
    public void SmoothTerrainIsOnUnlessTurnedOff(bool on, params string[] args) => Assert.Equal(on, ServerSwitches.SmoothTerrain(args));
}
