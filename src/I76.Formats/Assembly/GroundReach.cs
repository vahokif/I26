using System.Numerics;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// Smooth Terrain's gameplay invariant: the drawn ground a car drives on (<see cref="DrawnGround"/>) lets it reach no ground the
/// original's grid does not, and blocks none it reaches there. Both are read on the finest level's grid (a vertex every 1.25 m) over
/// the map's tiles and flood-filled from where the cars are (<see cref="TerrainSurface.Seeds"/>: the spawns, the roads, the script's
/// paths; over a bridge or a ramp as <see cref="TerrainSurface"/>'s own fill crosses them) over the 1.25 m quads no steeper than
/// <see cref="Climb"/> (36°, the slope a Piranha stalls on in the simulation; the samples' impassable flag is the AI's, not the
/// physics'). What one reaches more than <see cref="Tolerance"/> from anything the other
/// reaches is reported, in connected patches.
/// </summary>
public static class GroundReach
{
    /// <summary>Vertices per sample along each axis (1.25 m apart).</summary>
    public const int PerSample = 4;
    public const double Step = TerrainSurface.Spacing / PerSample;
    /// <summary>The steepest step driven, rise per run (<see cref="TerrainSurface.WallGradient"/>).</summary>
    public const double Climb = TerrainSurface.WallGradient;
    /// <summary>Quads (5 m: one sample) a reached quad may lie from the other surface's reached ground and not count.</summary>
    public const double Tolerance = PerSample;
    /// <summary>Samples about a seed whose quads start the fill (a car's length).</summary>
    public const double SeedRadius = 0.5;

    /// <summary>Heights (metres) on the vertex grid from sample corner (X0, Z0), <see cref="PerSample"/> to a sample; NaN off the tiles.</summary>
    public sealed class Grid(int x0, int z0, int w, int h, float[] y)
    {
        public int X0 { get; } = x0;
        public int Z0 { get; } = z0;
        public int W { get; } = w;
        public int H { get; } = h;
        public float[] Y { get; } = y;
        public double WorldX(int i) => (X0 + (double)i / PerSample) * TerrainSurface.Spacing;
        public double WorldZ(int j) => (Z0 + (double)j / PerSample) * TerrainSurface.Spacing;
    }

    /// <summary>The samples the map's tiles span: corner and size.</summary>
    public static (int X0, int Z0, int W, int H) Bounds(TerrainTiles tiles)
    {
        var (r0, r1, c0, c1) = tiles.Bounds();
        return r1 < r0 ? default : (c0 * TerrainTiles.Tile, r0 * TerrainTiles.Tile, (c1 - c0 + 1) * TerrainTiles.Tile, (r1 - r0 + 1) * TerrainTiles.Tile);
    }

    private static Grid Make((int X0, int Z0, int W, int H) r, Func<int, int, float> at)
    {
        int w = r.W * PerSample + 1, h = r.H * PerSample + 1;
        var y = new float[(long)w * h];
        Parallel.For(0, h, j => { for (int i = 0; i < w; i++) y[(long)j * w + i] = at(i, j); });
        return new Grid(r.X0, r.Z0, w, h, y);
    }

    /// <summary>The original's ground: the bilinear surface on the raw samples (NaN on a cell with a corner off the tiles).</summary>
    public static Grid Original(TerrainTiles tiles, (int X0, int Z0, int W, int H) r) => Make(r, (i, j) =>
    {
        int sx = r.X0 + i / PerSample, sz = r.Z0 + j / PerSample;
        float tx = (float)(i % PerSample) / PerSample, tz = (float)(j % PerSample) / PerSample;
        int ex = tx > 0 ? 1 : 0, ez = tz > 0 ? 1 : 0;
        if (tiles.Height(sx, sz) is not { } a || tiles.Height(sx + ex, sz) is not { } b || tiles.Height(sx, sz + ez) is not { } c || tiles.Height(sx + ex, sz + ez) is not { } d)
            return float.NaN;
        float p = a + (b - a) * tx, q = c + (d - c) * tx;
        return (float)((p + (q - p) * tz) * MissionWorld.HeightScale);
    });

    /// <summary>The drawn ground the cars drive on with Smooth Terrain (<see cref="DrawnGround.TryQuery"/>), NaN where it has none.</summary>
    public static Grid Drawn(DrawnGround g, (int X0, int Z0, int W, int H) r) => Make(r, (i, j) =>
        g.TryQuery((r.X0 + (double)i / PerSample) * TerrainSurface.Spacing, (r.Z0 + (double)j / PerSample) * TerrainSurface.Spacing, out float y, out _) ? y : float.NaN);

    /// <summary>The same ground as integers (<see cref="GroundGrid.TryQuery"/>: the cars' own with Smooth Terrain), NaN where it has none.</summary>
    public static Grid Drawn(GroundGrid g, (int X0, int Z0, int W, int H) r) => Make(r, (i, j) =>
        g.TryQuery((r.X0 + (double)i / PerSample) * TerrainSurface.Spacing, (r.Z0 + (double)j / PerSample) * TerrainSurface.Spacing, out float y, out _) ? y : float.NaN);

    /// <summary>
    /// The squares a car stands on (indexed by their low corner's vertex): 2 × 2 quads (2.5 m, about a car's width) whose four 1.25 m
    /// quads are no steeper than <see cref="Climb"/> anywhere (the gradient at each corner from the two edges meeting there), and each
    /// quad's mean height.
    /// </summary>
    public static (bool[] Stand, float[] Mean) Stand(Grid g)
    {
        int w = g.W, h = g.H;
        var y = g.Y;
        var gentle = new bool[y.Length];
        var mean = new float[y.Length];
        double lim = Climb * Step;
        Parallel.For(0, h - 1, j =>
        {
            for (int i = 0; i < w - 1; i++)
            {
                int k = j * w + i;
                float a = y[k], b = y[k + 1], c = y[k + w], d = y[k + w + 1];
                mean[k] = (a + b + c + d) * 0.25f;
                static double G(double e1, double e2) => Math.Sqrt(e1 * e1 + e2 * e2);
                double m = Math.Max(Math.Max(G(b - a, c - a), G(b - a, d - b)), Math.Max(G(d - c, c - a), G(d - c, d - b)));
                gentle[k] = m <= lim;   // false for NaN
            }
        });
        // a car stands on a square of 2 × 2 quads (2.5 m): no lane narrower than its body
        var stand = new bool[y.Length];
        Parallel.For(0, h - 2, j =>
        {
            for (int i = 0; i < w - 2; i++)
            {
                int k = j * w + i;
                stand[k] = gentle[k] && gentle[k + 1] && gentle[k + w] && gentle[k + w + 1];
            }
        });
        return (stand, mean);
    }

    /// <summary>
    /// Where a car reaches from the seeds (sample coordinates): the squares of 2 × 2 quads (2.5 m, about a car's width; indexed by their
    /// low corner's vertex) whose four 1.25 m quads are no steeper than <see cref="Climb"/> anywhere (the gradient at each corner from
    /// the two edges meeting there, as TerrainSurface reads a cell), from one to the next a quad over; and over the links (X and Z in
    /// sample coordinates, Y metres: the ends of a bridge or a ramp) from ground at about one end's height to the other's. Read per
    /// square, not per vertex: the original's bilinear cells stepping a cliff at a slant leave a ridge along their diagonal as narrow as
    /// a vertex, and a crisp cliff's foot a level strip a quad wide, neither of which a car drives along.
    /// </summary>
    public static bool[] Fill(Grid g, IEnumerable<Vector2> seeds, IReadOnlyList<(Vector3 A, Vector3 B)>? links = null)
    {
        int w = g.W, h = g.H;
        var y = g.Y;
        var (gentle, mean) = Stand(g);
        var reach = new bool[y.Length];
        var queue = new Queue<int>();
        void Start(Vector2 s, float lo = float.NegativeInfinity, float hi = float.PositiveInfinity)
        {
            double cx = (s.X - g.X0) * PerSample - 0.5, cz = (s.Y - g.Z0) * PerSample - 0.5, r = SeedRadius * PerSample;
            for (int j = (int)Math.Ceiling(cz - r); j <= (int)Math.Floor(cz + r); j++)
                for (int i = (int)Math.Ceiling(cx - r); i <= (int)Math.Floor(cx + r); i++)
                {
                    if (i < 0 || j < 0 || i >= w - 1 || j >= h - 1 || (i - cx) * (i - cx) + (j - cz) * (j - cz) > r * r) continue;
                    int k = j * w + i;
                    if (!reach[k] && gentle[k] && mean[k] >= lo && mean[k] <= hi) { reach[k] = true; queue.Enqueue(k); }
                }
        }
        bool Reached(Vector3 e)
        {
            double cx = (e.X - g.X0) * PerSample, cz = (e.Z - g.Z0) * PerSample, r = PerSample;
            for (int j = (int)Math.Ceiling(cz - r); j <= (int)Math.Floor(cz + r); j++)
                for (int i = (int)Math.Ceiling(cx - r); i <= (int)Math.Floor(cx + r); i++)
                {
                    if (i < 0 || j < 0 || i >= w - 1 || j >= h - 1) continue;
                    int k = j * w + i;
                    if (reach[k] && mean[k] >= e.Y - TerrainSurface.LinkDrop && mean[k] <= e.Y + TerrainSurface.LinkRise) return true;
                }
            return false;
        }
        void Run()
        {
            while (queue.Count > 0)
            {
                int k = queue.Dequeue(), i = k % w, j = k / w;
                void Visit(int n) { if (!reach[n] && gentle[n]) { reach[n] = true; queue.Enqueue(n); } }
                if (i > 0) Visit(k - 1);
                if (i < w - 2) Visit(k + 1);
                if (j > 0) Visit(k - w);
                if (j < h - 2) Visit(k + w);
            }
        }
        foreach (var s in seeds) Start(s);
        Run();
        if (links is { Count: > 0 })
        {
            var crossed = new bool[links.Count];
            for (bool more = true; more;)
            {
                more = false;
                for (int k = 0; k < links.Count; k++)
                {
                    var (a, b) = links[k];
                    if (crossed[k] || !Reached(a) && !Reached(b)) continue;
                    crossed[k] = more = true;
                    Start(new(a.X, a.Z), a.Y - TerrainSurface.LinkDrop, a.Y + TerrainSurface.LinkRise);
                    Start(new(b.X, b.Z), b.Y - TerrainSurface.LinkDrop, b.Y + TerrainSurface.LinkRise);
                    Run();
                }
            }
        }
        return reach;
    }

    /// <summary>A connected patch of reached quads: how many, its middle (metres), and its lowest and highest heights.</summary>
    public readonly record struct Patch(int Count, double X, double Z, float Low, float High, int First = -1)
    {
        /// <summary>Its area, square metres.</summary>
        public double Area => Count * Step * Step;
    }

    /// <summary>What one surface reaches that the other does not (beyond <see cref="Tolerance"/>), both ways.</summary>
    public sealed record Result(long Original, long Drawn, long Gained, long Lost, List<Patch> GainedPatches, List<Patch> LostPatches, bool[] GainedMask, bool[] LostMask)
    {
        /// <summary>The quads each reaches.</summary>
        public bool[] ReachOriginal { get; init; } = [];
        public bool[] ReachDrawn { get; init; } = [];
    }

    /// <summary>Fills both grids from the same seeds and links, and compares.</summary>
    public static Result Compare(Grid original, Grid drawn, IReadOnlyList<Vector2> seeds, IReadOnlyList<(Vector3 A, Vector3 B)>? links = null) =>
        Compare(original, drawn, seeds, links, null);

    /// <summary>What a car reaches on one grid (<see cref="Fill"/>) and how many quads, for comparing it with several others.</summary>
    public sealed record Reached(bool[] Mask, long Count);

    public static Reached Reach(Grid g, IEnumerable<Vector2> seeds, IReadOnlyList<(Vector3 A, Vector3 B)>? links = null)
    {
        var m = Fill(g, seeds, links);
        return new Reached(m, Count(m));
    }

    private static long Count(bool[] m)
    {
        long n = 0;
        foreach (bool v in m) if (v) n++;
        return n;
    }

    /// <summary><see cref="Compare(Grid, Grid, IReadOnlyList{Vector2}, IReadOnlyList{ValueTuple{Vector3, Vector3}}?)"/> with the original's reach made already (<see cref="Reach"/>, from the same seeds and links).</summary>
    public static Result Compare(Grid original, Grid drawn, IReadOnlyList<Vector2> seeds, IReadOnlyList<(Vector3 A, Vector3 B)>? links, Reached? originalReach)
    {
        // only where both have ground (the drawn chunks reach a vertex past a map's last sample)
        var dy = (float[])drawn.Y.Clone();
        for (int k = 0; k < dy.Length; k++) if (float.IsNaN(original.Y[k])) dy[k] = float.NaN;
        drawn = new Grid(drawn.X0, drawn.Z0, drawn.W, drawn.H, dy);
        var ra = originalReach ?? Reach(original, seeds, links);
        var a = ra.Mask;
        var b = Fill(drawn, seeds, links);
        bool[] gained = [], lost = [];
        List<Patch> gp = [], lp = [];
        Parallel.Invoke(
            () => { gained = Beyond(b, a, original.W, original.H); gp = Patches(gained, drawn); },
            () => { lost = Beyond(a, b, original.W, original.H); lp = Patches(lost, original); });
        return new Result(ra.Count, Count(b), Count(gained), Count(lost), gp, lp, gained, lost) { ReachOriginal = a, ReachDrawn = b };
    }

    /// <summary>
    /// How much the edge of the steep ground (the quads steeper than <see cref="Climb"/>) zigzags in plan: at every edge between a steep
    /// and a gentle quad, the angle (degrees) between the edge's way across read finely (the steep quads blurred over σ 1.5 quads) and
    /// broadly (σ 4 quads, a sample). A sample's steps along a slanted or curved edge turn it by up to 90° every 5 m, which the fine
    /// reading follows and the broad one does not; a smooth edge reads alike at both. The edges counted, the mean angle, its 90th
    /// percentile, and the part of the turn locked to the samples' grid (the staircase alone: the root mean square of the signed turn's
    /// mean per place in a sample and way the edge faces).
    /// </summary>
    public static (long Edges, double Mean, double P90, double Locked) Jog(Grid g) => Jog(g, null);

    /// <summary><see cref="Jog(Grid)"/>, and with <paramref name="where"/> each region's share (64 × 64 samples, by its corner in metres) of the locked turn squared.</summary>
    public static (long Edges, double Mean, double P90, double Locked) Jog(Grid g, Dictionary<(int, int), double>? where)
    {
        var edges = where is null ? null : new List<(int I, int J, int Bin, double A)>();
        int w = g.W, h = g.H;
        var y = g.Y;
        var steep = new float[y.Length];
        var valid = new bool[y.Length];
        double lim = Climb * Step;
        Parallel.For(0, h - 1, j =>
        {
            for (int i = 0; i < w - 1; i++)
            {
                int k = j * w + i;
                float a = y[k], b = y[k + 1], c = y[k + w], d = y[k + w + 1];
                if (float.IsNaN(a) || float.IsNaN(b) || float.IsNaN(c) || float.IsNaN(d)) continue;
                static double G(double e1, double e2) => Math.Sqrt(e1 * e1 + e2 * e2);
                double m = Math.Max(Math.Max(G(b - a, c - a), G(b - a, d - b)), Math.Max(G(d - c, c - a), G(d - c, d - b)));
                valid[k] = true;
                steep[k] = m > lim ? 1 : 0;
            }
        });
        float[] Blur(double sigma)
        {
            int r = (int)Math.Ceiling(3 * sigma);
            var kern = Enumerable.Range(-r, 2 * r + 1).Select(t => Math.Exp(-t * t / (2 * sigma * sigma))).ToArray();
            var tmp = new float[y.Length];
            var o = new float[y.Length];
            Parallel.For(0, h, j =>
            {
                for (int i = 0; i < w; i++)
                {
                    double s = 0, ws = 0;
                    for (int t = -r; t <= r; t++) { int ii = Math.Clamp(i + t, 0, w - 1); s += kern[t + r] * steep[j * w + ii]; ws += kern[t + r]; }
                    tmp[j * w + i] = (float)(s / ws);
                }
            });
            Parallel.For(0, h, j =>
            {
                for (int i = 0; i < w; i++)
                {
                    double s = 0, ws = 0;
                    for (int t = -r; t <= r; t++) { int jj = Math.Clamp(j + t, 0, h - 1); s += kern[t + r] * tmp[jj * w + i]; ws += kern[t + r]; }
                    o[j * w + i] = (float)(s / ws);
                }
            });
            return o;
        }
        var fine = Blur(1.5);
        var broad = Blur(4);
        var angles = new List<double>();
        // the turn locked to the samples' grid: the signed angle's mean per place in the sample (4 × 4 quads) and way the edge faces (8),
        // which a sample's steps keep and the relief's own wiggle averages away
        var sum = new double[16 * 8];
        var cnt = new int[16 * 8];
        for (int j = 1; j < h - 2; j++)
            for (int i = 1; i < w - 2; i++)
            {
                int k = j * w + i;
                if (!valid[k]) continue;
                foreach (int n in new[] { k + 1, k + w })
                {
                    if (!valid[n] || steep[n] == steep[k]) continue;
                    (double X, double Z) Grad(float[] f) => ((f[k + 1] - f[k - 1] + f[n + 1] - f[n - 1]) * 0.25, (f[k + w] - f[k - w] + f[n + w] - f[n - w]) * 0.25);
                    var (fx, fz) = Grad(fine);
                    var (bx, bz) = Grad(broad);
                    double fl = Math.Sqrt(fx * fx + fz * fz), bl = Math.Sqrt(bx * bx + bz * bz);
                    if (fl < 1e-4 || bl < 1e-4) continue;
                    double c = Math.Clamp((fx * bx + fz * bz) / (fl * bl), -1, 1);
                    double ang = Math.Acos(c) * 180 / Math.PI;
                    angles.Add(ang);
                    double sgn = Math.Sign(fx * bz - fz * bx);
                    int oct = (int)Math.Floor((Math.Atan2(bz, bx) + Math.PI) / (Math.PI / 4)) & 7;
                    int bin = ((j % PerSample) * PerSample + i % PerSample) * 8 + oct;
                    sum[bin] += sgn * ang; cnt[bin]++;
                    edges?.Add((i, j, bin, sgn * ang));
                }
            }
        if (angles.Count == 0) return (0, 0, 0, 0);
        angles.Sort();
        double ls = 0; long ln = 0;
        for (int b = 0; b < sum.Length; b++)
            if (cnt[b] >= 50) { double m = sum[b] / cnt[b]; ls += m * m * cnt[b]; ln += cnt[b]; }
        if (edges is not null && ln > 0)
            foreach (var (i, j, b, a) in edges)
            {
                if (cnt[b] < 50) continue;
                var key = ((int)(Math.Floor(g.WorldX(i) / 320) * 320), (int)(Math.Floor(g.WorldZ(j) / 320) * 320));
                where![key] = where.GetValueOrDefault(key) + a * sum[b] / cnt[b] / ln;
            }
        return (angles.Count, angles.Average(), angles[(int)(angles.Count * 0.9)], ln > 0 ? Math.Sqrt(ls / ln) : 0);
    }

    /// <summary>
    /// Where one surface's reach goes on past the other's into a patch: from the patch (the quads of <paramref name="beyond"/> joined to
    /// <paramref name="start"/>) back through the quads <paramref name="mine"/> reaches and <paramref name="other"/> does not, the nearest
    /// beside a quad both reach (within <paramref name="slack"/> quads of the nearest): where the way in opens or closes.
    /// </summary>
    public static List<int> Gates(bool[] mine, bool[] other, bool[] beyond, int start, int w, int h, int slack = 2)
    {
        var depth = new int[mine.Length];
        Array.Fill(depth, -1);
        var q = new Queue<int>();
        // the patch: its beyond quads, eight-connected as Patches joins them
        var st = new Stack<int>();
        depth[start] = 0; st.Push(start);
        while (st.Count > 0)
        {
            int k = st.Pop(), i = k % w, j = k / w;
            q.Enqueue(k);
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int ii = i + di, jj = j + dj;
                    if (ii < 0 || jj < 0 || ii >= w || jj >= h) continue;
                    int n = jj * w + ii;
                    if (beyond[n] && depth[n] < 0) { depth[n] = 0; st.Push(n); }
                }
        }
        var o = new List<int>();
        int found = -1;
        while (q.Count > 0)
        {
            int k = q.Dequeue(), i = k % w, j = k / w;
            if (found >= 0 && depth[k] > found + slack) break;
            bool gate = false;
            foreach (int n in new[] { i > 0 ? k - 1 : -1, i < w - 1 ? k + 1 : -1, j > 0 ? k - w : -1, j < h - 1 ? k + w : -1 })
            {
                if (n < 0) continue;
                if (mine[n] && other[n]) gate = true;
                else if (mine[n] && !other[n] && depth[n] < 0) { depth[n] = depth[k] + 1; q.Enqueue(n); }
            }
            if (gate) { o.Add(k); if (found < 0) found = depth[k]; }
        }
        return o;
    }

    /// <summary>The quads of <paramref name="mine"/> further than <see cref="Tolerance"/> from every quad of <paramref name="other"/>.</summary>
    /// <remarks>
    /// Worked out in bands of rows on every core, each band's <see cref="Distance"/> run over the band and <see cref="BandMargin"/> rows
    /// either side: a distance up to the tolerance comes down a chain of quads each a step nearer, all within that many rows, which the
    /// band holds, and the band's passes add the same steps in the same order, so it is the same float; a band can only read a larger
    /// distance than the whole grid's, so one further than the tolerance stays further. The same quads as one pass over the whole grid.
    /// </remarks>
    public static bool[] Beyond(bool[] mine, bool[] other, int w, int h)
    {
        var o = new bool[mine.Length];
        const int band = 64;
        Parallel.For(0, (h + band - 1) / band, b =>
        {
            int r0 = b * band, r1 = Math.Min(h, r0 + band), a0 = Math.Max(0, r0 - BandMargin), a1 = Math.Min(h, r1 + BandMargin);
            var d = Distance(other.AsSpan(a0 * w, (a1 - a0) * w), w, a1 - a0);
            for (int k = r0 * w; k < r1 * w; k++) o[k] = mine[k] && d[k - a0 * w] > Tolerance + 1e-3f;
        });
        return o;
    }

    /// <summary>Rows about a band of <see cref="Beyond"/> its distances read: more than a chain of steps up to the tolerance spans.</summary>
    private const int BandMargin = (int)Tolerance + 2;

    /// <summary>Each quad's chamfer distance (1 and √2 a step, in quads) from the nearest of <paramref name="from"/>.</summary>
    public static float[] Distance(bool[] from, int w, int h) => Distance(from.AsSpan(), w, h);

    private static float[] Distance(ReadOnlySpan<bool> from, int w, int h)
    {
        var d = new float[from.Length];
        const float big = 1e6f, r2 = 1.41421356f;
        for (int k = 0; k < d.Length; k++) d[k] = from[k] ? 0 : big;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int k = j * w + i;
                float v = d[k];
                if (i > 0) v = Math.Min(v, d[k - 1] + 1);
                if (j > 0) v = Math.Min(v, d[k - w] + 1);
                if (i > 0 && j > 0) v = Math.Min(v, d[k - w - 1] + r2);
                if (i < w - 1 && j > 0) v = Math.Min(v, d[k - w + 1] + r2);
                d[k] = v;
            }
        for (int j = h - 1; j >= 0; j--)
            for (int i = w - 1; i >= 0; i--)
            {
                int k = j * w + i;
                float v = d[k];
                if (i < w - 1) v = Math.Min(v, d[k + 1] + 1);
                if (j < h - 1) v = Math.Min(v, d[k + w] + 1);
                if (i < w - 1 && j < h - 1) v = Math.Min(v, d[k + w + 1] + r2);
                if (i > 0 && j < h - 1) v = Math.Min(v, d[k + w - 1] + r2);
                d[k] = v;
            }
        return d;
    }

    /// <summary>The connected patches (eight-connected) of a mask, largest first, with heights from <paramref name="g"/>.</summary>
    public static List<Patch> Patches(bool[] mask, Grid g)
    {
        int w = g.W, h = g.H;
        var seen = new bool[mask.Length];
        var o = new List<Patch>();
        var stack = new Stack<int>();
        for (int s = 0; s < mask.Length; s++)
        {
            if (!mask[s] || seen[s]) continue;
            int n = 0; double sx = 0, sz = 0; float lo = float.MaxValue, hi = float.MinValue;
            seen[s] = true; stack.Push(s);
            while (stack.Count > 0)
            {
                int k = stack.Pop(), i = k % w, j = k / w;
                n++; sx += g.WorldX(i); sz += g.WorldZ(j);
                if (!float.IsNaN(g.Y[k])) { lo = Math.Min(lo, g.Y[k]); hi = Math.Max(hi, g.Y[k]); }
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int ii = i + di, jj = j + dj;
                        if (ii < 0 || jj < 0 || ii >= w || jj >= h) continue;
                        int q = jj * w + ii;
                        if (mask[q] && !seen[q]) { seen[q] = true; stack.Push(q); }
                    }
            }
            o.Add(new Patch(n, sx / n, sz / n, lo, hi, s));
        }
        o.Sort((p, q) => q.Count.CompareTo(p.Count));
        return o;
    }
}
