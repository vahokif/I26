using System.Diagnostics;
using System.Globalization;
using I76.Formats.Assembly;
using I76.Formats.Vfs;

namespace I76.Cli;

/// <summary>
/// i76 groundgrid MISSION...: Smooth Terrain's ground grid of each mission (<see cref="GroundGrid"/>, what a host sends): its chunks, the
/// surface's build, the grid's build (every chunk's finest points, over the cores), the packed size and the packing time, the open (unpack,
/// hash, decode) time, and its hash. A map too big to hold at once has none.
/// </summary>
public static class GroundGridCommand
{
    public static int Run(GameInstall install, List<string> argv)
    {
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        foreach (var n in argv.Skip(1).Where(a => !a.StartsWith("--")))
        {
            var f = install.FindMission(n) ?? throw new FileNotFoundException(n);
            var w = new MissionWorld(vfs, asm, f);
            if (w.Terrain.Huge) { Console.WriteLine($"{Path.GetFileName(f)}: too big to hold at once: no grid"); continue; }
            var sw = Stopwatch.StartNew();
            var surf = TerrainSurface.ForWorld(w);
            double tSurf = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var grid = GroundGrid.Build(new DrawnGround(surf, w.Terrain), w.Terrain);
            double tBuild = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var packed = grid.Packed().GetAwaiter().GetResult();
            double tPack = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var back = GroundGrid.Open(packed, w.Terrain, grid.Hash) ?? throw new InvalidDataException("the grid does not open");
            double tOpen = sw.Elapsed.TotalMilliseconds;
            // a query's cost: a million points over the grid's rectangle
            var rng = new Random(1);
            double x0 = grid.Cx0 * DrawnGround.Chunk * DrawnGround.Spacing, z0 = grid.Cz0 * DrawnGround.Chunk * DrawnGround.Spacing;
            double xs = grid.Cw * DrawnGround.Chunk * DrawnGround.Spacing, zs = grid.Ch * DrawnGround.Chunk * DrawnGround.Spacing;
            var pts = Enumerable.Range(0, 1_000_000).Select(_ => (x0 + rng.NextDouble() * xs, z0 + rng.NextDouble() * zs)).ToArray();
            float sink = 0;
            sw.Restart();
            foreach (var (x, z) in pts) if (back.TryQuery(x, z, out float y, out var nrm)) sink += y + nrm.Y;
            double tQuery = sw.Elapsed.TotalMilliseconds * 1000 / pts.Length;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(f),-14} {grid.Chunks,4} chunks  surface {tSurf,6:0} ms  grid {tBuild,6:0} ms  packed {packed.Length / 1048576.0,5:0.00} MB in {tPack,6:0} ms  open {tOpen,4:0} ms  query {tQuery * 1000:0} ns  {grid.ShortHash}{(sink == 0.5f ? " " : "")}"));
        }
        return 0;
    }
}
