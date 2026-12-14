using System.Text.RegularExpressions;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The decals' fades toward their boxes' faces are never 0. The engine fades a decal by pow(1 - height, fade); on the face itself
/// that is pow(0, 0), which most GPUs answer with no number, and one such pixel (a leaf standing through the top of a burning
/// wreck's ground glow) was spread by Glow into a white ball for a frame. Read from the sources: the decals are engine objects.
/// </summary>
public class DecalFadeTests
{
    private static string Scripts()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "game", "Scripts", "Sim", "GroundMark.cs"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return Path.Combine(dir!, "game", "Scripts");
    }

    [Fact]
    public void The_shared_upper_fade_is_a_small_positive_number()
    {
        var m = Regex.Match(File.ReadAllText(Path.Combine(Scripts(), "Sim", "GroundMark.cs")), @"public const float UpperFade = ([0-9.]+)f;");
        Assert.True(m.Success, "GroundMark.UpperFade");
        float fade = float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(fade, 0.005f, 0.1f);
        // whole to within a hair of the face: nine tenths of its strength a hundredth of the box under it
        Assert.True(MathF.Pow(0.01f, fade) > 0.9f);
    }

    [Fact]
    public void No_decal_is_given_a_fade_of_zero()
    {
        var zero = new Regex(@"\b(UpperFade|LowerFade)\s*=\s*0(\.0*)?f?\s*[,;}]");
        var made = new Regex(@"new Decal\b");
        int decals = 0;
        foreach (string file in Directory.EnumerateFiles(Scripts(), "*.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            Assert.False(zero.IsMatch(text), $"{Path.GetFileName(file)} gives a decal a fade of 0");
            foreach (Match d in made.Matches(text))
            {
                decals++;
                // the initialiser that follows names both fades (the engine's own defaults, 0.3, are fine too, but ours say what they are)
                string init = text.Substring(d.Index, Math.Min(900, text.Length - d.Index));
                Assert.Contains("UpperFade =", init);
                Assert.Contains("LowerFade =", init);
            }
        }
        Assert.True(decals >= 2, "the fire's glow and the ground marks");
    }
}
