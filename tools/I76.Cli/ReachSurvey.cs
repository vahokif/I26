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
/// heights), and how much the edge of the steep ground zigzags with the samples' steps on each (<see cref="GroundReach.Jog"/>: "locked",
/// degrees). Every mission of the install with none named (--miss16: not the addon folder's); --except DIR skips the missions DIR's
/// miss16 or addon also has (a pack's own maps over a merged install); --ppm DIR draws each map's samples with the gained ground red and
/// the lost blue; --steep DIR each map's steep quads (original only red, drawn only green, both white); --jogwhere the regions (320 m) the
/// zigzag comes from; --at x,z,r, --frontier N and --cell x,z look about a place; --bench N times the surface's build and N chunks' points
/// on one thread; --dump DIR writes both grids' heights (raw float32); --grid reads the drawn ground as the cars drive on it, the integer
/// grid (GroundGrid, heights to the millimetre).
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
        string? except = Opt("--except"), ppm = Opt("--ppm"), steep = Opt("--steep"), bench = Opt("--bench"), at = Opt("--at"), frontier = Opt("--frontier"), cell = Opt("--cell"), dump = Opt("--dump");
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (except is not null)
            foreach (var d in new[] { "miss16", "addon" }.Select(m => Path.Combine(except, m)).Where(Directory.Exists))
                foreach (var f in Directory.EnumerateFiles(d)) skip.Add(Path.GetFileName(f));
        bool missOnly = argv.Remove("--miss16");
        bool onGrid = argv.Remove("--grid");   // the drawn ground as the cars drive on it: the integer grid (GroundGrid, 1 mm)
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
            if (bench is not null)
            {
                // --bench N: the surface's construction, then N chunks' finest points one after another on one thread (ms a chunk)
                var t0 = System.Diagnostics.Stopwatch.StartNew();
                var bs = ModernTerrain.Of(w, smooth: true).Make();
                double make = t0.Elapsed.TotalMilliseconds;
                int nb = int.Parse(bench), done = 0, nq = DrawnGround.Quads + 1;
                var bg = new DrawnGround(bs, w.Terrain);
                var times = new List<double>();
                float sink = 0;
                for (int cz = rect.Z0 / DrawnGround.Chunk; cz < (rect.Z0 + rect.H) / DrawnGround.Chunk && done < nb; cz++)
                    for (int cx = rect.X0 / DrawnGround.Chunk + (cz % 3); cx < (rect.X0 + rect.W) / DrawnGround.Chunk && done < nb; cx += 3)
                    {
                        if (!bg.Covers(cx, cz)) continue;
                        var t1 = System.Diagnostics.Stopwatch.StartNew();
                        for (int j = 0; j < nq; j++)
                            for (int i = 0; i < nq; i++) sink += bs.Point(cx * DrawnGround.Chunk + i * DrawnGround.Step, cz * DrawnGround.Chunk + j * DrawnGround.Step, out _).Y;
                        times.Add(t1.Elapsed.TotalMilliseconds); done++;
                    }
                times.Sort();
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{Path.GetFileName(f),-14} bench: surface {make:0} ms; a chunk's {nq * nq} points on one thread: median {times[times.Count / 2]:0.0} ms, max {times[^1]:0.0} ms over {times.Count} ({sink:0})"));
                continue;
            }
            if ((long)rect.W * rect.H > 4L << 20) { Console.WriteLine($"{Path.GetFileName(f)}: {rect.W}x{rect.H} samples, too big, skipped"); continue; }
            string ter = (w.Mission.TerrainName() ?? Path.GetFileName(f)).Trim('\0', ' ');
            var surf = ModernTerrain.Of(w, smooth: true).Surface();
            var ground = new DrawnGround(surf, w.Terrain) { MaxPages = 2048 };
            var original = GroundReach.Original(w.Terrain, rect);
            var drawn = onGrid ? GroundReach.Drawn(GroundGrid.Build(ground, w.Terrain), rect) : GroundReach.Drawn(ground, rect);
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
            var jo = GroundReach.Jog(original);
            var jw = argv.Contains("--jogwhere") ? new Dictionary<(int, int), double>() : null;
            var jd = GroundReach.Jog(new GroundReach.Grid(drawn.X0, drawn.Z0, drawn.W, drawn.H, drawn.Y.Select((v, k) => float.IsNaN(original.Y[k]) ? float.NaN : v).ToArray()), jw);
            if (jw is not null)
                foreach (var kv in jw.OrderByDescending(kv => kv.Value).Take(12))
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  jog at {kv.Key.Item1},{kv.Key.Item2}: {kv.Value:0.00} deg² of {jd.Locked * jd.Locked:0.00}"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  jog {Path.GetFileName(f),-14} original {jo.Locked,5:0.0}° locked ({jo.Mean,5:0.0}° mean, {jo.Edges,7} edges)  drawn {jd.Locked,5:0.0}° locked ({jd.Mean,5:0.0}° mean, {jd.Edges,7} edges)"));
            if (at is not null) { Console.WriteLine($"samples x {rect.X0}..{rect.X0 + rect.W}, z {rect.Z0}..{rect.Z0 + rect.H}"); Window(original, drawn, seeds, TerrainSurface.Links(w), at); }
            if (cell is not null)
            {
                var v = cell.Split(',').Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray();
                int cx = (int)Math.Floor(v[0] / 5), cz = (int)Math.Floor(v[1] / 5);
                for (int z = cz - 2; z <= cz + 3; z++)
                    Console.WriteLine(string.Join(" ", Enumerable.Range(cx - 2, 6).Select(x => (w.RawHeightAtSample(x, z) * 0.1).ToString("0.00", CultureInfo.InvariantCulture).PadLeft(7)
                        + "")));
            }
            if (argv.Contains("--repairs") && surf is TerrainSurface tr)
                foreach (var note in tr.RepairNotes) Console.WriteLine("  repair " + note);
            if (dump is not null)
            {
                // --dump DIR: both grids' heights (float32, row-major, W x H at 1.25 m, NaN off the tiles) as NAME.orig.f32 and NAME.drawn.f32
                var stem = Path.Combine(dump, Path.GetFileNameWithoutExtension(f));
                File.WriteAllText(stem + ".txt", string.Create(CultureInfo.InvariantCulture, $"{original.W} {original.H} {original.X0} {original.Z0}"));
                File.WriteAllBytes(stem + ".orig.f32", System.Runtime.InteropServices.MemoryMarshal.AsBytes(original.Y.AsSpan()).ToArray());
                File.WriteAllBytes(stem + ".drawn.f32", System.Runtime.InteropServices.MemoryMarshal.AsBytes(drawn.Y.Select((v, k) => float.IsNaN(original.Y[k]) ? float.NaN : v).ToArray().AsSpan()).ToArray());
            }
            if (steep is not null)
            {
                var dg = new GroundReach.Grid(drawn.X0, drawn.Z0, drawn.W, drawn.H, drawn.Y.Select((v, k) => float.IsNaN(original.Y[k]) ? float.NaN : v).ToArray());
                SteepPicture(original, dg, Path.Combine(steep, Path.GetFileNameWithoutExtension(f) + ".ppm"));
            }
            if (frontier is not null) Frontier(original, drawn, seeds, TerrainSurface.Links(w), int.Parse(frontier));
            if (ppm is not null) Picture(original, res, Path.Combine(ppm, Path.GetFileNameWithoutExtension(f) + ".ppm"));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"all: gained {gainedAll:0} m², lost {lostAll:0} m²"));
        return 0;
    }

    /// <summary>--steep DIR: the quads steeper than a car climbs at 1.25 m a pixel: red on the original only, green on the drawn only, white on both; grey by height elsewhere.</summary>
    private static void SteepPicture(GroundReach.Grid o, GroundReach.Grid d, string path)
    {
        int w = o.W - 1, h = o.H - 1;
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var y in o.Y) if (!float.IsNaN(y)) { lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
        double lim = GroundReach.Climb * GroundReach.Step;
        bool Steep(float[] y, int k)
        {
            float a = y[k], b = y[k + 1], c = y[k + o.W], e = y[k + o.W + 1];
            static double G(double e1, double e2) => Math.Sqrt(e1 * e1 + e2 * e2);
            return Math.Max(Math.Max(G(b - a, c - a), G(b - a, e - b)), Math.Max(G(e - c, c - a), G(e - c, e - b))) > lim;
        }
        var img = new byte[w * h * 3];
        Parallel.For(0, h, j =>
        {
            for (int i = 0; i < w; i++)
            {
                int k = j * o.W + i, q = (j * w + i) * 3;
                float y = o.Y[k];
                if (float.IsNaN(y) || float.IsNaN(d.Y[k + o.W + 1])) continue;
                bool so = Steep(o.Y, k), sd = Steep(d.Y, k);
                byte v = (byte)(40 + 140 * (y - lo) / Math.Max(1, hi - lo));
                (img[q], img[q + 1], img[q + 2]) = so && sd ? ((byte)255, (byte)255, (byte)255) : so ? ((byte)255, (byte)40, (byte)40) : sd ? ((byte)40, (byte)255, (byte)40) : (v, v, v);
            }
        });
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = File.Create(path);
        f.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {w} {h} 255\n"));
        f.Write(img);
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
