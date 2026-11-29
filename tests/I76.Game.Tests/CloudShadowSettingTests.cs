using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Graphic Detail's Cloud Shadows row in shell.cfg: on until the player says otherwise.
/// </summary>
public class CloudShadowSettingTests
{
    [Fact]
    public void ANewPlayerHasThemOn() => Assert.True(new ShellSettings().CloudShadows);

    [Theory]
    [InlineData(null, true)]      // never written: the feature ships on
    [InlineData("on", true)]
    [InlineData("off", false)]
    public void AFileKeepsItsChoice(string? stored, bool on) => Assert.Equal(on, ShellSettings.CloudShadowsFrom(stored));
}
