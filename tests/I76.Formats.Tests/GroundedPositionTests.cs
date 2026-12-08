using I76.Formats.Assembly;
using I76.Formats.Mission;
using Xunit;

namespace I76.Formats.Tests;

public class GroundedPositionTests
{
    /// <summary>
    /// Grounding a placement takes only its y from the ground: x and z are the map's. .NET 8's ARM64 code lost z here (Apple
    /// silicon: every structure, ramp and building drawn and collided at z 0, out of sight) when the position was kept in a
    /// vector register across the height's call. On ARM64 the method tiers up within these few hundred calls; ReadyToRun or
    /// DOTNET_TieredCompilation=0 compile it as the release does from the first.
    /// </summary>
    [InstallFact]
    public void GroundingKeepsXAndZ()
    {
        var vfs = TestInstall.Vfs;
        var asm = new ModelAssembler(vfs);
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(TestInstall.Install.MissionDir!)
                     .Where(x => x.EndsWith(".msn", StringComparison.OrdinalIgnoreCase) && MapFileSet.IsStockMission(x)).Order().Take(8))
        {
            var w = new MissionWorld(vfs, asm, f);
            foreach (var p in w.Placements)
            {
                var g = w.GroundedPosition(p);
                Assert.Equal(p.Object.Position.X, g.X);
                Assert.Equal(p.Object.Position.Z, g.Z);
                n++;
            }
        }
        Assert.True(n > 200, $"{n} placements");
    }
}
