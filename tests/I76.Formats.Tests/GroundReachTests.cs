using I76.Formats.Assembly;
using I76.Formats.Vfs;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// Smooth Terrain's gameplay invariant on the maps (<see cref="GroundReach"/>): from the spawns, roads and script paths a car reaches on
/// the drawn ground what it reaches on the original's grid, give or take a sample at the edge. The softened cliffs drew a wall as a ramp:
/// the stock missions' cars reached 20 km² more (S06's and M06's arenas left over their walls, T17's and S05's plateaus, A01's), the
/// Nitro missions' and the community pack's as much again. A map may differ by a few patches on ground within a hair of the slope a car
/// climbs (<see cref="MaxPatch"/>).
/// </summary>
public sealed class GroundReachTests(ITestOutputHelper log)
{
    /// <summary>The largest patch one may reach and the other not, square metres (a 20 m square).</summary>
    private const double MaxPatch = 400;

    private void Check(GameInstall install, string mission)
    {
        var vfs = new AssetVfs(install);
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), install.FindMission(mission) ?? throw new FileNotFoundException(mission));
        var rect = GroundReach.Bounds(w.Terrain);
        var ground = new DrawnGround(TerrainSurface.ForWorld(w), w.Terrain) { MaxPages = 2048 };
        var r = GroundReach.Compare(GroundReach.Original(w.Terrain, rect), GroundReach.Drawn(ground, rect), TerrainSurface.Seeds(w).ToList(), TerrainSurface.Links(w));
        double a = GroundReach.Step * GroundReach.Step;
        string P(IEnumerable<GroundReach.Patch> ps) => string.Join(", ", ps.Take(3).Select(p => $"{p.Area:0} m² at {p.X:0},{p.Z:0}"));
        log.WriteLine($"{mission}: reached {r.Original * a / 1e6:0.000} km² on the original, {r.Drawn * a / 1e6:0.000} drawn; " +
            $"gained {r.Gained * a:0} m² ({P(r.GainedPatches)}), lost {r.Lost * a:0} m² ({P(r.LostPatches)})");
        Assert.True(r.GainedPatches.All(p => p.Area <= MaxPatch), $"{mission}: gained {P(r.GainedPatches)}");
        Assert.True(r.LostPatches.All(p => p.Area <= MaxPatch), $"{mission}: lost {P(r.LostPatches)}");
    }

    /// <summary>The stock missions the softened cliffs let a car leave its ground most (and A01's cliff, M13's canyon and T02's hills).</summary>
    [InstallTheory]
    [InlineData("a01")]
    [InlineData("m02")]
    [InlineData("m06")]
    [InlineData("m13")]
    [InlineData("s05")]
    [InlineData("s06")]
    [InlineData("t02")]
    [InlineData("t05")]
    [InlineData("t07")]
    [InlineData("t11")]
    [InlineData("t15")]
    [InlineData("t17")]
    public void TheStockMissionsReachWhatTheOriginalReaches(string mission) => Check(TestInstall.Install, mission);

    /// <summary>The Nitro missions likewise (the arenas and the race a car left over their walls).</summary>
    [NitroFact]
    public void TheNitroMissionsReachWhatTheOriginalReaches()
    {
        var install = new GameInstall(NitroFactAttribute.Dir!);
        foreach (var m in new[] { "n21", "n52", "n56", "n57", "p10" }) Check(install, m);
    }

    /// <summary>The community pack's maps whose walls the softened cliffs let a car climb most (DM Track III's arena walls, The Plunge's ridge road).</summary>
    [CustomMapsFact]
    public void TheCommunityMapsReachWhatTheOriginalReaches()
    {
        using var s = new ScratchInstall(NitroFactAttribute.Dir!, CustomMapsFactAttribute.Dir!);
        foreach (var m in new[] { "woofden.cbt", "dmtrack3.rac", "bndocks.rac", "sbk.rac", "grumpy.cbt", "tplunge.rac" }) Check(s.Install, m);
    }
}
