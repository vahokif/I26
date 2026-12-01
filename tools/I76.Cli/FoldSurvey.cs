using System.Globalization;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Vfs;

namespace I76.Cli;

/// <summary>
/// i76 terrainfolds [MISSION...] [--maps]: Smooth Terrain's drawn ground folded over itself. Every triangle of the finest level of detail
/// (1.25 m, each quad split along TerrainSplit's diagonal) on every chunk the map has: how many turn over in plan (their corners moved by
/// the relief so far sideways that the triangle faces the other way, or has no area), the 20 m blocks with the most, and the furthest any
/// point moved in plan. Every mission of the install with none named; --maps once per terrain (the first mission on each .ter). --ppm
/// OUT.ppm draws the (last) map's samples with the blocks that fold in red.
/// </summary>
public static class FoldSurvey
{
    public static int Run(GameInstall install, List<string> argv)
    {
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        bool perMap = argv.Remove("--maps");
        int pi = argv.IndexOf("--ppm");
        string? ppm = pi > 0 ? argv[pi + 1] : null;
        if (pi > 0) argv.RemoveRange(pi, 2);
        var names = argv.Skip(1).Where(a => !a.StartsWith("--")).ToList();
        var files = names.Count > 0 ? names.Select(n => install.FindMission(n) ?? throw new FileNotFoundException(n)).ToList()
            : new[] { install.MissionDir, install.AddonDir }.Where(d => d is not null).Select(d => d!).Distinct()
                .SelectMany(d => Directory.EnumerateFiles(d).Where(GameInstall.IsMissionFile).Order()).ToList();
        var maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long all = 0, allTris = 0;
        foreach (var f in files)
        {
            MissionWorld w;
            try { w = new MissionWorld(vfs, asm, f); }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f)}: {ex.Message}"); continue; }
            string ter = (w.Mission.TerrainName() ?? Path.GetFileName(f)).Trim('\0', ' ');
            if (perMap && !maps.Add(ter)) continue;
            var surf = ModernTerrain.Of(w, smooth: true).Surface();
            var ground = new DrawnGround(surf, w.Terrain) { MaxPages = 4 };
            var (folds, tris, blocks, moved) = Count(ground, surf);
            all += folds; allTris += tris;
            if (ppm is not null) Picture(w, blocks, ppm);
            // the worst blocks: their folds, where (the block's middle, metres) and the samples' height range about them (metres)
            string Span((int X, int Z) k)
            {
                double lo = double.MaxValue, hi = double.MinValue;
                for (int sz = k.Z * 4 - 1; sz <= k.Z * 4 + 5; sz++)
                    for (int sx = k.X * 4 - 1; sx <= k.X * 4 + 5; sx++) { double h = w.RawHeightAtSample(sx, sz) * MissionWorld.HeightScale; lo = Math.Min(lo, h); hi = Math.Max(hi, h); }
                return (hi - lo).ToString("0", CultureInfo.InvariantCulture);
            }
            var worst = string.Join("  ", blocks.OrderByDescending(b => b.Value).Take(4).Select(b => $"{b.Value}@{b.Key.X * 20 + 10},{b.Key.Z * 20 + 10}/{Span(b.Key)}m"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(f),-14} {ter,-14} {tris,9} triangles  moved {moved,5:0.00} m  folded {folds,6}  {worst}"));
        }
        Console.WriteLine($"all: {all} folded of {allTris}");
        return 0;
    }

    /// <summary>--ppm OUT: the map's samples as grey (black low, white high), a pixel each, and every 20 m block with folds red (brighter the more).</summary>
    private static void Picture(MissionWorld w, Dictionary<(int X, int Z), int> blocks, string path)
    {
        var (r0, r1, c0, c1) = w.Terrain.Bounds();
        if (r1 < r0) return;
        int x0 = c0 * TerrainTiles.Tile, z0 = r0 * TerrainTiles.Tile, wd = (c1 - c0 + 1) * TerrainTiles.Tile, ht = (r1 - r0 + 1) * TerrainTiles.Tile;
        int hi = 1;
        for (int z = 0; z < ht; z++) for (int x = 0; x < wd; x++) hi = Math.Max(hi, w.RawHeightAtSample(x0 + x, z0 + z));
        using var o = File.Create(path);
        o.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {wd} {ht} 255\n"));
        var row = new byte[wd * 3];
        for (int z = 0; z < ht; z++)
        {
            for (int x = 0; x < wd; x++)
            {
                byte g = (byte)(w.RawHeightAtSample(x0 + x, z0 + z) * 255 / hi);
                int f = blocks.GetValueOrDefault(((x0 + x) / 4, (z0 + z) / 4));
                row[x * 3] = f > 0 ? (byte)Math.Min(255, 128 + f * 8) : g; row[x * 3 + 1] = f > 0 ? (byte)0 : g; row[x * 3 + 2] = f > 0 ? (byte)0 : g;
            }
            o.Write(row);
        }
        Console.WriteLine($"{path}: samples x {x0}..{x0 + wd - 1}, z {z0}..{z0 + ht - 1}, a pixel each (5 m)");
    }

    /// <summary>The folded triangles of every chunk's finest level (and how many triangles in all), and per 20 m block (its index in metres / 20).</summary>
    public static (long Folds, long Triangles, Dictionary<(int X, int Z), int> Blocks, double Moved) Count(DrawnGround ground, ITerrainSurface surf)
    {
        long folds = 0, tris = 0;
        double moved = 0;
        var blocks = new Dictionary<(int X, int Z), int>();
        const int grid = MissionFile.ZmapGrid * TerrainTiles.Tile / DrawnGround.Chunk;
        for (int cz = 0; cz < grid; cz++)
            for (int cx = 0; cx < grid; cx++)
            {
                if (!ground.Covers(cx, cz)) continue;
                surf.Ready(cx * DrawnGround.Chunk, cz * DrawnGround.Chunk).Wait();
                var p = ground.Build(cx, cz, 0);
                moved = Math.Max(moved, p.Moved);
                int q = p.Quads;
                for (int j = 0; j < q; j++)
                    for (int i = 0; i < q; i++)
                    {
                        int k = p.Folded(i, j);
                        tris += 2;
                        if (k == 0) continue;
                        folds += k;
                        var key = ((cx * DrawnGround.Quads + i) / DrawnGround.BlockQuads, (cz * DrawnGround.Quads + j) / DrawnGround.BlockQuads);
                        blocks[key] = blocks.GetValueOrDefault(key) + k;
                    }
            }
        return (folds, tris, blocks, moved);
    }
}
