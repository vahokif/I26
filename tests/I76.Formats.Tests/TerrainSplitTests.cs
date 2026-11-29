using I76.Formats.Assembly;
using Xunit;

namespace I76.Formats.Tests;

/// <summary>
/// The modern look's terrain triangulation (TerrainSplit): each 5 m cell folds along the ground's features whichever way they run, so
/// a ridge, a gully or a stepped canyon wall along one diagonal is drawn as its mirror image along the other (one fixed diagonal drew
/// one of the two as a saw), and the levels of detail still nest.
/// </summary>
public class TerrainSplitTests
{
    private static int FloorDiv(int a, int b) => (int)Math.Floor((double)a / b);

    /// <summary>The 5 m triangles' height at sample point (fx, fz) over the samples <paramref name="h"/>: split by the plan, or all along (i+1, j)–(i, j+1).</summary>
    private static double Drawn(Func<int, int, double> h, double fx, double fz, bool fixedSplit = false)
    {
        int i = (int)Math.Floor(fx), j = (int)Math.Floor(fz);
        double u = fx - i, v = fz - j;
        double a = h(i, j), b = h(i + 1, j), c = h(i, j + 1), d = h(i + 1, j + 1);
        bool main = !fixedSplit && TerrainSplit.Main(TerrainSplit.Plan(h, FloorDiv(i, 4), FloorDiv(j, 4)), 2, fx, fz);
        if (main) return v >= u ? a + (c - a) * v + (d - c) * u : a + (b - a) * u + (d - b) * v;
        return u + v <= 1 ? a + (b - a) * u + (c - a) * v : d + (c - d) * (1 - u) + (b - d) * (1 - v);
    }

    // ground with a feature along the main diagonal (x = z); its mirror (x -> -x) has it along the other one
    private static readonly (string Name, Func<int, int, double> H)[] Grounds =
    [
        ("a ridge falling along its crest", (x, z) => 40 - 3 * Math.Abs(x - z) - 0.6 * (x + z)),
        ("a gully falling along its floor", (x, z) => 20 + 2.5 * Math.Abs(x - z) - 1.1 * (x + z)),
        ("a canyon wall stepping a sample a row", (x, z) => z >= x ? 62 : 47),
        ("a canyon wall stepping a sample every third row", (x, z) => 3 * z >= x ? 58.5 : 46 + 0.2 * z),
        ("a mesa's corner", (x, z) => x + z >= 3 && x - z <= 5 ? 75 : 50 - 0.3 * x),
    ];

    [Fact]
    public void AFeatureAlongEitherDiagonalIsDrawnAsTheOthersMirrorImage()
    {
        foreach (var (name, h) in Grounds)
        {
            Func<int, int, double> m = (x, z) => h(-x, z);
            double worst = 0, worstFixed = 0;
            for (double fz = -12; fz <= 12; fz += 0.125)
                for (double fx = -12; fx <= 12; fx += 0.125)
                {
                    worst = Math.Max(worst, Math.Abs(Drawn(h, fx, fz) - Drawn(m, -fx, fz)));
                    worstFixed = Math.Max(worstFixed, Math.Abs(Drawn(h, fx, fz, true) - Drawn(m, -fx, fz, true)));
                }
            Assert.True(worst < 1e-9, $"{name}: the mirror image is drawn {worst:0.000} m off the original");
            Assert.True(worstFixed > 0.5, $"{name}: one diagonal everywhere drew both alike ({worstFixed:0.000} m)");
        }
    }

    [Fact]
    public void ARidgeOrGullyIsDrawnWithoutSaggingAlongItsLine()
    {
        foreach (var (name, h) in Grounds.Take(2))
            foreach (bool mirror in new[] { false, true })
            {
                Func<int, int, double> g = mirror ? (x, z) => h(-x, z) : h;
                double worst = 0;
                for (double t = -12; t <= 12; t += 0.0625)
                {
                    // the line, and its height between the samples on it (linear: they lie on a straight crest)
                    double fx = mirror ? -t : t, ft = Math.Floor(t);
                    double lo = g(mirror ? -(int)ft : (int)ft, (int)ft), hi = g(mirror ? -(int)ft - 1 : (int)ft + 1, (int)ft + 1);
                    worst = Math.Max(worst, Math.Abs(Drawn(g, fx, t) - (lo + (hi - lo) * (t - ft))));
                }
                Assert.True(worst < 1e-9, $"{name}{(mirror ? ", mirrored" : "")}: the line is drawn {worst:0.000} m off");
            }
    }

    /// <summary>Every cell of a stepped rim with three corners up has a whole triangle on top, whichever way the rim steps: a chamfer, not a notch.</summary>
    [Fact]
    public void AStairCaseRimIsChamferedEitherWay()
    {
        foreach (var (name, h) in Grounds.Skip(2))
            foreach (bool mirror in new[] { false, true })
            {
                Func<int, int, double> g = mirror ? (x, z) => h(-x, z) : h;
                int cells = 0;
                for (int j = -10; j < 10; j++)
                    for (int i = -10; i < 10; i++)
                    {
                        double a = g(i, j), b = g(i + 1, j), c = g(i, j + 1), d = g(i + 1, j + 1);
                        double hi = Math.Max(Math.Max(a, b), Math.Max(c, d)), lo = Math.Min(Math.Min(a, b), Math.Min(c, d));
                        if (hi - lo < 5) continue;
                        double[] k = [a, b, c, d];
                        int up = k.Count(q => q > (hi + lo) / 2);
                        if (up != 3) continue;
                        cells++;
                        bool main = TerrainSplit.Main(TerrainSplit.Plan(g, FloorDiv(i, 4), FloorDiv(j, 4)), 2, i + 0.5, j + 0.5);
                        // the low corner is off the fold: the two corners the fold leaves out are the triangles' tips
                        int low = Array.FindIndex(k, q => q <= (hi + lo) / 2);
                        bool onFold = main ? low is 0 or 3 : low is 1 or 2;
                        Assert.False(onFold, $"{name}{(mirror ? ", mirrored" : "")}: cell ({i}, {j}) folds through its low corner, a notch in the rim");
                    }
                Assert.True(cells >= 4, $"{name}: {cells} rim cells");
            }
    }

    /// <summary>The finer quads a coarser quad's diagonal passes through fold along it (what lets the levels morph into each other).</summary>
    [Fact]
    public void QuadsOnTheirParentsDiagonalFoldAlongIt()
    {
        var rng = new Random(5);
        var heights = new double[40 * 40];
        for (int i = 0; i < heights.Length; i++) heights[i] = rng.NextDouble() * 30;
        double H(int x, int z) => heights[(z + 8) * 40 + x + 8];
        for (int bz = -1; bz <= 4; bz++)
            for (int bx = -1; bx <= 4; bx++)
            {
                int plan = TerrainSplit.Plan(H, bx, bz);
                for (int level = 2; level <= 3; level++)
                {
                    double q = 1 << (level - 2);
                    for (int j = 0; j < 4 >> (level - 2); j++)
                        for (int i = 0; i < 4 >> (level - 2); i++)
                        {
                            double fx = bx * 4 + (i + 0.5) * q, fz = bz * 4 + (j + 0.5) * q;
                            bool parent = TerrainSplit.Main(plan, level + 1, fx, fz), own = TerrainSplit.Main(plan, level, fx, fz);
                            bool on = parent ? (i & 1) == (j & 1) : (i & 1) != (j & 1);
                            if (on) Assert.Equal(parent, own);
                        }
                }
                // and the finer levels take their 5 m cell's
                for (double fz = bz * 4 + 0.1; fz < bz * 4 + 4; fz += 0.25)
                    for (double fx = bx * 4 + 0.1; fx < bx * 4 + 4; fx += 0.25)
                        Assert.Equal(TerrainSplit.Main(plan, 2, fx, fz), TerrainSplit.Main(plan, 0, fx, fz));
            }
    }

    /// <summary>Level ground and planes keep the old diagonal: nothing changes where nothing could be seen to.</summary>
    [Fact]
    public void APlaneKeepsTheOldDiagonal()
    {
        foreach (Func<int, int, double> h in new Func<int, int, double>[] { (x, z) => 30, (x, z) => 30 + 0.4 * x - 0.7 * z, (x, z) => 30 + 2 * (x + z) })
            for (int b = -2; b <= 2; b++)
                Assert.Equal(0, TerrainSplit.Plan(h, b, -b));
    }
}
