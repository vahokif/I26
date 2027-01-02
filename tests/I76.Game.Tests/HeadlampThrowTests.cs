using I76.Game.Shell;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Graphic Detail's Headlamp Throw ([port] headlamp_throw, HeadlampThrow): how far down the road the modern look's headlamps reach.
/// Normal (75), the default, is the beam before the row (110 m range, 0.6 fall-off); Long (100) reaches about a third further by a
/// longer range and a flatter fall-off, its energy set so the near road keeps its light.
/// </summary>
public class HeadlampThrowTests
{
    private static Dictionary<string, string> Cfg(ShellSettings s)
    {
        var keys = new Dictionary<string, string>();
        s.WriteHeadlampThrow((k, v) => keys[k] = v.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return keys;
    }

    [Fact]
    public void TheKeyRoundTripsThroughShellCfgAndOnlyWhenNotTheDefault()
    {
        Assert.Equal(HeadlampThrow.NormalPercent, HeadlampThrow.Default);
        Assert.Equal(75, new ShellSettings().HeadlampThrow);
        Assert.Empty(Cfg(new ShellSettings()));
        var text = Cfg(new ShellSettings { HeadlampThrow = 100 });
        Assert.Equal(new Dictionary<string, string> { ["headlamp_throw"] = "100" }, text);
        var back = new ShellSettings();
        back.ReadHeadlampThrow(k => text.GetValueOrDefault(k));
        Assert.Equal(100, back.HeadlampThrow);
        // absent or not a number: the default; out of range: the end
        Assert.Equal(75, HeadlampThrow.Parse(null));
        Assert.Equal(75, HeadlampThrow.Parse("far"));
        Assert.Equal(HeadlampThrow.Max, HeadlampThrow.Parse("999"));
        Assert.Equal(HeadlampThrow.Min, HeadlampThrow.Parse("0"));
    }

    [Fact]
    public void TheRowsStepsAreNamedAndNormalIsTheDefault()
    {
        Assert.Equal(HeadlampThrow.Steps.Length, HeadlampThrow.Names.Length);
        Assert.Equal("Normal", HeadlampThrow.Names[HeadlampThrow.Index(HeadlampThrow.Default)]);
        Assert.Equal("Normal", HeadlampThrow.Names[HeadlampThrow.Index(new ShellSettings().HeadlampThrow)]);
        Assert.Equal(HeadlampThrow.Min, HeadlampThrow.Steps[0]);
        Assert.Equal(HeadlampThrow.Max, HeadlampThrow.Steps[^1]);
        // a file's word between two steps shows as the nearer
        Assert.Equal("Long", HeadlampThrow.Names[HeadlampThrow.Index(104)]);
        Assert.Equal("Short", HeadlampThrow.Names[HeadlampThrow.Index(10)]);
    }

    [Fact]
    public void WhatFollowsTheLampsReachIsWhereItWasAtNormal()
    {
        // the plants' fade and the tumbleweeds' range read the visible reach: at Normal the one the fixed beam gave
        float before = I76.Game.World.VegLevels.VisibleReach(HeadlampThrow.NormalRange, HeadlampThrow.NormalAttenuation);
        Assert.Equal(before, HeadlampThrow.VisibleReach(HeadlampThrow.NormalPercent));
        Assert.InRange(before, 85f, 95f);
        Assert.True(HeadlampThrow.VisibleReach(100) > before + 25f);
        Assert.Equal(CarNode.HeadRange, HeadlampThrow.Range(HeadlampThrow.NormalPercent));
        Assert.Equal(CarNode.HeadAttenuation, HeadlampThrow.Attenuation(HeadlampThrow.NormalPercent));
        Assert.Equal(1f, HeadlampThrow.EnergyScale(HeadlampThrow.NormalPercent));
    }

    [Fact]
    public void NormalGivesTheBeamBeforeTheRow()
    {
        Assert.Equal(110f, HeadlampThrow.Range(HeadlampThrow.NormalPercent), 4);
        Assert.Equal(0.6f, HeadlampThrow.Attenuation(HeadlampThrow.NormalPercent), 5);
        Assert.Equal(1f, HeadlampThrow.EnergyScale(HeadlampThrow.NormalPercent), 5);
    }

    [Fact]
    public void TheRangeFollowsTheThrow()
    {
        // in proportion: Long's range a third over Normal's
        Assert.Equal(110f * 100 / 75, HeadlampThrow.Range(100), 3);
        Assert.Equal(110f * 150 / 75, HeadlampThrow.Range(150), 3);
        // clamped as the file's word is
        Assert.Equal(HeadlampThrow.Range(HeadlampThrow.Max), HeadlampThrow.Range(999), 4);
        // a longer throw falls off flatter, never brighter at the near reference
        for (int p = HeadlampThrow.Min; p < HeadlampThrow.Max; p += 5)
        {
            Assert.True(HeadlampThrow.Attenuation(p + 5) <= HeadlampThrow.Attenuation(p));
            Assert.True(HeadlampThrow.Range(p + 5) > HeadlampThrow.Range(p));
        }
    }

    /// <summary>The distance down a flat road where one lamp's light falls to <paramref name="share"/> of its light 8 m ahead.</summary>
    private static float Reach(int percent, float share)
    {
        float at8 = HeadlampThrow.RoadLight(HeadlampThrow.NormalPercent, 8f) * share, x = 8f;
        while (HeadlampThrow.RoadLight(percent, x) > at8 && x < 400f) x += 0.1f;
        return x;
    }

    [Theory]
    [InlineData(90, 1.20f)]
    [InlineData(100, 1.35f)]
    [InlineData(110, 1.50f)]
    public void TheReachDownTheRoadGrowsWithTheThrowWhateverTheThreshold(int percent, float factor)
    {
        // the road's lit length (to a twentieth, a fiftieth, a hundredth or a two-hundredth of the light 8 m ahead) grows by the
        // throw's share over Normal's, to a few percent: a longer, flatter fall-off, not a brighter beam
        foreach (float share in new[] { 0.05f, 0.02f, 0.01f, 0.005f })
            Assert.InRange(Reach(percent, share) / Reach(HeadlampThrow.NormalPercent, share), factor - 0.04f, factor + 0.04f);
    }

    [Fact]
    public void TheNearRoadAndTheHoodDoNotBrighten()
    {
        // the near road (8 m) takes the same light at every throw, the road nearer the car no more than before
        foreach (int p in new[] { 75, 90, 100, 110, 150 })
        {
            Assert.Equal(HeadlampThrow.RoadLight(75, 8f), HeadlampThrow.RoadLight(p, 8f), 0.01f * HeadlampThrow.RoadLight(75, 8f));
            for (float x = 0.5f; x < 8f; x += 0.5f)
                Assert.True(HeadlampThrow.RoadLight(p, x) <= HeadlampThrow.RoadLight(75, x) * 1.001f, $"{p} at {x} m");
        }
        // and the energy is never raised to reach further
        Assert.True(HeadlampThrow.EnergyScale(100) < 1f);
    }

    [Fact]
    public void EveryCarsLampsTakeIt()
    {
        string car = File.ReadAllText(Path.Combine(Repo(), "game", "Scripts", "Sim", "CarNode.cs"));
        // made with the range and fall-off in force, re-applied live on a change, for the player's lamps and every other car's alike
        Assert.Contains("SpotRange = HeadlampThrow.Range(HeadlampThrow.Current),", car);
        Assert.Contains("l.SpotRange = HeadlampThrow.Range(throwNow);", car);
        Assert.Contains("HeadlampThrow.EnergyScale(throwNow)", car);
    }

    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "game", "Scripts", "Sim", "CarNode.cs"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
