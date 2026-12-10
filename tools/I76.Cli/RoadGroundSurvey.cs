using System.Globalization;
using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Vfs;

namespace I76.Cli;

/// <summary>
/// i76 roadground [MISSION...]: Smooth Terrain's drawn ground under the road ribbons against the simulation's original ground. Every
/// vertex of the finest level of detail (1.25 m) inside a ribbon, per mission: how many, how many on cells steeper than a car climbs
/// (<see cref="TerrainSurface.WallGradient"/>), the worst |drawn - original| and where, its 99th percentile, and how many stand off by
/// more than 10 cm. Every mission of the install with none named (a map too big to hold at once is skipped: its surface is seedless).
/// --grid reads the drawn ground as the cars drive on it, the integer grid (GroundGrid). --line x0,z0,x1,z1,step (metres) instead prints the original's and the drawn heights along a line.
/// </summary>
public static class RoadGroundSurvey
{
    public static int Run(GameInstall install, List<string> argv)
    {
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        int li = argv.IndexOf("--line");
        string? line = li > 0 ? argv[li + 1] : null;
        if (li > 0) argv.RemoveRange(li, 2);
        bool onGrid = argv.Remove("--grid");   // the drawn ground as the cars drive on it: the integer grid (GroundGrid, 1 mm)
        var names = argv.Skip(1).Where(a => !a.StartsWith("--")).ToList();
        var files = names.Count > 0 ? names.Select(n => install.FindMission(n) ?? throw new FileNotFoundException(n)).ToList()
            : new[] { install.MissionDir, install.AddonDir }.Where(d => d is not null).Select(d => d!).Distinct()
                .SelectMany(d => Directory.EnumerateFiles(d).Where(GameInstall.IsMissionFile).Order()).ToList();
        double worstAll = 0; string worstAt = "";
        foreach (var f in files)
        {
            MissionWorld w;
            try { w = new MissionWorld(vfs, asm, f); }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f)}: {ex.Message}"); continue; }
            if (w.Terrain.Huge) { Console.WriteLine($"{Path.GetFileName(f)}: too big to hold at once, skipped"); continue; }
            var roads = TerrainSurface.Roads(w);
            if (roads.Count == 0) continue;
            if (ModernTerrain.Of(w, smooth: true).Make() is not TerrainSurface surf) continue;
            var grid = onGrid ? GroundGrid.Build(new DrawnGround(surf, w.Terrain), w.Terrain) : null;
            double Drawn(double fx, double fz) => grid is not null && grid.TryQuery(fx * TerrainSurface.Spacing, fz * TerrainSurface.Spacing, out float gy, out _) ? gy : surf.Point(fx, fz, out _).Y;
            if (line is not null)
            {
                // --line x0,z0,x1,z1,step (metres): the original's and the drawn heights along it
                var v = line.Split(',').Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray();
                double len = Math.Sqrt((v[2] - v[0]) * (v[2] - v[0]) + (v[3] - v[1]) * (v[3] - v[1]));
                for (double s = 0; s <= len; s += v[4])
                {
                    double x = v[0] + (v[2] - v[0]) * s / len, z = v[1] + (v[3] - v[1]) * s / len;
                    double sim = w.BilinearHeight(x, z), dr = surf.Point(x / 5, z / 5, out _).Y;
                    int sx = (int)Math.Floor(x / 5), sz = (int)Math.Floor(z / 5);
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"{x,8:0.00} {z,9:0.00}  sim {sim,8:0.000}  drawn {dr,8:0.000}  d {dr - sim,7:0.000}  {(Gentle(w, sx, sz) ? "gentle" : "steep")} {(surf.Strict(sx, sz) ? "held" : "")}"));
                }
                continue;
            }
            var seen = new HashSet<(int, int)>();
            var devs = new List<double>();
            int steep = 0; double worst = 0; string at = "";
            foreach (var rs in roads)
            {
                var ab = rs.B - rs.A;
                float ab2 = Vector2.Dot(ab, ab);
                var lo = Vector2.Min(rs.A, rs.B) - new Vector2(rs.Half);
                var hi = Vector2.Max(rs.A, rs.B) + new Vector2(rs.Half);
                for (int j = (int)MathF.Ceiling(lo.Y * 4); j <= (int)MathF.Floor(hi.Y * 4); j++)
                    for (int i = (int)MathF.Ceiling(lo.X * 4); i <= (int)MathF.Floor(hi.X * 4); i++)
                    {
                        var q = new Vector2(i / 4f, j / 4f);
                        float t = ab2 > 0 ? Math.Clamp(Vector2.Dot(q - rs.A, ab) / ab2, 0, 1) : 0;
                        if (Vector2.Distance(q, rs.A + ab * t) > rs.Half || !seen.Add((i, j))) continue;
                        int sx = (int)Math.Floor(i / 4.0), sz = (int)Math.Floor(j / 4.0);
                        if (w.Terrain.Sample(sx, sz) is null || w.Terrain.Sample(sx + 1, sz + 1) is null) continue;
                        double fx = i / 4.0, fz = j / 4.0;
                        double d = Math.Abs(Drawn(fx, fz) - w.BilinearHeight(fx * 5, fz * 5));
                        devs.Add(d);
                        if (!Gentle(w, sx, sz)) steep++;
                        if (d > worst) { worst = d; at = $"{fx * 5:0},{fz * 5:0}"; }
                    }
            }
            if (devs.Count == 0) continue;
            devs.Sort();
            double p99 = devs[(int)(0.99 * (devs.Count - 1))];
            int off = devs.Count(d => d > 0.1);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(f),-14} {w.Mission.RoadSegments().Count(),3} roads {devs.Count,7} vertices ({steep} on steep cells)  worst {worst:0.000} m at {at}  99% {p99:0.000}  >10 cm {off}"));
            if (worst > worstAll) { worstAll = worst; worstAt = $"{Path.GetFileName(f)} {at}"; }
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"worst of all {worstAll:0.000} m at {worstAt}"));
        return 0;
    }

    /// <summary>Whether the cell with corner (sx, sz) is no steeper than a car climbs anywhere (TerrainSurface's rule, on the raw samples).</summary>
    private static bool Gentle(MissionWorld w, int sx, int sz)
    {
        int R(int x, int z) => (w.Terrain.Sample(x, z) ?? 0) & MissionFile.HeightMask;
        int a = R(sx, sz), b = R(sx + 1, sz), c = R(sx, sz + 1), d = R(sx + 1, sz + 1);
        static double G(int e1, int e2) => Math.Sqrt((double)e1 * e1 + (double)e2 * e2);
        double g = Math.Max(Math.Max(G(b - a, c - a), G(b - a, d - b)), Math.Max(G(d - c, c - a), G(d - c, d - b)));
        return g <= TerrainSurface.WallGradient * TerrainSurface.Spacing / MissionWorld.HeightScale;
    }
}
