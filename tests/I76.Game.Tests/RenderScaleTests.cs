using Godot;
using I76.Game.Boot;
using Xunit;

namespace I76.Game.Tests;

/// <summary>Graphic Detail's Render Scale and the Anti-Aliasing row's 8x step.</summary>
public class RenderScaleTests
{
    [Fact] public void ScalesAre100And150And200Percent()
    {
        Assert.Equal(1f, RenderScale.Scale(0));
        Assert.Equal(1.5f, RenderScale.Scale(1));
        Assert.Equal(2f, RenderScale.Scale(2));
        Assert.Equal(2f, RenderScale.Scale(9));   // clamped
        Assert.Equal(1f, RenderScale.Scale(-1));
    }

    [Fact] public void ParseKeepsTheDefaultForAnythingNotOffered()
    {
        Assert.Equal(0, RenderScale.Parse(null));
        Assert.Equal(0, RenderScale.Parse(100));
        Assert.Equal(0, RenderScale.Parse(175));
        Assert.Equal(1, RenderScale.Parse(150));
        Assert.Equal(2, RenderScale.Parse(200));
    }

    [Fact] public void TheAntiAliasingRowHasEightX()
    {
        Assert.Equal(["Off", "2x", "4x", "8x"], RenderScale.AntiAliasing);
        Assert.Equal(Viewport.Msaa.Disabled, RenderScale.Msaa(0, false));
        Assert.Equal(Viewport.Msaa.Msaa2X, RenderScale.Msaa(1, false));
        Assert.Equal(Viewport.Msaa.Msaa4X, RenderScale.Msaa(2, false));
        Assert.Equal(Viewport.Msaa.Msaa8X, RenderScale.Msaa(3, false));
    }

    [Fact] public void EightXIsFourXWhereTheRendererHasNoEightX() => Assert.Equal(Viewport.Msaa.Msaa4X, RenderScale.Msaa(3, true));

    [Fact] public void TheSupersampledViewIsNoBiggerThanFourK()
    {
        Assert.Equal(2f, RenderScale.Capped(2f, new Vector2I(1920, 1080)));     // 3840x2160
        Assert.Equal(1.5f, RenderScale.Capped(1.5f, new Vector2I(2560, 1440)));  // 3840x2160
        Assert.Equal(1.5f, RenderScale.Capped(2f, new Vector2I(2560, 1440)), 3);  // 200 % lowered to 4K's pixels
        Assert.Equal(1f, RenderScale.Capped(2f, new Vector2I(3840, 2160)));      // a 4K desktop: drawn as it is
        Assert.Equal(1f, RenderScale.Capped(2f, new Vector2I(5120, 2880)));      // never under 100 %
        Assert.Equal(1f, RenderScale.Capped(1f, new Vector2I(1280, 720)));
        Assert.Equal(2f, RenderScale.Capped(2f, new Vector2I(0, 0)));           // no size yet: as chosen
    }

    [Fact] public void TheViewsBuffersGrowWithItsPixelsAndSamples()
    {
        var w = new Vector2I(3440, 1440);
        long one = RenderScale.TargetBytes(w, 1f, 1);
        Assert.Equal((long)(3440L * 1440 * RenderScale.ResolvedBytes), one);   // at 100 % no scaled copy
        Assert.True(RenderScale.TargetBytes(w, 1f, 8) > RenderScale.TargetBytes(w, 1f, 4));
        // 200 %: four times the drawn pixels, and the window-sized result it is scaled into
        Assert.Equal(4 * RenderScale.TargetBytes(w, 1f, 8) + (long)(3440L * 1440 * RenderScale.WindowBytes), RenderScale.TargetBytes(w, 2f, 8), 1e-6);
        Assert.Equal(0, RenderScale.TargetBytes(new Vector2I(0, 0), 2f, 8));
        Assert.Equal(1, RenderScale.Samples(Viewport.Msaa.Disabled));
        Assert.Equal(8, RenderScale.Samples(RenderScale.Msaa(3, false)));
        Assert.Equal(4, RenderScale.Samples(RenderScale.Msaa(3, true)));
    }

    [Fact] public void TheMemoryCapLowersTheScaleOnlyAsFarAsTheBuffersMustFit()
    {
        var w = new Vector2I(3440, 1440);
        long need = RenderScale.TargetBytes(w, 2f, 8);
        Assert.Equal(2f, RenderScale.Capped(2f, w, 8, need));          // fits: as chosen
        Assert.Equal(2f, RenderScale.Capped(2f, w, 8, long.MaxValue));
        float held = RenderScale.Capped(2f, w, 8, need / 2);
        Assert.InRange(held, 1.3f, 1.5f);
        Assert.True(RenderScale.TargetBytes(w, held, 8) <= need / 2);   // the held scale fits
        Assert.True(RenderScale.TargetBytes(w, held + 0.01f, 8) > need / 2);   // and is the most that does, to the percent
        Assert.Equal(System.MathF.Round(held * 100) / 100, held);
        Assert.Equal(1f, RenderScale.Capped(2f, w, 8, 0));             // never under 100 %
        Assert.Equal(1f, RenderScale.Capped(1f, w, 8, 0));
        Assert.Equal(2f, RenderScale.Capped(2f, new Vector2I(0, 0), 8, 0));
        Assert.True(RenderScale.Capped(2f, w, 2, need / 2) > held);    // fewer samples, more scale for the same memory
    }

    [Fact] public void TheBudgetIsTheCardsShareLessWhatTheGameHoldsBesidesTheView()
    {
        // an 11 GiB card: 3/4 of it, less 3 GiB of textures and meshes (the engine's 3.5 GiB less the view's own 0.5 GiB)
        Assert.Equal((long)(11264 * RenderScale.MemoryShare * 1048576) - (3L << 30), RenderScale.Budget(RenderScale.Auto, 11264, 7L << 29, 1L << 29));
        Assert.Equal(0, RenderScale.Budget(RenderScale.Auto, 4096, 6L << 30, 0));   // full already: nothing (then 100 %)
        Assert.Null(RenderScale.Budget(RenderScale.Auto, null, 1L << 30, 0));       // not known: the 3840x2160 rule
        Assert.Null(RenderScale.Budget(RenderScale.Auto, 0, 1L << 30, 0));
        Assert.Equal(2048L << 20, RenderScale.Budget(2048, null, 1L << 30, 0));      // render_scale_cap=2048 over everything
        Assert.Equal(2048L << 20, RenderScale.Budget(2048, 11264, 9L << 30, 0));
    }

    /// <summary>A 3440x1440 desktop on an 11 GiB card: the 3840x2160 rule holds 200 % at 129 %; the memory cap draws every step as chosen.</summary>
    [Fact] public void AnElevenGigabyteCardAt3440x1440DrawsEveryStepUnderTheMemoryCap()
    {
        var w = new Vector2I(3440, 1440);
        Assert.InRange(RenderScale.Capped(2f, w), 1.29f, 1.30f);
        long budget = RenderScale.Budget(RenderScale.Auto, 11264, 3L << 30, 0)!.Value;
        foreach (int samples in new[] { 1, 2, 4, 8 })
            Assert.Equal(2f, RenderScale.Capped(2f, w, samples, budget));
        // a 4K desktop on an 8 GiB card with 2 GiB of textures: 200 % with 8x is held, 4x is not lowered as far
        var k4 = new Vector2I(3840, 2160);
        long b8 = RenderScale.Budget(RenderScale.Auto, 8192, 2L << 30, 0)!.Value;
        float at8 = RenderScale.Capped(2f, k4, 8, b8), at4 = RenderScale.Capped(2f, k4, 4, b8);
        Assert.InRange(at8, 1f, 1.99f);
        Assert.True(at4 >= at8);
    }

    [Theory]
    [InlineData("off", 0)]
    [InlineData(" OFF ", 0)]
    [InlineData("auto", RenderScale.Auto)]
    [InlineData("3072", 3072)]
    [InlineData("4k", null)]
    [InlineData("0", null)]
    [InlineData("-5", null)]
    [InlineData("lots", null)]
    [InlineData(null, null)]
    public void TheCapKeyReadsFourKAutoOffOrMegabytes(string? word, int? cap) => Assert.Equal(cap, RenderScale.ParseCap(word));

    [Fact] public void TheCapKeyIsWrittenAsItIsReadAndDefaultsToTheFourKRule()
    {
        foreach (int? cap in new int?[] { null, RenderScale.Auto, 0, 3072 })
            Assert.Equal(cap, RenderScale.ParseCap(RenderScale.CapWord(cap)));
        Assert.Equal("4k", RenderScale.CapWord(null));
        Assert.Null(new I76.Game.Shell.ShellSettings().RenderScaleCap);
    }

    [Fact] public void TheRowShowsTheChoiceAsItIsWhenNothingHoldsIt()
    {
        Assert.Equal("200%", RenderScale.Label(2));
        Assert.Equal(RenderScale.Names, RenderScale.Shown);
        Assert.Null(RenderScale.Held);
    }

    /// <summary>A held choice: the pads' value column has room for the scale drawn.</summary>
    [Fact] public void AHeldChoiceShowsTheScaleDrawn()
    {
        Assert.Equal("held 155%", RenderScale.Label(2, 2, 155));
        Assert.Equal("150%", RenderScale.Label(1, 2, 155));      // another value of the row, as it is
        Assert.Equal("200%", RenderScale.Label(2, 2, null));
        Assert.Equal("200%", RenderScale.Label(2, 2, 200));
    }

    [Fact] public void TheDeveloperPanelsCapStepsReadTheKeysValues()
    {
        Assert.Equal(0, I76.Game.Ui.DevSettings.RenderScaleCapStep(null));
        Assert.Equal(1, I76.Game.Ui.DevSettings.RenderScaleCapStep(RenderScale.Auto));
        Assert.Equal(2, I76.Game.Ui.DevSettings.RenderScaleCapStep(0));
        Assert.Equal(3, I76.Game.Ui.DevSettings.RenderScaleCapStep(512));
        Assert.Equal(5, I76.Game.Ui.DevSettings.RenderScaleCapStep(2048));
        Assert.Equal(5, I76.Game.Ui.DevSettings.RenderScaleCapStep(2500));   // set by hand: the nearest
        Assert.Equal(6, I76.Game.Ui.DevSettings.RenderScaleCapStep(16384));
    }
}
