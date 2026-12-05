using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using I76.Sim.Terrain;
using I76.Sim.Trip;
using Xunit;
using Xunit.Abstractions;

namespace I76.Sim.Tests;

/// <summary>
/// The Craterizer (the port's cut dropper, docs/deviations.md): its definition made from the Landmines', the craters it leaves in
/// every ground query, and the Hidden Weapons &amp; Cars rule that offers it.
/// </summary>
public class CraterizerTests(ITestOutputHelper output)
{
    private static string? Dir(string env) => Environment.GetEnvironmentVariable(env) is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    [Fact]
    public void ACratersBowlIsDeepestInTheMiddleWithARimAndNothingPastItsFoot()
    {
        var c = new Craters();
        c.Add(100, 200, 5, 1.5f, 0.3f);
        Assert.Equal(-1.5f, c.Height(100, 200), 4);
        Assert.Equal(0.3f, c.Height(105, 200), 4);                     // the lip: the rim's top
        Assert.Equal(0f, c.Height(100, 200 + 5 * Craters.Outer), 4);   // the rim's foot
        Assert.Equal(0f, c.Height(130, 200));
        Assert.False(c.Offset(130, 200, out _, out _, out _));
        // deeper toward the middle all the way, rising past the lip and falling to nothing
        float prev = c.Height(100, 200);
        for (float r = 0.25f; r <= 5; r += 0.25f) { float h = c.Height(100 + r, 200); Assert.True(h > prev, $"{r}: {h} after {prev}"); prev = h; }
        for (float r = 5.25f; r < 7.5f; r += 0.25f) { float h = c.Height(100 + r, 200); Assert.True(h < prev, $"{r}: {h} after {prev}"); prev = h; }
    }

    [Fact]
    public void TheSlopeIsTheHeightsDerivative()
    {
        var c = new Craters();
        c.Add(0, 0, 5.5f, 1.5f, 0.35f);
        foreach (var (x, z) in new[] { (1.0, 2.0), (-3.0, 1.5), (4.9, 0.3), (6.5, -1.0), (2.0, -7.0) })
        {
            Assert.True(c.Offset(x, z, out _, out float gx, out float gz));
            const double e = 1e-3;
            float nx = (c.Height(x + e, z) - c.Height(x - e, z)) / (float)(2 * e), nz = (c.Height(x, z + e) - c.Height(x, z - e)) / (float)(2 * e);
            Assert.True(MathF.Abs(nx - gx) < 2e-2f && MathF.Abs(nz - gz) < 2e-2f, $"({x}, {z}): slope {gx}, {gz} against {nx}, {nz}");
        }
    }

    [Fact]
    public void OverlappingCratersAddUpToALimit()
    {
        var c = new Craters();
        c.Add(0, 0, 5, 1.5f, 0.3f);
        c.Add(0, 0, 5, 1.5f, 0.3f);
        Assert.Equal(Craters.Lowest, c.Height(0, 0));
        Assert.True(c.Offset(0, 0, out _, out float gx, out float gz) && gx == 0 && gz == 0);
        // one beside another: the second's rim inside the first's bowl fills it in part, no step anywhere
        var d = new Craters();
        d.Add(0, 0, 5, 1.5f, 0.3f);
        d.Add(6, 0, 5, 1.5f, 0.3f);
        float prev = d.Height(-8, 0);
        for (float x = -8; x <= 14; x += 0.05f)
        {
            float h = d.Height(x, 0);
            Assert.True(MathF.Abs(h - prev) < 0.06f, $"{x}: {h} after {prev}");
            prev = h;
        }
    }

    [Fact]
    public void PastTheCapTheOldestCraterGoes()
    {
        var c = new Craters();
        for (int i = 0; i < Craters.Max + 3; i++) c.Add(i * 100, 0, 5, 1.5f, 0.3f);
        Assert.Equal(Craters.Max, c.Count);
        Assert.Equal(Craters.Max + 3, c.Made);
        Assert.Equal(0f, c.Height(0, 0));                       // the first three gave way
        Assert.Equal(-1.5f, c.Height(300, 0), 4);
        Assert.Equal(4, c.Stamps[0].Serial);
    }

    /// <summary>The ground a car stands on: the heightfield with the craters on it, height and normal (Query, BareHeight and BareNormal alike).</summary>
    [Fact]
    public void TheGroundsQueriesCarryTheCraters()
    {
        if (Dir("I76_INSTALL") is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), new GameInstall(dir).Resolve("miss16", "m01.msn")!);
        var g = new TerrainGround(w.Terrain, new Surface[8]);
        double x = 2500.3, z = 2600.7;
        var (h0, n0) = g.Query(x, 0, z);
        float far = g.Height(x + 40, z);
        g.Craters.Add((float)x, (float)z, 5.5f, 1.5f, 0.35f);
        var (h1, n1) = g.Query(x, 0, z);
        Assert.Equal(h0 - 1.5f, h1, 3);
        Assert.Equal(h1, g.BareHeight(x, z));
        Assert.Equal(far, g.Height(x + 40, z));                // nothing changes off the crater
        // on the bowl's side the normal leans toward the middle
        var side = g.Query(x + 3, 0, z).Normal;
        var plain = new TerrainGround(w.Terrain, new Surface[8]).Normal(x + 3, z);
        Assert.True(side.X < plain.X - 0.2f, $"{side} against {plain}");
        Assert.Equal(g.BareNormal(x + 3, z), side);
        Assert.Equal(g.OriginalHeight(x, z), h0, 3);           // the roads' heights leave it out
        output.WriteLine($"ground {h0:0.00} -> {h1:0.00}, normal {n0} -> {n1}, side {side}");
    }

    [Fact]
    public void TheCraterizerIsMadeFromTheLandminesAndOfferedOnlyWithHiddenContent()
    {
        foreach (var dir in new[] { Dir("I76_INSTALL"), Dir("I76_NITRO_INSTALL") })
        {
            if (dir is null) continue;
            var vfs = new AssetVfs(new GameInstall(dir));
            bool nitro = vfs.Install.IsNitro;
            Assert.Contains(CutParts.CraterizerFile, vfs.Names);
            var g = GizmoDef.Read(CutParts.CraterizerFile, vfs.Read(CutParts.CraterizerFile))!;
            var mine = GizmoDef.Read("glandmin.gdf", vfs.Read("glandmin.gdf"))!;
            output.WriteLine($"{(nitro ? "nitro" : "base")}: landmines dmg {mine.Damage} hp {mine.HitPoints} mass {mine.Mass} life {mine.Life} rate {mine.Rate} delay {mine.Delay} ammo {mine.Ammo} kind {mine.Kind:x} fire {mine.FireSound} impacts {string.Join(",", mine.Ordnance!.ImpactXdf)} / {string.Join(",", mine.Ordnance.ImpactWav)}");
            Assert.Equal(("Craterizer", 6u, 7u, 0x13u, 0x13u), (g.Name, g.Class, g.Tier, g.Kind, g.Ordnance!.Kind));
            Assert.Equal((CutParts.CraterizerDamage, CutParts.CraterizerAmmo, CutParts.CraterizerFuse), (g.Damage, g.Ammo, g.Life));
            Assert.Equal(("3craterizer_on", "3craterizer_off"), (g.PlateOn, g.PlateOff));
            Assert.Equal(mine.FireSound, g.FireSound);
            var part = PartsDatabase.Build(vfs).ByStem(CutParts.CraterizerFile)!;
            Assert.Equal((8, "drp07", 6, 7), (part.Type, part.Code, part.Class, part.Tier));
            Assert.Equal((6, 7), WeaponRestrictions.KeyOf(vfs, CutParts.CraterizerFile));
            Assert.True(HiddenContent.ShellHides("gcrater", nitro));
            Assert.False(HiddenContent.Offered("gcrater", nitro, natk: true, hidden: false));
            Assert.True(HiddenContent.Offered("gcrater", nitro, natk: false, hidden: true));
            // the server: refused with the setting off, let in with it on
            var offered = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vpbug" };
            Assert.Contains("Hidden Weapons", HiddenContent.Check(vfs, offered, nitro, false, "vpbug", ["gcrater.gdf"]));
            Assert.Null(HiddenContent.Check(vfs, offered, nitro, true, "vpbug", ["gcrater.gdf"]));
        }
    }
}
