using I76.Game.Shell;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Smoke Linger ([port] smoke_hang, SmokeLinger): one setting in seconds that every modern smoke takes its life from, 4 s to 5 min, 5 min
/// by default; up to 24 s the puffs end with their lives (what smoke_linger's percent drew), past it they hang on as haze until about the
/// setting; a file without it carries smoke_linger, smoke_haze and smoke_fade forward; the pools grow with it; visual only.
/// </summary>
[Collection("OriginalBehavior")]   // OriginalBehavior.Apply sets the smoke statics too: one collection with the settings tests
public class SmokeLingerTests
{

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("long", null)]
    [InlineData("60", 60)]
    [InlineData("1", 4)]
    [InlineData("999", 300)]
    public void TheFilesSecondsAreClamped(string? word, int? seconds) => Assert.Equal(seconds, SmokeLinger.Parse(word));

    [Fact]
    public void ThePuffsEndWithTheirLivesUpToTwentyFourSeconds()
    {
        int was = SmokeLinger.Seconds;
        try
        {
            SmokeLinger.Seconds = 4;
            Assert.Equal(1f, SmokeLinger.Factor);
            Assert.Equal(3072, SmokeLinger.Pool(3072));
            SmokeLinger.Seconds = 16;
            Assert.Equal(4f, SmokeLinger.Factor);   // what 400 % drew
            SmokeLinger.Seconds = 24;
            Assert.Equal(SmokeLinger.PoolMax(2400), SmokeLinger.Pool(2400));
            // a longer setting draws the puffs as 24 s does: no haze after their lives (the rebuilt smoke has its own life)
            foreach (int s in new[] { 60, 300 })
            {
                SmokeLinger.Seconds = s;
                Assert.Equal(6f, SmokeLinger.Factor);
            }
            Assert.False(File.Exists(Path.Combine(Repo(), "game", "Scripts", "Sim", "SmokeHaze.cs")));
            // the pools are made for the longest life: the share in use never passes what was made
            foreach (int s in SmokeLinger.Steps)
            {
                SmokeLinger.Seconds = s;
                Assert.True(SmokeLinger.Pool(3072) <= SmokeLinger.PoolMax(3072));
            }
        }
        finally { SmokeLinger.Seconds = was; }
    }

    /// <summary>Every kind's life scales from the one setting: a damage puff's, a gun's, a rocket trail's, an explosion's, a wreck's.</summary>
    [Fact]
    public void EveryKindsLifeScalesFromTheOneSetting()
    {
        int was = SmokeLinger.Seconds;
        try
        {
            foreach (int s in new[] { 8, 16, 24 })
            {
                SmokeLinger.Seconds = s;
                // a damage puff's longest life (4 s at 100 %) is the setting; a gun's and the others' by the same factor
                Assert.Equal(s, 4f * SmokeLinger.Factor, 3);
                var mg = GunSmoke.For(1, GunSmoke.Level.Heavy)!.Value;
                Assert.Equal(mg.Life * s / 4f, mg.Life * SmokeLinger.Factor, 3);
            }
        }
        finally { SmokeLinger.Seconds = was; }
        static string Src(params string[] p) => File.ReadAllText(Path.Combine([Repo(), .. p]));
        string dmg = Src("game", "Scripts", "Sim", "DamageSmoke.cs");
        Assert.Contains("p.Life = Math.Min(p.Life, 4f) * SmokeLinger.Factor;", dmg);
        Assert.Contains("Life = g.Life * (0.85f + 0.3f * r1) * SmokeLinger.Factor,", dmg);
        Assert.Contains("Life = Life * (0.85f + 0.3f * r3) * linger", Src("game", "Scripts", "Sim", "RocketSmoke.cs"));
        Assert.Contains("(3.5 + GD.Randf()) * (DamageSmoke.Rebuilt ? MathF.Min(SmokeLinger.Factor, 2f) : 1f)", Src("game", "Scripts", "Sim", "ModernFx.cs"));
        Assert.Contains("8.0 * linger", Src("game", "Scripts", "Sim", "WreckFire.cs"));
    }

    /// <summary>The chemical cloud (it marks where the round still harms) and the 1997 look's puffs never take it; nothing of it is in the simulation.</summary>
    [Fact]
    public void The1997LookTheChemicalCloudAndTheSimulationDoNotTakeIt()
    {
        static string Src(params string[] p) => File.ReadAllText(Path.Combine([Repo(), .. p]));
        Assert.DoesNotContain("SmokeLinger", Src("game", "Scripts", "Sim", "ChemClouds.cs"));
        Assert.DoesNotContain("SmokeLinger", Src("game", "Scripts", "Sim", "Contrails.cs"));
        Assert.Contains("float life = modern ? (float)ModernLife : Life1997;", Src("game", "Scripts", "Sim", "DamageSmoke.cs"));
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Repo(), "src"), "*.cs", SearchOption.AllDirectories))
            Assert.DoesNotContain("SmokeLinger", File.ReadAllText(f));
    }

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "I76.sln"))) d = d.Parent;
        return d!.FullName;
    }
}
