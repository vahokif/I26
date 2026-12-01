namespace I76.Formats.Assembly;

/// <summary>
/// Which diagonal each quad of the modern look's terrain meshes (TerrainLodMesh) folds along, on Smooth Terrain's surface (the
/// classic surface's, <see cref="ITerrainSurface.Folds"/> false, all fold along (i+1, j)–(i, j+1)).
///
/// One diagonal everywhere drew every wall and ridge that crosses it as a saw: where a canyon wall steps from sample to sample,
/// each 5 m cell with one corner off the wall folds through that corner, a tooth one sample wide, while walls running the other
/// way were chamfered cleanly; a ridge or a gully along the other diagonal sagged at every cell's middle. Here a 5 m cell folds
/// along the diagonal whose midpoint lies nearer the ground's middle there (a cubic through the 4×4 samples about the cell: along
/// a ridge or a gully, whichever way it runs) and, as the 1997 look's cells do (<see cref="TerrainTriangles"/>), along the
/// one whose ends are nearer in height where the cell is not a plane (a stepped rim is chamfered: there the cubic cannot tell).
/// Read on the needle-filtered samples.
///
/// The levels of detail must still nest: a finer level morphs into the next coarser one's shape (TerrainLodMesh), so the finer
/// quads that a coarser quad's diagonal passes through have to fold along it. The decisions are made per 20 m block (a quad of
/// the coarsest level, 4×4 cells), from the 5 m cells up: each 10 m quad takes the diagonal that overrides the least of what its
/// cells want, each 20 m quad likewise over its 10 m quads; then from the top down a quad on its parent's diagonal takes the
/// parent's, the rest keep their own. The 1.25 and 2.5 m quads take their 5 m cell's diagonal. A block's decisions depend only on
/// the samples within a sample of it, so every chunk and every level reads the same.
/// </summary>
public static class TerrainSplit
{
    /// <summary>Samples along a block's side (the coarsest level's quad).</summary>
    public const int Block = 4;

    /// <summary>How much a cell's corners (the ends-nearer rule, on its non-planar part) count against its middle's fit.</summary>
    public const double CornerWeight = 0.4;

    /// <summary>
    /// How much the quad with corners a (i, j), b (i+1, j), c (i, j+1), d (i+1, j+1) wants its main diagonal a–d (&gt; 0) over
    /// b–c (&lt; 0), metres; <paramref name="mid"/> is the ground's height at its middle.
    /// </summary>
    public static double Want(double a, double b, double c, double d, double mid)
    {
        double fit = Math.Abs((b + c) * 0.5 - mid) - Math.Abs((a + d) * 0.5 - mid);
        // the ends-nearer rule, no more than the cell's twist: a plane folds the same either way
        double ends = Math.Abs(b - c) - Math.Abs(a - d), twist = Math.Abs(a + d - b - c);
        double w = fit + CornerWeight * Math.Sign(ends) * Math.Min(Math.Abs(ends), twist);
        return Math.Abs(w) < 1e-4 ? 0 : w;   // a plane's rounding is no preference
    }

    /// <summary>
    /// The decisions for one block: bit (z·4 + x) of the low 16 the 5 m cell (x, z) of the block, bits 16-19 the 10 m quads
    /// (bit 16 + z·2 + x), bit 20 the 20 m quad; a set bit folds along (i, j)–(i+1, j+1), a clear one along (i+1, j)–(i, j+1).
    /// <paramref name="h"/> gives the height of sample (sx, sz) in metres.
    /// </summary>
    public static int Plan(Func<int, int, double> h, int bx, int bz)
    {
        int ox = bx * Block - 1, oz = bz * Block - 1;
        Span<double> s = stackalloc double[W * W];
        for (int z = 0; z < W; z++)
            for (int x = 0; x < W; x++)
                s[z * W + x] = h(ox + x, oz + z);
        return Plan(s);
    }

    /// <summary>The block plan from a surface's samples (its needle-filtered heights); 0 (every quad along (i+1, j)–(i, j+1)) for a surface that does not fold (<see cref="ITerrainSurface.Folds"/>).</summary>
    public static int Plan(ITerrainSurface surf, int bx, int bz)
    {
        if (!surf.Folds) return 0;
        int ox = bx * Block - 1, oz = bz * Block - 1;
        Span<double> s = stackalloc double[W * W];
        for (int z = 0; z < W; z++)
            for (int x = 0; x < W; x++)
                s[z * W + x] = surf.Sample(ox + x, oz + z);
        return Plan(s);
    }

    private const int W = Block + 3;   // a block's samples and one about

    /// <summary>The plan from the W×W samples from one before the block's corner.</summary>
    private static int Plan(ReadOnlySpan<double> s)
    {
        // sample (x, z) of the block
        static double S(ReadOnlySpan<double> s, int x, int z) => s[(z + 1) * W + x + 1];
        // Catmull-Rom's middle of each cell over the 4×4 samples about it: along the rows, then down the columns
        Span<double> row = stackalloc double[W * 4];
        for (int z = 0; z < W; z++)
            for (int x = 0; x < 4; x++)
            {
                int k = z * W + x;
                row[z * 4 + x] = (9 * (s[k + 1] + s[k + 2]) - s[k] - s[k + 3]) / 16;
            }
        Span<double> w2 = stackalloc double[16];
        for (int z = 0; z < 4; z++)
            for (int x = 0; x < 4; x++)
            {
                double mid = (9 * (row[(z + 1) * 4 + x] + row[(z + 2) * 4 + x]) - row[z * 4 + x] - row[(z + 3) * 4 + x]) / 16;
                w2[z * 4 + x] = Want(S(s, x, z), S(s, x + 1, z), S(s, x, z + 1), S(s, x + 1, z + 1), mid);
            }
        // a coarser quad's own corners, for a tie between its children (no middle: the ends-nearer rule alone)
        double Own(ReadOnlySpan<double> s, int x, int z, int step)
        {
            double a = S(s, x, z), b = S(s, x + step, z), c = S(s, x, z + step), d = S(s, x + step, z + step);
            return Want(a, b, c, d, (a + b + c + d) * 0.25);
        }
        // a parent's preference: what the other diagonal would override of its children's wants less what its main one would
        // (main passes through children 00 and 11, the other through 10 and 01); its own corners decide a tie
        static double Vote(double c00, double c10, double c01, double c11, double own)
        {
            double main = Math.Max(0, -c00) + Math.Max(0, -c11), other = Math.Max(0, c10) + Math.Max(0, c01);
            double v = other - main;
            return v != 0 ? v : own;
        }
        Span<double> w3 = stackalloc double[4];
        for (int z = 0; z < 2; z++)
            for (int x = 0; x < 2; x++)
            {
                int c = z * 2 * 4 + x * 2;
                w3[z * 2 + x] = Vote(w2[c], w2[c + 1], w2[c + 4], w2[c + 5], Own(s, x * 2, z * 2, 2));
            }
        bool top = Vote(w3[0], w3[1], w3[2], w3[3], Own(s, 0, 0, 4)) > 0;
        // from the top down: the quads on the parent's diagonal fold along it
        int plan = top ? 1 << 20 : 0;
        for (int q = 0; q < 4; q++)
        {
            int x = q & 1, z = q >> 1;
            bool on = top ? x == z : x != z;
            bool m3 = on ? top : w3[q] > 0;
            if (m3) plan |= 1 << (16 + q);
            for (int k = 0; k < 4; k++)
            {
                int cx = k & 1, cz = k >> 1, cell = (z * 2 + cz) * 4 + x * 2 + cx;
                bool on2 = m3 ? cx == cz : cx != cz;
                if (on2 ? m3 : w2[cell] > 0) plan |= 1 << cell;
            }
        }
        return plan;
    }

    /// <summary>
    /// Whether the quad of level <paramref name="level"/> (0: 1.25 m, 1: 2.5 m, 2: 5 m, 3: 10 m, 4: 20 m) holding sample point
    /// (fx, fz) folds along its main diagonal, (i, j)–(i+1, j+1), from its block's <paramref name="plan"/>.
    /// </summary>
    public static bool Main(int plan, int level, double fx, double fz)
    {
        double ux = fx - Math.Floor(fx / Block) * Block, uz = fz - Math.Floor(fz / Block) * Block;   // within the block, 0..4
        return level switch
        {
            <= 2 => (plan >> (Math.Min(3, (int)uz) * 4 + Math.Min(3, (int)ux)) & 1) != 0,
            3 => (plan >> (16 + Math.Min(1, (int)(uz / 2)) * 2 + Math.Min(1, (int)(ux / 2))) & 1) != 0,
            _ => (plan >> 20 & 1) != 0,
        };
    }

    /// <summary>
    /// The plans for a window of whole blocks (corner and size in samples, multiples of <see cref="Block"/>), and
    /// <see cref="Main"/> over it by a level's quad index.
    /// </summary>
    public sealed class Window
    {
        private readonly int _x0, _z0, _n;
        private readonly int[] _plans;

        public Window(ITerrainSurface surf, int x0, int z0, int size)
        {
            if (x0 % Block != 0 || z0 % Block != 0 || size % Block != 0) throw new ArgumentException("a window of whole blocks");
            (_x0, _z0, _n) = (x0, z0, size / Block);
            _plans = new int[_n * _n];
            if (!surf.Folds) return;   // the classic surface: every plan 0, one diagonal everywhere
            // the window's samples and one about, read once
            int g = size + 3;
            var grid = new double[g * g];
            for (int z = 0; z < g; z++)
                for (int x = 0; x < g; x++)
                    grid[z * g + x] = surf.Sample(x0 - 1 + x, z0 - 1 + z);
            Span<double> s = stackalloc double[W * W];
            for (int j = 0; j < _n; j++)
                for (int i = 0; i < _n; i++)
                {
                    for (int z = 0; z < W; z++)
                        grid.AsSpan((j * Block + z) * g + i * Block, W).CopyTo(s.Slice(z * W, W));
                    _plans[j * _n + i] = Plan(s);
                }
        }

        /// <summary>Whether quad (i, j) of level <paramref name="level"/>'s grid over the window folds along (i, j)–(i+1, j+1).</summary>
        public bool Main(int level, int i, int j)
        {
            double q = level >= 2 ? 1 << (level - 2) : 1.0 / (1 << (2 - level));   // samples a quad
            double fx = (i + 0.5) * q, fz = (j + 0.5) * q;
            int bi = (int)(fx / Block), bj = (int)(fz / Block);
            return TerrainSplit.Main(_plans[bj * _n + bi], level, _x0 + fx, _z0 + fz);
        }
    }
}
