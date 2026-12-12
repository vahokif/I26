using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>Graphic Detail's Fire &amp; Smoke row ([port] fire_smoke): Original unless the file says rebuilt, and written only then.</summary>
public class FireSmokeRowTests
{
    [Fact]
    public void AFileWithoutTheKeyIsOriginal()
    {
        Assert.Equal(FireSmokeRow.Original, FireSmokeRow.FromFile(null));
        Assert.Equal(FireSmokeRow.Original, FireSmokeRow.FromFile(""));
        Assert.Equal(FireSmokeRow.Original, FireSmokeRow.FromFile("something else"));
        Assert.Equal(FireSmokeRow.Original, new ShellSettings().FireSmoke);
    }

    [Fact]
    public void TheWordsRoundTrip()
    {
        Assert.Equal(FireSmokeRow.Rebuilt, FireSmokeRow.FromFile("rebuilt"));
        Assert.Equal(FireSmokeRow.Rebuilt, FireSmokeRow.FromFile(" Rebuilt "));
        foreach (int v in new[] { FireSmokeRow.Original, FireSmokeRow.Rebuilt }) Assert.Equal(v, FireSmokeRow.FromFile(FireSmokeRow.Word(v)));
    }

    [Fact]
    public void TheRowStepsBetweenItsTwoValues()
    {
        var s = new ShellSettings();
        FireSmokeRow.Step(s);
        Assert.Equal(FireSmokeRow.Rebuilt, FireSmokeRow.Index(s));
        FireSmokeRow.Step(s);
        Assert.Equal(FireSmokeRow.Original, FireSmokeRow.Index(s));
        FireSmokeRow.Put(s, 9);
        Assert.Equal(FireSmokeRow.Rebuilt, FireSmokeRow.Index(s));
    }
}
