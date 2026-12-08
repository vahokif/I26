using System.Numerics;
using I76.Formats.Assembly;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// What the terrain's faster paths must give: the same bits as the plain ones. The surface's arrays (the reach repair's included), the
/// broad normals a mesh reads over a grid, the reach comparison's bands, and the drawn pages read back from disk.
/// </summary>
public class TerrainSpeedupTests(ITestOutputHelper log)
{
    private static MissionWorld World(string mission) =>
        new(TestInstall.Vfs, new ModelAssembler(TestInstall.Vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);

    private static string Sha(IEnumerable<byte[]> parts)
    {
        using var s = System.Security.Cryptography.SHA256.Create();
        foreach (var p in parts) s.TransformBlock(p, 0, p.Length, null, 0);
        s.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(s.Hash!)[..16];
    }

    /// <summary>
    /// The smoothed surface's arrays as built, the reach repair's keep among them, pinned before the build was made faster (T01 and M13
    /// both repair a way in; their keep reaches past the spawns' pages). A change to the surface's shape changes these on purpose.
    /// </summary>
    [InstallTheory]
    [InlineData("t01", "474D2C2354C1ECCC")]
    [InlineData("m13", "546D5AA48E8089D2")]
    public void TheSurfacesArraysAreAsPinned(string mission, string pinned)
    {
        var surf = (TerrainSurface)ModernTerrain.Of(World(mission), smooth: true).Make();
        log.WriteLine($"{mission}: {surf.BuildReport}");
        Assert.Equal(pinned, Sha(surf.ToBlobs().Select(b => b.Data)));
    }

    /// <summary>A mesh's broad normals over its grid are BroadNormal's at each vertex, at every level's stride, on either surface.</summary>
    [InstallTheory]
    [InlineData("a01", true)]
    [InlineData("a01", false)]
    [InlineData("m13", true)]
    public void BroadNormalsOverAGridAreBroadNormalsAtEachPoint(string mission, bool smooth)
    {
        var w = World(mission);
        var surf = ModernTerrain.Of(w, smooth).Make();
        var at = TerrainSurface.Spawns(w)[0];
        int x0 = (int)Math.Floor(at.X / 32) * 32 - 32, z0 = (int)Math.Floor(at.Y / 32) * 32;
        foreach (double stride in new[] { 0.25, 0.5, 1, 2 })
        {
            int n = (int)(32 / stride) + 1;
            var grid = surf.BroadNormals(x0, z0, stride, n);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    var e = surf.BroadNormal(x0 + i * stride, z0 + j * stride);
                    var g = grid[j * n + i];
                    Assert.True(Bits(e) == Bits(g), $"stride {stride} at {i},{j}: {e} against {g}");
                }
        }
        static (int, int, int) Bits(Vector3 v) => (BitConverter.SingleToInt32Bits(v.X), BitConverter.SingleToInt32Bits(v.Y), BitConverter.SingleToInt32Bits(v.Z));
    }

    /// <summary>Beyond (worked out in bands of rows) marks the quads one pass of Distance over the whole grid does: random blobs and specks.</summary>
    [Fact]
    public void BeyondInBandsIsBeyondOverTheWholeGrid()
    {
        var rng = new Random(76);
        foreach (var (w, h) in new[] { (37, 300), (200, 129), (5, 1000), (300, 64) })
        {
            var mine = new bool[w * h];
            var other = new bool[w * h];
            for (int k = 0; k < w * h; k++) { mine[k] = rng.NextDouble() < 0.6; other[k] = rng.NextDouble() < 0.002; }
            // a few blobs of the other, so distances up to and past the tolerance occur
            for (int b = 0; b < 6; b++)
            {
                int cx = rng.Next(w), cz = rng.Next(h), r = rng.Next(1, 9);
                for (int z = Math.Max(0, cz - r); z < Math.Min(h, cz + r); z++)
                    for (int x = Math.Max(0, cx - r); x < Math.Min(w, cx + r); x++) other[z * w + x] = true;
            }
            var d = GroundReach.Distance(other, w, h);
            var banded = GroundReach.Beyond(mine, other, w, h);
            for (int k = 0; k < w * h; k++) Assert.Equal(mine[k] && d[k] > GroundReach.Tolerance + 1e-3f, banded[k]);
        }
    }

    /// <summary>A finest page kept on disk and read back is the page made, to the bit: points, shading heights, folds and how far they moved.</summary>
    [InstallTheory]
    [InlineData("m13")]
    [InlineData("a01")]
    public void APageReadBackIsThePageMade(string mission)
    {
        var w = World(mission);
        var made = ModernTerrain.Of(w, smooth: true);
        var surf = made.Make();
        string dir = Path.Combine(Path.GetTempPath(), "i26-pages-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var cache = new BakeCache(dir);
            var g = new DrawnGround(surf, w.Terrain) { Store = new DrawnPageStore(cache, made.CacheKey()!, TerrainSurface.ShapeKey) };
            var at = TerrainSurface.Spawns(w)[0];
            var chunks = new[] { ((int)(at.X / 32), (int)(at.Y / 32)), ((int)(at.X / 32) + 1, (int)(at.Y / 32)) };
            var pages = chunks.Select(c => g.Build(c.Item1, c.Item2, 0)).ToList();
            // written in the background: wait for both files
            for (int t = 0; t < 500 && (!Directory.Exists(Path.Combine(dir, "pages")) || Directory.GetFiles(Path.Combine(dir, "pages"), "*.bake").Length < pages.Count); t++) Thread.Sleep(20);
            var store = new DrawnPageStore(cache, made.CacheKey()!, TerrainSurface.ShapeKey);
            for (int i = 0; i < pages.Count; i++)
            {
                var back = store.Load(chunks[i].Item1, chunks[i].Item2);
                Assert.NotNull(back);
                var a = pages[i];
                Assert.Equal(a.V.Select(v => (BitConverter.SingleToInt32Bits(v.X), BitConverter.SingleToInt32Bits(v.Y), BitConverter.SingleToInt32Bits(v.Z))),
                    back!.V.Select(v => (BitConverter.SingleToInt32Bits(v.X), BitConverter.SingleToInt32Bits(v.Y), BitConverter.SingleToInt32Bits(v.Z))));
                Assert.Equal(a.Shade!.Select(BitConverter.SingleToInt32Bits), back.Shade!.Select(BitConverter.SingleToInt32Bits));
                Assert.Equal(a.Main, back.Main);
                Assert.Equal(a.Moved, back.Moved);
                Assert.Equal(a.BlockMoved, back.BlockMoved);
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
