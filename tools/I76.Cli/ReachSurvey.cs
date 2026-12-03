using System.Globalization;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Vfs;

namespace I76.Cli;

/// <summary>
/// i76 terrainreach [MISSION...] [--miss16] [--except DIR] [--ppm DIR]: Smooth Terrain's gameplay invariant (<see cref="GroundReach"/>). Per
/// mission, the ground a car reaches from the spawns, roads and script paths on the original's grid and on the drawn ground (both on
/// the finest level's 1.25 m grid, steps no steeper than 36°), and what one reaches more than a sample from anything the other does:
/// gained (a wall climbed, a plateau reached) and lost (a ramp or a pass blocked), in m², with the largest patches (area, where,
/// heights). Every mission of the install with none named (--miss16: not the addon folder's); --except DIR skips the missions DIR's miss16 or addon also has (a pack's
/// own maps over a merged install); --ppm DIR draws each map's samples with the gained ground red and the lost blue.
/// </summary>
public static class ReachSurvey
{
    public static int Run(GameInstall install, List<string> argv)
    {
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        string? Opt(string name)
        {
            int i = argv.IndexOf(name);
            if (i < 0) return null;
            var v = argv[i + 1];
            argv.RemoveRange(i, 2);
            return v;
        }
        string? except = Opt("--except"), ppm = Opt("--ppm"), at = Opt("--at"), frontier = Opt("--frontier"), cell = Opt("--cell");
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (except is not null)
            foreach (var d in new[] { "miss16", "addon" }.Select(m => Path.Combine(except, m)).Where(Directory.Exists))
                foreach (var f in Directory.EnumerateFiles(d)) skip.Add(Path.GetFileName(f));
        bool missOnly = argv.Remove("--miss16");
        var names = argv.Skip(1).Where(a => !a.StartsWith("--")).ToList();
        var files = names.Count > 0 ? names.Select(n => install.FindMission(n) ?? throw new FileNotFoundException(n)).ToList()
            : new[] { install.MissionDir, missOnly ? null : install.AddonDir }.Where(d => d is not null).Select(d => d!).Distinct()
                .SelectMany(d => Directory.EnumerateFiles(d).Where(GameInstall.IsMissionFile).Order()).Where(f => !skip.Contains(Path.GetFileName(f))).ToList();
        double gainedAll = 0, lostAll = 0;
        foreach (var f in files)
        {
            MissionWorld w;
            try { w = new MissionWorld(vfs, asm, f); }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f)}: {ex.Message}"); continue; }
            var rect = GroundReach.Bounds(w.Terrain);
            if ((long)rect.W * rect.H > 4L << 20) { Console.WriteLine($"{Path.GetFileName(f)}: {rect.W}x{rect.H} samples, too big, skipped"); continue; }
            string ter = (w.Mission.TerrainName() ?? Path.GetFileName(f)).Trim('\0', ' ');
            var surf = ModernTerrain.Of(w, smooth: true).Surface();
            var ground = new DrawnGround(surf, w.Terrain) { MaxPages = 2048 };
            var original = GroundReach.Original(w.Terrain, rect);
            var drawn = GroundReach.Drawn(ground, rect);
            var seeds = TerrainSurface.Seeds(w).ToList();
            var res = GroundReach.Compare(original, drawn, seeds, TerrainSurface.Links(w));
            double a = GroundReach.Step * GroundReach.Step;
            gainedAll += res.Gained * a; lostAll += res.Lost * a;
            static string P(IEnumerable<GroundReach.Patch> ps) => string.Join("  ", ps.Take(3).Select(p =>
                string.Create(CultureInfo.InvariantCulture, $"{p.Area:0}m²@{p.X:0},{p.Z:0}[{p.Low:0}-{p.High:0}m]")));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(f),-14} {ter,-14} reach {res.Original * a / 1e6,6:0.000} km² orig {res.Drawn * a / 1e6,6:0.000} drawn  " +
                $"gained {res.Gained * a,8:0} m² ({res.GainedPatches.Count,3})  lost {res.Lost * a,7:0} m² ({res.LostPatches.Count,3})  " +
                $"+ {P(res.GainedPatches)}  - {P(res.LostPatches)}"));
            if (at is not null) { Console.WriteLine($"samples x {rect.X0}..{rect.X0 + rect.W}, z {rect.Z0}..{rect.Z0 + rect.H}"); Window(original, drawn, seeds, TerrainSurface.Links(w), at); }
            if (cell is not null)
            {
                var v = cell.Split(',').Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray();
                int cx = (int)Math.Floor(v[0] / 5), cz = (int)Math.Floor(v[1] / 5);
                for (int z = cz - 2; z <= cz + 3; z++)
                    Console.WriteLine(string.Join(" ", Enumerable.Range(cx - 2, 6).Select(x => (w.RawHeightAtSample(x, z) * 0.1).ToString("0.00", CultureInfo.InvariantCulture).PadLeft(7)
                        + (surf is TerrainSurface ts ? (ts.Open(x, z) ? "o" : " ") + (ts.Strict(x, z) ? "h" : " ") : ""))));
            }
            if (frontier is not null) Frontier(original, drawn, seeds, TerrainSurface.Links(w), int.Parse(frontier));
            if (ppm is not null) Picture(original, res, Path.Combine(ppm, Path.GetFileNameWithoutExtension(f) + ".ppm"));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"all: gained {gainedAll:0} m², lost {lostAll:0} m²"));
        return 0;
    }

    /// <summary>The map's samples as grey (a pixel each), where ground was gained red and lost blue.</summary>
    private static void Picture(GroundReach.Grid g, GroundReach.Result res, string path)
    {
        int n = GroundReach.PerSample, wd = (g.W - 1) / n, ht = (g.H - 1) / n;
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var y in g.Y) if (!float.IsNaN(y)) { lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
        var img = new byte[wd * ht * 3];
        for (int z = 0; z < ht; z++)
            for (int x = 0; x < wd; x++)
            {
                bool gain = false, loss = false;
                for (int j = z * n; j < (z + 1) * n; j++)
                    for (int i = x * n; i < (x + 1) * n; i++) { gain |= res.GainedMask[j * g.W + i]; loss |= res.LostMask[j * g.W + i]; }
                float y = g.Y[z * n * g.W + x * n];
                byte v = float.IsNaN(y) ? (byte)0 : (byte)(40 + 180 * (y - lo) / Math.Max(1, hi - lo));
                int k = (z * wd + x) * 3;
                (img[k], img[k + 1], img[k + 2]) = gain ? ((byte)255, (byte)0, (byte)0) : loss ? ((byte)0, (byte)80, (byte)255) : (v, v, v);
            }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var o = File.Create(path);
        o.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {wd} {ht} 255\n"));
        o.Write(img);
    }

    /// <summary>--at x,z,r (metres): the vertices about a point, a character each: both reach it '#', the original only 'o', the drawn only 'd'; and both grids' heights along its middle row.</summary>
    private static void Window(GroundReach.Grid o, GroundReach.Grid d, List<System.Numerics.Vector2> seeds, List<(System.Numerics.Vector3, System.Numerics.Vector3)> links, string at)
    {
        var v = at.Split(',').Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray();
        var ra = GroundReach.Fill(o, seeds, links);
        var rb = GroundReach.Fill(d, seeds, links);
        int ci = (int)Math.Round((v[0] / TerrainSurface.Spacing - o.X0) * GroundReach.PerSample), cj = (int)Math.Round((v[1] / TerrainSurface.Spacing - o.Z0) * GroundReach.PerSample);
        int r = (int)(v[2] / GroundReach.Step);
        for (int j = cj - r; j <= cj + r; j++)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = ci - r; i <= ci + r; i++)
            {
                if (i < 0 || j < 0 || i >= o.W || j >= o.H) { sb.Append(' '); continue; }
                int k = j * o.W + i;
                sb.Append(ra[k] && rb[k] ? '#' : ra[k] ? 'o' : rb[k] ? 'd' : '.');
            }
            Console.WriteLine(sb.ToString());
        }
        for (int i = ci - r; i <= ci + r; i++)
        {
            int k = cj * o.W + i;
            if (i >= 0 && i < o.W) Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  x {o.WorldX(i),8:0.00}  orig {o.Y[k],8:0.00}  drawn {d.Y[k],8:0.00}"));
        }
        double worst = 0; string wat = "";
        for (int j = Math.Max(0, cj - r); j <= Math.Min(o.H - 1, cj + r); j++)
            for (int i = Math.Max(0, ci - r); i <= Math.Min(o.W - 1, ci + r); i++)
            {
                int k = j * o.W + i;
                if (Math.Abs(o.Y[k] - d.Y[k]) > Math.Abs(worst)) { worst = o.Y[k] - d.Y[k]; wat = string.Create(CultureInfo.InvariantCulture, $"{o.WorldX(i):0.00},{o.WorldZ(j):0.00}: orig {o.Y[k]:0.00} drawn {d.Y[k]:0.00}"); }
            }
        Console.WriteLine($"  most off: {wat}");
        for (int j = cj - r; j <= cj + r; j++)
        {
            int k = j * o.W + ci;
            if (j >= 0 && j < o.H) Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  z {o.WorldZ(j),8:0.00}  orig {o.Y[k],8:0.00}  drawn {d.Y[k],8:0.00}"));
        }
    }

    /// <summary>
    /// --frontier N: where one surface's reach goes on past the other's into its largest patch beyond the tolerance: the quads reached by
    /// one only, connected to that patch, beside one both reach; N of each way.
    /// </summary>
    private static void Frontier(GroundReach.Grid o, GroundReach.Grid d, List<System.Numerics.Vector2> seeds, List<(System.Numerics.Vector3, System.Numerics.Vector3)> links, int n)
    {
        var ra = GroundReach.Fill(o, seeds, links);
        var rb = GroundReach.Fill(d, seeds, links);
        int w = o.W;
        foreach (var (mine, other, name) in new[] { (ra, rb, "original only"), (rb, ra, "drawn only") })
        {
            var beyond = GroundReach.Beyond(mine, other, o.W, o.H);
            var patches = GroundReach.Patches(beyond, o);
            if (patches.Count == 0) continue;
            // a quad of the largest patch, then everything reached by this one only connected to it
            var p0 = patches[0];
            int start = -1;
            double best = double.MaxValue;
            for (int k = 0; k < beyond.Length; k++)
                if (beyond[k]) { double dx = o.WorldX(k % w) - p0.X, dz = o.WorldZ(k / w) - p0.Z, dd = dx * dx + dz * dz; if (dd < best) { best = dd; start = k; } }
            var comp = new bool[mine.Length];
            var st = new Stack<int>();
            comp[start] = true; st.Push(start);
            int shown = 0;
            while (st.Count > 0)
            {
                int k = st.Pop(), i = k % w, j = k / w;
                foreach (int q in new[] { i > 0 ? k - 1 : -1, i < w - 1 ? k + 1 : -1, j > 0 ? k - w : -1, j < o.H - 1 ? k + w : -1 })
                {
                    if (q < 0) continue;
                    if (mine[q] && other[q] && shown < n)
                    {
                        shown++;
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {name} at {o.WorldX(i):0.00},{o.WorldZ(j):0.00}: orig {o.Y[k]:0.00} drawn {d.Y[k]:0.00}, beside both at {o.WorldX(q % w):0.00},{o.WorldZ(q / w):0.00}"));
                    }
                    if (mine[q] && !other[q] && !comp[q]) { comp[q] = true; st.Push(q); }
                }
            }
        }
    }
}
