using System.Numerics;
using I76.Formats.Assembly;
using Xunit;

namespace I76.Formats.Tests;

/// <summary>
/// Smooth Terrain decides which surface the modern look draws (<see cref="ModernTerrain"/>, by <see cref="MissionWorld.SmoothTerrain"/>):
/// on, the smoothed one, each quad folding along its own diagonal; off (the default), the classic one, every quad along
/// (i+1, j)–(i, j+1) at every level, and cached apart from the other.
/// </summary>
public class ModernTerrainTests
{
    /// <summary>A surface of a canyon wall stepping a sample a row (TerrainSplit folds it along the main diagonal), folding or not.</summary>
    private sealed class Wall(bool folds) : ITerrainSurface
    {
        public bool Folds => folds;
        public double Bilinear(double fx, double fz) => fz >= fx ? 62 : 47;
        public Vector3 Point(double fx, double fz, out double shadeY) { shadeY = Bilinear(fx, fz); return new((float)(fx * 5), (float)shadeY, (float)(fz * 5)); }
        public Vector3 BroadNormal(double fx, double fz) => Vector3.UnitY;
        public bool Open(int sx, int sz) => true;
        public (float Min, float Max) HeightRange(int sx, int sz, int size) => (47, 62);
    }

    [Fact]
    public void TheClassicSurfaceFoldsEveryQuadAlongOneDiagonal()
    {
        Assert.NotEqual(0, TerrainSplit.Plan(new Wall(true), 0, 0));   // the smoothed surface's fold follows the wall
        Assert.Equal(0, TerrainSplit.Plan(new Wall(false), 0, 0));
        var classic = new TerrainSplit.Window(new Wall(false), -32, -32, 64);
        for (int level = 0; level < 5; level++)
        {
            int q = 64 * 4 >> level;
            for (int j = 0; j < q; j++)
                for (int i = 0; i < q; i++)
                    Assert.False(classic.Main(level, i, j));
        }
        Assert.True(new TerrainSplit.Window(new Wall(true), -32, -32, 64).Main(2, 32, 32));
    }

    [InstallFact]
    public void TheWorldsRulePicksTheSurface()
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", "a01.msn")!);
        Assert.False(w.SmoothTerrain);   // off unless the game says otherwise
        var classic = ModernTerrain.Of(w);
        Assert.False(classic.Smooth);
        Assert.IsType<ClassicTerrainSurface>(classic.Make());
        Assert.False(classic.Make().Folds);
        w.SmoothTerrain = true;
        var smooth = ModernTerrain.Of(w);
        Assert.True(smooth.Smooth);
        var made = smooth.Make();
        Assert.IsType<TerrainSurface>(made);
        Assert.True(made.Folds);
        // each kind is cached apart, and comes back from its own blobs as the same kind
        Assert.NotEqual(classic.CacheKey(), smooth.CacheKey());
        Assert.IsType<ClassicTerrainSurface>(classic.FromBlobs(classic.Make().ToBlobs()));
        Assert.IsType<TerrainSurface>(smooth.FromBlobs(made.ToBlobs()));
        Assert.Null(classic.FromBlobs(made.ToBlobs()));
        // a map too big to hold at once: blocks of the kind
        Assert.False(new BlockedSurface(w.Terrain, smooth: false).Folds);
        Assert.True(new BlockedSurface(w.Terrain).Folds);
    }
}
