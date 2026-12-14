using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>Smoke that stays by its fire, a fire that grows to its height, and a column as wide as its fire.</summary>
[Collection("SmokeTune")]
public class FireSmokeLocalTests
{
    [Fact]
    public void SmokeThinsAwayAsItSpreadsPastItsReach()
    {
        Assert.Equal(14f, SmokeDial.Find("smoke_reach")!.Default);
        const float reach = 14f;
        SmokeRules.ReachHeld = reach;   // (the default, held: other tests move the levers meanwhile)
        try { Reach(reach); } finally { SmokeRules.ReachHeld = 0f; }
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "I76.sln"))) d = d.Parent;
        return d!.FullName;
    }

    private static void Reach(float reach)
    {
        Assert.Equal(1f, SmokeRules.ReachShown(0.3f));
        Assert.Equal(1f, SmokeRules.ReachShown(SmokeRules.ReachFrom * reach));
        Assert.InRange(SmokeRules.ReachShown(0.75f * reach), 0.4f, 0.6f);
        Assert.Equal(0f, SmokeRules.ReachShown(reach));
        Assert.Equal(0f, SmokeRules.ReachShown(3f * reach));
        // a parcel as wide as the reach shows none of its smoke, whatever its age
        var p = new SmokeParcel { Live = true, Mass = 5f, Sh = reach, Sv = 1f, Age = 10f, Life = 300f };
        Assert.Equal(0f, SmokeField.Shown(p));
        p.Sh = 0.4f * reach;
        Assert.Equal(1f, SmokeField.Shown(p));
    }

    [Fact]
    public void AFireGrowsToItsHeightAsItsGasClimbs()
    {
        // nothing through the explosion's first 0.7 s, then 2.5 m/s: a 5 m fire is half grown a second after that and whole after two
        Assert.Equal(1.5f, FireRules.GrowDelay);
        Assert.Equal(5.5f, FireRules.GrowSeconds);
        Assert.Equal(0f, FireRules.Grown(0f));
        Assert.Equal(0f, FireRules.Grown(FireRules.GrowDelay));
        Assert.Equal(0.5f, FireRules.Grown(FireRules.GrowDelay + 0.5f * FireRules.GrowSeconds), 3);
        Assert.InRange(FireRules.Grown(FireRules.GrowDelay + 1f), 0.03f, 0.2f);
        Assert.Equal(1f, FireRules.Grown(FireRules.GrowDelay + FireRules.GrowSeconds));
        Assert.Equal(1f, FireRules.Grown(60f));
        // "reduce the total length of the fire by 15% and the height as well"
        Assert.Equal(1.7f * 0.85f, FireVolume.FlameLength, 3);
        Assert.Contains("length = 0.425f", File.ReadAllText(Path.Combine(RepoRoot(), "game", "Scripts", "Sim", "FireVolume.cs")));
        // never backward
        float last = 0f;
        for (float t = 0f; t < 5f; t += 0.05f) { float g = FireRules.Grown(t); Assert.True(g >= last); last = g; }
    }

    [Fact]
    public void AFiresSmokeLeavesItAsWideAsTheFire()
    {
        var whole = DamageSmoke.WreckOf(0f, 1.3f);
        Assert.Equal(SmokeRules.Wreck.Size, whole.Size);
        Assert.Equal(SmokeRules.Wreck.Burst, whole.Burst);
        // a fire 0.9 m wide: a parcel 0.3 m in scale, its burst smaller by as much; the same smoke in it
        var narrow = DamageSmoke.WreckOf(0.9f, 1.3f);
        Assert.Equal(0.3f, narrow.Size, 3);
        Assert.Equal(whole.Burst * 0.3f / whole.Size, narrow.Burst, 3);
        Assert.Equal(whole.Mass, narrow.Mass);
        // never wider than the source's own
        var wide = DamageSmoke.WreckOf(5f, 1.3f);
        Assert.Equal(whole.Size, wide.Size);
        Assert.Equal(whole.Burst, wide.Burst);
    }
}

/// <summary>For a test of the smoke's rules under the reach: a reach of 200 m (smoke kept as it spreads) on this thread until disposed.</summary>
internal sealed class SmokeUnreached : IDisposable
{
    public SmokeUnreached() => SmokeRules.ReachHeld = 200f;
    public void Dispose() => SmokeRules.ReachHeld = 0f;
}
