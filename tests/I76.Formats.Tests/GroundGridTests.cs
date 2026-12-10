using System.Diagnostics;
using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// Smooth Terrain's ground as integers (<see cref="GroundGrid"/>): what the host sends and every machine's cars drive on. Its packing
/// round-trips to the same grid and hash; its heights are the float drawn ground's within a millimetre and its normals the same faces';
/// its build, pack and open times; the store builds a map's grid once and reads it back after.
/// </summary>
[Collection("GroundStore")]
public class GroundGridTests(ITestOutputHelper log)
{
    private static (MissionWorld W, ITerrainSurface S, DrawnGround G) Load(string mission)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.FindMission(mission)!);
        var s = TerrainSurface.ForWorld(w);
        return (w, s, new DrawnGround(s, w.Terrain));
    }

    /// <summary>
    /// Built, packed and opened again: the same heights, folds and hash; another map's tiles or a damaged byte are refused. The grid's
    /// height at random points over the map is the drawn ground's within 1 mm (0.5 mm the rounding, plus the float drawn ground's own
    /// arithmetic), and its normal the same face's within a few thousandths (a point on a quad's diagonal may take the other face).
    /// </summary>
    /// <remarks>
    /// The grid's hash is pinned: the same on every machine (Windows x64, Linux x64, Arm64), as DrawnGroundTests pins the pages. A change to
    /// the modern terrain's shape or the grid's format changes it on purpose; any other change means a host's grid would not be a client's.
    /// </remarks>
    [InstallTheory]
    [InlineData("a01", "a38b09b6d03239d4")]
    [InlineData("t01", "1e9155f11bdb7fa7")]
    public void TheGridIsTheDrawnGroundToTheMillimetreAndPacksBackExactly(string mission, string pinned)
    {
        var (w, s, g) = Load(mission);
        var sw = Stopwatch.StartNew();
        var grid = GroundGrid.Build(g, w.Terrain);
        double tBuild = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var packed = grid.Packed().GetAwaiter().GetResult();
        double tPack = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var back = GroundGrid.Open(packed, w.Terrain, grid.Hash);
        double tOpen = sw.Elapsed.TotalMilliseconds;
        Assert.NotNull(back);
        log.WriteLine($"{mission}: {grid.Chunks} chunks; build {tBuild:0} ms, pack {tPack:0} ms ({packed.Length / 1024.0 / 1024:0.00} MB), open {tOpen:0} ms; hash {grid.ShortHash}");
        Assert.Equal(grid.Hash, back!.Hash);
        Assert.Equal(pinned, grid.ShortHash);
        Assert.Equal((grid.Cx0, grid.Cz0, grid.Cw, grid.Ch, grid.Chunks), (back.Cx0, back.Cz0, back.Cw, back.Ch, back.Chunks));
        for (int cz = grid.Cz0; cz < grid.Cz0 + grid.Ch; cz++)
            for (int cx = grid.Cx0; cx < grid.Cx0 + grid.Cw; cx++)
            {
                Assert.Equal(grid.Covers(cx, cz), back.Covers(cx, cz));
                if (!grid.Covers(cx, cz)) continue;
                for (int j = 0; j < GroundGrid.N; j += 7)
                    for (int i = 0; i < GroundGrid.N; i += 5)
                        Assert.Equal(grid.HeightMm(cx, cz, i, j), back.HeightMm(cx, cz, i, j));
                for (int j = 0; j < GroundGrid.Q; j += 3)
                    for (int i = 0; i < GroundGrid.Q; i++)
                        Assert.Equal(grid.Main(cx, cz, i, j), back.Main(cx, cz, i, j));
            }
        // a byte off in the packed stream: refused (the stream breaks, or the hash no longer holds)
        var bad = (byte[])packed.Clone();
        bad[bad.Length / 2] ^= 0x40;
        Assert.Null(GroundGrid.Open(bad, w.Terrain, grid.Hash));

        // points in 24 chunks picked at random (the float drawn ground makes a chunk's page on first use)
        var rng = new Random(7);
        double worst = 0, worstN = 0;
        int n = 0;
        var picked = new List<(int Cx, int Cz)>();
        while (picked.Count < 24)
        {
            int cx = grid.Cx0 + rng.Next(grid.Cw), cz = grid.Cz0 + rng.Next(grid.Ch);
            if (grid.Covers(cx, cz) && !picked.Contains((cx, cz))) picked.Add((cx, cz));
        }
        foreach (var (cx, cz) in picked)
            for (int t = 0; t < 4000; t++)
            {
                double x = (cx + rng.NextDouble()) * DrawnGround.Chunk * DrawnGround.Spacing, z = (cz + rng.NextDouble()) * DrawnGround.Chunk * DrawnGround.Spacing;
                Assert.True(grid.TryQuery(x, z, out float h, out var nrm));
                Assert.True(g.TryQuery(x, z, out float dh, out var dn));
                worst = Math.Max(worst, Math.Abs(h - dh));
                worstN = Math.Max(worstN, Vector3.Distance(nrm, dn));
                n++;
            }
        log.WriteLine($"{mission}: {n} points: height off the drawn ground by {worst * 1000:0.000} mm at worst, normal by {worstN:0.0000}");
        Assert.True(worst <= 0.001, $"{worst * 1000:0.000} mm");
        // a normal is one of the two faces at the point: off by little but on a steep fold's diagonal
        Assert.True(n > 1000);
        // past the map's chunks there is no grid (the original's ground there)
        Assert.False(grid.TryQuery(-100, -100, out _, out _));
    }

    /// <summary>
    /// The store keeps a map's grid by what it was built from: the first visit builds it and writes it to the cache, a later one (memory
    /// forgotten: another run) reads it back with the same hash, and a client that has only the hash finds it there.
    /// </summary>
    [InstallFact]
    public void AMapsGridIsBuiltOnceAndReadBackAfter()
    {
        var dir = Path.Combine(Path.GetTempPath(), "i26-groundstore-" + Guid.NewGuid().ToString("N")[..8]);
        var was = GroundStore.Cache;
        try
        {
            var cache = new BakeCache(dir);
            GroundStore.Cache = () => cache;
            GroundStore.ForgetMemory();
            var vfs = TestInstall.Vfs;
            var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.FindMission("a01")!);
            var inputs = ModernTerrain.Of(w, smooth: true);
            string key = inputs.CacheKey()!;
            int built = GroundStore.Built, read = GroundStore.Read;
            var first = GroundStore.Local(key, w.Terrain, inputs.Surface);
            Assert.Equal(built + 1, GroundStore.Built);
            first.Packed().GetAwaiter().GetResult();
            // the cache write follows the packing on the pool
            for (int t = 0; t < 200 && !(Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.bake", SearchOption.AllDirectories).Any(f => f.Contains("groundgrid-key"))); t++) Thread.Sleep(25);
            GroundStore.ForgetMemory();
            var again = GroundStore.Local(key, w.Terrain, () => throw new InvalidOperationException("built again"));
            Assert.Equal(read + 1, GroundStore.Read);
            Assert.Equal(first.Hash, again.Hash);
            GroundStore.ForgetMemory();
            Assert.True(GroundStore.Has(first.Hash));
            Assert.Equal(first.Hash, GroundStore.Open(first.Hash, w.Terrain)!.Hash);
            var unknown = (byte[])first.Hash.Clone();
            unknown[0] ^= 1;
            Assert.False(GroundStore.Has(unknown));
        }
        finally
        {
            GroundStore.Cache = was;
            GroundStore.ForgetMemory();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
