using I76.Game.Shell;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// [port] gun_smoke (GunSmoke, Graphic Detail's Gun Smoke): the modern look's smoke from firing guns. Heavy (the most) by default; one puff
/// for every round fired, from the shot event that plays its sound; whiter and thinner than damage smoke, living as long as Smoke Linger
/// says (fading out with its life within 24 s, hanging on as a slowly spreading haze past it); nothing for weapons that are not guns.
/// Without the engine; the sources are checked to use the rules.
/// </summary>
[Collection("OriginalBehavior")]   // SmokeLinger.Seconds is a static the settings tests set too
public class GunSmokeTests
{
    private static string Src(params string[] p)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine([dir, "game", "Scripts", .. p]))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!, "game", "Scripts", .. p]));
    }

    [Fact]
    public void EachGunHasItsAmountAndNothingElseSmokes()
    {
        foreach (var lv in new[] { GunSmoke.Level.Light, GunSmoke.Level.Heavy })
        {
            var mg = GunSmoke.For(1, lv)!.Value; var cannon = GunSmoke.For(6, lv)!.Value; var hand = GunSmoke.For(0x12, lv)!.Value;
            // a cannon's puff larger and denser than a machine gun's wisp, the handgun's least
            Assert.True(cannon.Final > mg.Final && cannon.Dens > mg.Dens && hand.Final <= mg.Final);
            // thinner than a damage puff (white band 0.3 x 1.4 at its thinnest); its life at 100 % short, Smoke Linger stretching it
            foreach (var p in new[] { mg, cannon, hand })
            {
                Assert.InRange(p.Life, 1f, 2.5f);
                Assert.True(p.Dens < 0.5f && p.Start < p.Final);
            }
            // rockets, mortars, missiles, droppers, flame: none (their trails are their smoke)
            foreach (uint k in new uint[] { 2, 3, 4, 5, 7, 8, 0x14, 0x16, 9, 10, 0 })
                Assert.Null(GunSmoke.For(k, lv));
        }
        Assert.Null(GunSmoke.For(1, GunSmoke.Level.Off));
        // heavy is more of it
        Assert.True(GunSmoke.For(1, GunSmoke.Level.Heavy)!.Value.Dens > GunSmoke.For(1, GunSmoke.Level.Light)!.Value.Dens);
    }

    /// <summary>One puff for every round: the shot event's rounds (a tick's batched machine-gun rounds are one event), none skipped by a rate limit.</summary>
    [Fact]
    public void OnePuffForEveryRoundFromTheShotEvent()
    {
        string cv = Src("Sim", "CombatView.cs");
        // from the ShotFired that plays the gun's sound, a puff for each of its rounds, spaced by the gun's interval
        int shot = cv.IndexOf("case ShotFired s:", StringComparison.Ordinal);
        Assert.True(shot > 0 && cv.IndexOf("GunSound(s);", shot, StringComparison.Ordinal) > shot);
        Assert.True(cv.IndexOf("GunPuff(s, gp, RoundsOf(s));", shot, StringComparison.Ordinal) > shot);
        Assert.Contains("for (int k = 0; k < rounds; k++)", cv);
        Assert.Contains("return Math.Max(1, pick.Count);", cv);
        // no rate limit on the puffs any more, and no shot's puff dropped for want of a slot
        Assert.DoesNotContain("_lastGunPuff", cv);
        string dmg = Src("Sim", "DamageSmoke.cs");
        Assert.Contains("ref var p = ref s._mp[s.Slot(SmokeLinger.Pool(CapBase))];", dmg);
    }

    [Fact]
    public void APuffGrowsLivesAsLongAsSmokeLingerAndIsLeftBehind()
    {
        var mg = GunSmoke.For(1, GunSmoke.Level.Light)!.Value;
        float end = mg.Final / SmokeFade.Grow, prev = 0f;
        for (int i = 0; i <= 100; i++)
        {
            float lf = i / 100f, size = SmokeFade.Size(mg.Start, end, lf);
            Assert.True(size >= prev - 1e-5f);
            prev = size;
        }
        Assert.Equal(mg.Final, prev, 3);
        Assert.Equal(0f, mg.Dens * SmokeFade.Out(1f));
        // half the car's speed and a push down the barrel; the air takes the push off (most of it within half a second)
        var v = GunSmoke.Start(new System.Numerics.Vector3(0, 0, 30), new System.Numerics.Vector3(0, 0, 2));
        Assert.Equal(15f + GunSmoke.Push, v.Z, 3);
        Assert.True(MathF.Exp(-GunSmoke.Drag * 0.5f) < 0.3f);
        // its life is Smoke Linger's (the same factor as every puff), and it fades out with it
        string dmg = Src("Sim", "DamageSmoke.cs");
        Assert.Contains("Life = g.Life * (0.85f + 0.3f * r1) * SmokeLinger.Factor,", dmg);
        Assert.Contains("return (lf, SmokeFade.Size(p.Start, p.End, lf), p.Dens * SmokeFade.Out(lf));", dmg);
        Assert.Contains("if ((p.Age += (float)dt) >= p.Life) { p.Live = false; continue; }", dmg);
        Assert.DoesNotContain("p.Brief) { p.Live = false", dmg);
    }

}
