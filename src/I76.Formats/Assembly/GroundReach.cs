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
        gentle = stand;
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
    public readonly record struct Patch(int Count, double X, double Z, float Low, float High)
    {
        /// <summary>Its area, square metres.</summary>
        public double Area => Count * Step * Step;
    }

    /// <summary>What one surface reaches that the other does not (beyond <see cref="Tolerance"/>), both ways.</summary>
    public sealed record Result(long Original, long Drawn, long Gained, long Lost, List<Patch> GainedPatches, List<Patch> LostPatches, bool[] GainedMask, bool[] LostMask);

    /// <summary>Fills both grids from the same seeds and links, and compares.</summary>
    public static Result Compare(Grid original, Grid drawn, IReadOnlyList<Vector2> seeds, IReadOnlyList<(Vector3 A, Vector3 B)>? links = null)
    {
        // only where both have ground (the drawn chunks reach a vertex past a map's last sample)
        var dy = (float[])drawn.Y.Clone();
        for (int k = 0; k < dy.Length; k++) if (float.IsNaN(original.Y[k])) dy[k] = float.NaN;
        drawn = new Grid(drawn.X0, drawn.Z0, drawn.W, drawn.H, dy);
        var a = Fill(original, seeds, links);
        var b = Fill(drawn, seeds, links);
        var gained = Beyond(b, a, original.W, original.H);
        var lost = Beyond(a, b, original.W, original.H);
        return new Result(a.LongCount(v => v), b.LongCount(v => v), gained.LongCount(v => v), lost.LongCount(v => v),
            Patches(gained, drawn), Patches(lost, original), gained, lost);
    }

    /// <summary>The vertices of <paramref name="mine"/> further than <see cref="Tolerance"/> from every vertex of <paramref name="other"/>.</summary>
    public static bool[] Beyond(bool[] mine, bool[] other, int w, int h)
    {
        // a chamfer distance from the other's vertices (1 and √2), two passes
        var d = new float[mine.Length];
        const float big = 1e6f, r2 = 1.41421356f;
        for (int k = 0; k < d.Length; k++) d[k] = other[k] ? 0 : big;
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
        var o = new bool[mine.Length];
        for (int k = 0; k < o.Length; k++) o[k] = mine[k] && d[k] > Tolerance + 1e-3f;
        return o;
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
            o.Add(new Patch(n, sx / n, sz / n, lo, hi));
        }
        o.Sort((p, q) => q.Count.CompareTo(p.Count));
        return o;
    }
}
