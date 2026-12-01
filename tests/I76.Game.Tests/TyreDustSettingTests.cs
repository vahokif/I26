using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Graphic Detail's Tyre Dust row in shell.cfg: on until the player says otherwise, so a file from before the row (the 16-byte
/// graphics block and no tyre_dust key) comes up with it on.
/// </summary>
public class TyreDustSettingTests
{
    [Fact]
    public void ANewPlayerHasItOn() => Assert.True(new ShellSettings().TyreDust);

    [Theory]
    [InlineData(null, true)]      // never written: the feature ships on
    [InlineData("on", true)]
    [InlineData("off", false)]
    public void AFileKeepsItsChoice(string? stored, bool on) => Assert.Equal(on, ShellSettings.TyreDustFrom(stored));
}
