using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission.Edit;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// The modern look's cliffs (TerrainSurface's free ground) run as one face along their length, though the samples put a cliff that runs
/// at a slant or a curve a sample at a time: the face's line in plan has no step a sample long (a row of flat facets jogging in and out,
/// M13's road cut), while the drivable floor at its foot stays on the simulation's ground.
/// </summary>
public class CliffFaceTests(ITestOutputHelper log)
{
    private const int Floor = 1000, Rise = 400;   // tenths of a metre: a 40 m cliff over a 100 m floor

    /// <summary>A one-tile map: the floor, and ground 40 m up wherever <paramref name="high"/> says (sample offsets in the tile).</summary>
    private static (TerrainSurface Surf, int Ox, int Oz) Map(Func<int, int, bool> high, TerrainSurface.CliffMethod cliff = TerrainSurface.CliffMethod.Current)
    {
        var p = MapProject.CreateBlank("cliff", "cliff", ".rac", 1, 1, Floor, 40, 40);
        var (r0, _, c0, _) = p.Terrain.Bounds();
        int ox = c0 * 128, oz = r0 * 128;
        for (int z = 0; z < 128; z++)
            for (int x = 0; x < 128; x++)
                p.Terrain.SetHeight(ox + x, oz + z, high(x, z) ? Floor + Rise : Floor);
        // the cars start on the floor: it is drivable, the ground up the cliff is not
        return (new TerrainSurface(p.Terrain, [new Vector2(ox + 10.5f, oz + 120.5f)]) { Cliff = cliff }, ox, oz);
    }

    /// <summary>
    /// Where the drawn face crosses mid-height, in plan, along lines across the cliff every <paramref name="step"/> samples of its length
    /// (<paramref name="along"/>: the point on the cliff's line at t, and its normal toward the high side, in tile samples): the
    /// crossing's offset from that line, metres.
    /// </summary>
    private static List<(double T, double Off)> Crossings(TerrainSurface surf, int ox, int oz, Func<double, (Vector2 P, Vector2 N)> along, double t0, double t1, double step,
        double frac = 0.5)
    {
        var res = new List<(double, double)>();
        double mid = (Floor + Rise * frac) * 0.1;
        for (double t = t0; t <= t1; t += step)
        {
            var (c, n) = along(t);
            Vector3 prev = default;
            for (double s = -4; s <= 4; s += 0.05)
            {
                var q = c + n * (float)s;
                var d = surf.Point(ox + q.X, oz + q.Y, out _);
                if (s > -4 && prev.Y < mid && d.Y >= mid)
                {
                    float f = (float)((mid - prev.Y) / (d.Y - prev.Y));
                    var at = prev + (d - prev) * f;
                    var rel = new Vector2(at.X / 5f - ox, at.Z / 5f - oz) - c;
                    res.Add((t, Vector2.Dot(rel, n) * 5));
                    break;
                }
                prev = d;
            }
        }
        return res;
    }

    /// <summary>
    /// The crossings' steps a sample long: their offsets less a smooth fit (a running mean over a few samples of the cliff's length),
    /// folded by the stair's period, the spread of the folded means (metres): what repeats with every step of the samples.
    /// </summary>
    private static double StairAmplitude(List<(double T, double Off)> c, double period)
    {
        const int bins = 8;
        var sum = new double[bins];
        var cnt = new int[bins];
        for (int i = 0; i < c.Count; i++)
        {
            // the smooth part: the mean over three periods about it
            double m = 0; int k = 0;
            foreach (var (t, o) in c) if (Math.Abs(t - c[i].T) <= 1.5 * period) { m += o; k++; }
            double r = c[i].Off - m / k;
            int b = (int)(((c[i].T % period) + period) % period / period * bins) % bins;
            sum[b] += r; cnt[b]++;
        }
        var means = Enumerable.Range(0, bins).Where(b => cnt[b] > 0).Select(b => sum[b] / cnt[b]).ToList();
        return means.Max() - means.Min();
    }

    public static IEnumerable<object[]> Walls() =>
    [
        ["a sample a row, along one diagonal", 1.0, false],
        ["a sample a row, along the other", 1.0, true],
        ["a sample every second row", 0.5, false],
        ["a sample every second row, mirrored", 0.5, true],
    ];

    public static IEnumerable<object[]> Methods() =>
        from m in new[] { TerrainSurface.CliffMethod.Aniso, TerrainSurface.CliffMethod.Profile }
        from w in new[] { (1.0, false), (1.0, true), (0.5, false), (0.5, true) }
        select new object[] { m, w.Item1, w.Item2 };

    /// <summary>
    /// The two other ways to draw a free cliff (I76_TERRAIN_CLIFF): its outline as smooth as the current way's, and the drop no wider
    /// (its quarter to three-quarter rise, across the cliff, in metres): sharp where the current way's softened face is a slope.
    /// </summary>
    [Theory]
    [MemberData(nameof(Methods))]
    public void TheOtherCliffMethodsKeepTheDropSharpAndTheOutlineSmooth(TerrainSurface.CliffMethod method, double slope, bool mirror)
    {
        int X(int x) => mirror ? 127 - x : x;
        Func<int, int, bool> high = (x, z) => z - 64 >= slope * (X(x) - 64);
        var dir = Vector2.Normalize(new Vector2(mirror ? -1 : 1, (float)slope));
        var n = new Vector2(-dir.Y, dir.X);
        if (n.Y < 0) n = -n;
        Func<double, (Vector2, Vector2)> along = t => (new Vector2(mirror ? 127 - 64 : 64, 64) + dir * (float)t, n);
        double period = slope == 1 ? Math.Sqrt(2) : Math.Sqrt(5);
        (double Jog, double Width) Measure(TerrainSurface.CliffMethod m)
        {
            var (surf, ox, oz) = Map(high, m);
            var mid = Crossings(surf, ox, oz, along, -25, 25, 0.1);
            var lo = Crossings(surf, ox, oz, along, -25, 25, 0.1, 0.25).ToDictionary(c => Math.Round(c.T, 1), c => c.Off);
            var hi = Crossings(surf, ox, oz, along, -25, 25, 0.1, 0.75).ToDictionary(c => Math.Round(c.T, 1), c => c.Off);
            var widths = lo.Keys.Where(hi.ContainsKey).Select(k => hi[k] - lo[k]).Order().ToList();
            return (StairAmplitude(mid, period), widths[widths.Count / 2]);
        }
        var cur = Measure(TerrainSurface.CliffMethod.Current);
        var got = Measure(method);
        log.WriteLine($"{method}, {(slope == 1 ? "a sample a row" : "every second row")}{(mirror ? ", mirrored" : "")}: per-step jog {got.Jog:0.00} m (current {cur.Jog:0.00}), " +
            $"drop width {got.Width:0.00} m (current {cur.Width:0.00})");
        Assert.True(got.Jog < (slope == 1 ? 0.3 : 1.2), $"jog {got.Jog:0.00}");
        Assert.True(got.Width <= cur.Width + 0.5, $"drop {got.Width:0.00} m wide, the current way's {cur.Width:0.00}");
    }

    /// <summary>A straight cliff stepping a sample a row (45°) or every second row, either way: its face's line has no per-sample steps.</summary>
    [Theory]
    [MemberData(nameof(Walls))]
    public void AStairCliffDrawsAsOneFace(string name, double slope, bool mirror)
    {
        // high ground beyond the line z = 64 + slope (x - 64) (mirrored: x -> 127 - x)
        int X(int x) => mirror ? 127 - x : x;
        var (surf, ox, oz) = Map((x, z) => z - 64 >= slope * (X(x) - 64));
        var dir = Vector2.Normalize(new Vector2(mirror ? -1 : 1, (float)slope));
        var n = new Vector2(-dir.Y, dir.X);
        if (n.Y < 0) n = -n;
        Func<double, (Vector2, Vector2)> along = t => (new Vector2(mirror ? 127 - 64 : 64, 64) + dir * (float)t, n);
        var c = Crossings(surf, ox, oz, along, -25, 25, 0.1);
        double period = slope == 1 ? Math.Sqrt(2) : Math.Sqrt(5);
        double amp = StairAmplitude(c, period);
        log.WriteLine($"{name}: {c.Count} crossings, the face's per-step zigzag {amp:0.00} m");
        Assert.True(c.Count > 400, $"{c.Count} crossings");
        // the face drawn from the samples' own outline jogged 1.0-1.1 m with every step of a 45° cliff and 2.4-2.5 m every second row
        Assert.True(amp < (slope == 1 ? 0.3 : 1.2), $"{name}: the face jogs {amp:0.00} m with every step of the samples");
    }

    /// <summary>A cliff round a circle (a mesa 30 samples across): its face is a smooth curve too, drawn each of the three ways.</summary>
    [Theory]
    [InlineData(TerrainSurface.CliffMethod.Current)]
    [InlineData(TerrainSurface.CliffMethod.Aniso)]
    [InlineData(TerrainSurface.CliffMethod.Profile)]
    public void ACurvedCliffDrawsAsOneFace(TerrainSurface.CliffMethod method)
    {
        const double r = 15;
        var (surf, ox, oz) = Map((x, z) => (x - 64) * (x - 64) + (z - 64) * (z - 64) <= r * r, method);
        Func<double, (Vector2, Vector2)> along = t =>
        {
            double a = t / r;
            var n = new Vector2((float)Math.Cos(a), (float)Math.Sin(a));
            return (new Vector2(64, 64) + n * (float)r, -n);   // toward the high side: inward
        };
        var c = Crossings(surf, ox, oz, along, 0, 2 * Math.PI * r, 0.1);
        // a circle through a grid steps at no fixed period: the spread of the offsets from their running mean
        double worst = 0;
        foreach (var (t, o) in c)
        {
            double m = c.Where(q => Math.Abs(q.T - t) <= 2).Average(q => q.Off);
            worst = Math.Max(worst, Math.Abs(o - m));
        }
        log.WriteLine($"circle r {r}, {method}: {c.Count} crossings, worst off its running mean {worst:0.00} m");
        // the lean-back cone read from the samples (16 neighbours, interpolated between them) put it 4.7 m off; what is left is the
        // relief's own wander (no step repeats, as the straight cliffs' folded offsets show)
        Assert.True(worst < 3.5, $"the face jogs {worst:0.00} m off its line");
    }

    /// <summary>The drivable floor beside the cliffs: about the spawn on the simulation's ground within the tolerance, as before, the rest within the bound.</summary>
    [Fact]
    public void TheFloorAtTheirFootStaysOnTheSimulationsGround()
    {
        var (surf, ox, oz) = Map((x, z) => z - 64 >= 0.5 * (x - 64) || (x - 30) * (x - 30) + (z - 30) * (z - 30) <= 100);
        double worst = 0, worstFree = 0; int cells = 0, held = 0;
        for (int z = 0; z < 127; z++)
            for (int x = 0; x < 127; x++)
            {
                if (!surf.Open(ox + x, oz + z)) continue;
                cells++;
                bool strict = surf.Strict(ox + x, oz + z);
                if (strict) held++;
                for (double v = 0; v <= 1; v += 0.25)
                    for (double u = 0; u <= 1; u += 0.25)
                    {
                        double d = Math.Abs(surf.Point(ox + x + u, oz + z + v, out _).Y - surf.Bilinear(ox + x + u, oz + z + v));
                        if (strict) worst = Math.Max(worst, d); else if (surf.Flat(ox + x, oz + z) && surf.Rim(ox + x + u, oz + z + v) == 0) worstFree = Math.Max(worstFree, d);
                    }
            }
        log.WriteLine($"{cells} open cells, {held} held: worst {worst:0.0000} m; the rest worst {worstFree:0.000} m");
        Assert.True(cells > 5000 && held > 10);
        Assert.True(worst <= TerrainSurface.Tolerance + 1e-6, $"{worst}");
        Assert.True(worstFree <= TerrainSurface.Gap + 1e-4, $"{worstFree}");
    }
}
