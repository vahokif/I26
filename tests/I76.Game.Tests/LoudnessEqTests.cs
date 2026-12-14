using System.Numerics;
using I76.Formats.Audio;
using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Audio Control's Loudness ([port] loudness, LoudnessEq): the shelves and trim per level, checked against Godot's own shelf
/// filters (AudioFilterSW's low and high shelf at the effect's default resonance, 0.5, one stage: the square of the gain far
/// from the corner and the gain at it, measured), the setting's key and its row.
/// </summary>
public class LoudnessEqTests
{
    /// <summary>Godot's shelf (servers/audio/audio_filter_sw.cpp) in dB at <paramref name="hz"/>, for a gain given as Godot's (the plateau's square root).</summary>
    private static double ShelfDb(double hz, double cutoff, double gain, bool high, double rate)
    {
        double w = 2 * Math.PI * cutoff / rate, sin = Math.Sin(w), cos = Math.Cos(w), g = gain;
        double beta = Math.Sqrt(g) / Math.Sqrt(0.5);
        double a0, a1, a2, b0, b1, b2;
        if (!high)
        {
            a0 = (g + 1) + (g - 1) * cos + beta * sin;
            b0 = g * ((g + 1) - (g - 1) * cos + beta * sin);
            b1 = 2 * g * ((g - 1) - (g + 1) * cos);
            b2 = g * ((g + 1) - (g - 1) * cos - beta * sin);
            a1 = -2 * ((g - 1) + (g + 1) * cos);
            a2 = (g + 1) + (g - 1) * cos - beta * sin;
        }
        else
        {
            a0 = (g + 1) - (g - 1) * cos + beta * sin;
            b0 = g * ((g + 1) + (g - 1) * cos + beta * sin);
            b1 = -2 * g * ((g - 1) + (g + 1) * cos);
            b2 = g * ((g + 1) + (g - 1) * cos - beta * sin);
            a1 = 2 * ((g - 1) - (g + 1) * cos);
            a2 = (g + 1) - (g - 1) * cos - beta * sin;
        }
        var z = Complex.FromPolarCoordinates(1, -2 * Math.PI * hz / rate);
        return 20 * Math.Log10(((b0 + b1 * z + b2 * z * z) / (a0 + a1 * z + a2 * z * z)).Magnitude);
    }

    /// <summary>The curve's two shelves together, dB, before the trim.</summary>
    private static double EqDb(LoudnessEq.Curve c, double hz, double rate) =>
        ShelfDb(hz, c.Low.Hz, c.Low.GodotGain, false, rate) + ShelfDb(hz, c.High.Hz, c.High.GodotGain, true, rate);

    private static IEnumerable<double> Sweep(double rate)
    {
        for (double hz = 10; hz < rate / 2 * 0.995; hz *= 1.005) yield return hz;
    }

    [Fact]
    public void OffIsFlatAndTheDefault()
    {
        var c = LoudnessEq.At(LoudnessEq.Off);
        Assert.Equal(0f, c.Low.Db);
        Assert.Equal(0f, c.High.Db);
        Assert.Equal(0f, c.TrimDb);
        Assert.Equal(1f, c.Low.GodotGain);
        Assert.Equal(1f, c.High.GodotGain);
        Assert.Equal(LoudnessEq.Off, new ShellSettings().Loudness);
    }

    [Fact]
    public void EachStepLiftsMoreAndTrimsAtLeastItsLargestLift()
    {
        for (int l = 1; l <= LoudnessEq.Max; l++)
        {
            LoudnessEq.Curve was = LoudnessEq.At(l - 1), c = LoudnessEq.At(l);
            Assert.True(c.Low.Db > was.Low.Db, $"level {l}: low shelf");
            Assert.True(c.High.Db > was.High.Db, $"level {l}: high shelf");
            Assert.True(c.TrimDb < was.TrimDb, $"level {l}: trim");
            Assert.True(c.Low.Db > c.High.Db, "the bass is lifted most");
        }
        Assert.Equal(["Off", "Low", "Medium", "High"], LoudnessEq.Names);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void NoFrequencyLeavesLouderThanItCame(double rate)
    {
        // the rule: the trim is at least the most the shelves give at any frequency, so a full-scale tone stays at or under full scale
        for (int l = 0; l <= LoudnessEq.Max; l++)
        {
            var c = LoudnessEq.At(l);
            double peak = Sweep(rate).Max(hz => EqDb(c, hz, rate));
            Assert.True(peak + c.TrimDb <= 1e-4, $"level {l} at {rate} Hz: peak {peak:0.0000} dB, trim {c.TrimDb} dB");
        }
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void HighLiftsTheBassAndTheTopAndLeavesTheMiddle(double rate)
    {
        var c = LoudnessEq.At(LoudnessEq.Max);
        foreach (double hz in new[] { 60.0, 80, 100 })
            Assert.InRange(EqDb(c, hz, rate), 5.9, 9.0);
        foreach (double hz in new[] { 300.0, 500, 1000, 2000, 4000 })
            Assert.InRange(EqDb(c, hz, rate), -0.01, 0.3);
        foreach (double hz in new[] { 12000.0, 16000 })
            Assert.InRange(EqDb(c, hz, rate), 2.0, 4.0);
    }

    [Fact]
    public void TheKeyReadsBackAndAnythingElseIsOff()
    {
        for (int l = 0; l <= LoudnessEq.Max; l++) Assert.Equal(l, LoudnessEq.Parse(LoudnessEq.Key(l)));
        Assert.Equal(LoudnessEq.Max, LoudnessEq.Parse(" High "));
        Assert.Equal(LoudnessEq.Off, LoudnessEq.Parse("loud"));
        Assert.Equal(LoudnessEq.Off, LoudnessEq.Parse(null));
        Assert.Equal("medium", LoudnessEq.Key(2));
        Assert.Equal("off", LoudnessEq.Key(-1));
    }

    [Fact]
    public void TheRowIsOnTheSheetsBlankFirstLine()
    {
        // Audio Control's lines are 23 apart, the Music Level on the second (140): the first, blank in the original, is 117
        Assert.Equal(140 - 23, AudioScreen.LoudnessY);
        Assert.Equal("Loudness", AudioScreen.LoudnessRow);
    }
}
