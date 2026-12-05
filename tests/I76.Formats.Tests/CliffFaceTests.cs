using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Mission.Edit;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// Smooth Terrain's cliffs (TerrainSurface): straight, and no easier or harder to climb than the original's. Synthetic walls of 3, 8, 20
/// and 100 m, straight along the grid, at a slant (a sample every row, every second, every third, two rows a sample), round a mesa
/// and round a pit: on the drawn ground a car reaches nothing the original's grid does not and is kept from nothing it reaches there
/// (<see cref="GroundReach"/>); the face is as steep as the original's whatever the wall's height; and the outline of a wall at a
/// slant or round a curve runs smooth in plan, though the samples step it a sample at a time.
/// </summary>
public class CliffFaceTests(ITestOutputHelper log)
{
    private const int Floor = 1000;   // tenths of a metre: a 100 m floor

    /// <summary>A one-tile map: the floor, and ground <paramref name="rise"/> (tenths of a metre) up wherever <paramref name="high"/> says (sample offsets in the tile).</summary>
    private static (TerrainTiles Tiles, TerrainSurface Surf, DrawnGround Ground, int Ox, int Oz) Map(Func<int, int, bool> high, int rise, Vector2 seed)
    {
        var p = MapProject.CreateBlank("cliff", "cliff", ".rac", 1, 1, Floor, 40, 40);
        var (r0, _, c0, _) = p.Terrain.Bounds();
        int ox = c0 * 128, oz = r0 * 128;
        for (int z = 0; z < 128; z++)
            for (int x = 0; x < 128; x++)
                p.Terrain.SetHeight(ox + x, oz + z, high(x, z) ? Floor + rise : Floor);
        var surf = new TerrainSurface(p.Terrain, [new Vector2(ox, oz) + seed]);
        return (p.Terrain, surf, new DrawnGround(surf, p.Terrain), ox, oz);
    }

    /// <summary>The shapes: high ground where the function says, and where a car starts (on the floor; in the pit, its bottom).</summary>
    private static (Func<int, int, bool> High, Vector2 Seed) Shape(string shape) => shape switch
    {
        "straight" => ((x, z) => z >= 64, new(64.5f, 20.5f)),
        "slant 1" => ((x, z) => z - 64 >= x - 64, new(100.5f, 20.5f)),
        "slant 1/2" => ((x, z) => 2 * (z - 64) >= x - 64, new(100.5f, 20.5f)),
        "slant 1/3" => ((x, z) => 3 * (z - 64) >= x - 64, new(100.5f, 20.5f)),
        "slant 2" => ((x, z) => z - 64 >= 2 * (x - 64), new(100.5f, 20.5f)),
        "mesa" => ((x, z) => (x - 64) * (x - 64) + (z - 64) * (z - 64) <= 20 * 20, new(10.5f, 10.5f)),
        _ => ((x, z) => (x - 64) * (x - 64) + (z - 64) * (z - 64) > 20 * 20, new(64.5f, 64.5f)),
    };

    public static TheoryData<string, int> Walls()
    {
        var d = new TheoryData<string, int>();
        foreach (var s in new[] { "straight", "slant 1", "slant 1/2", "slant 1/3", "slant 2", "mesa", "pit" })
            foreach (int h in new[] { 30, 80, 200, 1000 })
                d.Add(s, h);
        return d;
    }

    /// <summary>
    /// From the floor (or the pit's bottom) a car reaches on the drawn ground what it reaches on the original's, give or take a sample at
    /// the edge: a 3 m wall it climbs on the samples (straight up a grid line it is a 31° ramp) it climbs here; one it cannot it cannot.
    /// </summary>
    [Theory]
    [MemberData(nameof(Walls))]
    public void ACarReachesWhatItReachesOnTheOriginal(string shape, int rise)
    {
        var (high, seed) = Shape(shape);
        var (tiles, _, ground, ox, oz) = Map(high, rise, seed);
        var rect = (ox, oz, 128, 128);
        var og = GroundReach.Original(tiles, rect);
        var dg = GroundReach.Drawn(ground, rect);
        var r = GroundReach.Compare(og, dg, [new Vector2(ox, oz) + seed]);
        double a = GroundReach.Step * GroundReach.Step;
        log.WriteLine($"{shape}, {rise / 10.0} m: reached {r.Original * a:0} m² on the original, {r.Drawn * a:0} m² drawn; gained {r.Gained * a:0} m², lost {r.Lost * a:0} m²"
            + string.Concat(r.GainedPatches.Concat(r.LostPatches).Take(4).Select(q => $"  {q.Area:0} m² at {q.X / 5 - ox:0.0},{q.Z / 5 - oz:0.0} [{q.Low:0.0}-{q.High:0.0}]")));
        Assert.Equal(0, r.Gained);
        Assert.Equal(0, r.Lost);
    }

    /// <summary>
    /// Where the drawn ground (the finest level's triangles, as the cars meet it) crosses <paramref name="frac"/> of the wall's height, in
    /// plan, along lines across the wall every <paramref name="step"/> samples of its length (<paramref name="along"/>: the point on the
    /// wall's line at t, and its normal toward the high side, in tile samples): the crossing's offset from that line, metres.
    /// </summary>
    private static List<(double T, double Off)> Crossings(DrawnGround g, int ox, int oz, int rise, Func<double, (Vector2 P, Vector2 N)> along,
        double t0, double t1, double step, double frac = 0.5)
    {
        var res = new List<(double, double)>();
        double mid = (Floor + rise * frac) * 0.1;
        for (double t = t0; t <= t1; t += step)
        {
            var (c, n) = along(t);
            double prevS = 0, prevY = 0;
            for (double s = -4; s <= 4; s += 0.02)
            {
                var q = c + n * (float)s;
                g.TryQuery((ox + q.X) * 5, (oz + q.Y) * 5, out float y, out _);
                if (s > -4 && prevY < mid && y >= mid)
                {
                    double f = (mid - prevY) / (y - prevY);
                    res.Add((t, (prevS + (s - prevS) * f) * 5));
                    break;
                }
                (prevS, prevY) = (s, y);
            }
        }
        return res;
    }

    /// <summary>
    /// The crossings' steps a sample long: their offsets less a smooth fit (the mean over three periods about each), folded by the
    /// stair's period, the spread of the folded means (metres): what repeats with every step of the samples.
    /// </summary>
    private static double StairAmplitude(List<(double T, double Off)> c, double period)
    {
        const int bins = 8;
        var sum = new double[bins];
        var cnt = new int[bins];
        for (int i = 0; i < c.Count; i++)
        {
            double m = 0; int k = 0;
            foreach (var (t, o) in c) if (Math.Abs(t - c[i].T) <= 1.5 * period) { m += o; k++; }
            double r = c[i].Off - m / k;
            int b = (int)(((c[i].T % period) + period) % period / period * bins) % bins;
            sum[b] += r; cnt[b]++;
        }
        var means = Enumerable.Range(0, bins).Where(b => cnt[b] > 0).Select(b => sum[b] / cnt[b]).ToList();
        return means.Max() - means.Min();
    }

    public static TheoryData<int, int, int> Slants()
    {
        var d = new TheoryData<int, int, int>();
        foreach (var (p, q) in new[] { (1, 1), (1, 2), (1, 3), (2, 1) })
            foreach (int h in new[] { 30, 80, 200, 1000 })
                d.Add(p, q, h);
        return d;
    }

    /// <summary>
    /// A wall at a slant (<paramref name="p"/> rows a sample across every <paramref name="q"/>): the drawn face's line in plan has no step a
    /// sample long (the samples' own outline jogs 1.1 m with every step of a 45° wall, 2.4 m every second row), and the face (its quarter
    /// to three-quarter height, across the wall) is a few metres wide whatever the wall's height.
    /// </summary>
    [Theory]
    [MemberData(nameof(Slants))]
    public void AWallAtASlantRunsSmoothAndRisesSharply(int p, int q, int rise)
    {
        Func<int, int, bool> high = (x, z) => q * (z - 64) >= p * (x - 64);
        var (_, _, g, ox, oz) = Map(high, rise, new(100.5f, 20.5f));
        var dir = Vector2.Normalize(new Vector2(q, p));
        var n = new Vector2(-dir.Y, dir.X);
        Func<double, (Vector2, Vector2)> along = t => (new Vector2(64, 64) + dir * (float)t, n);
        double period = Math.Sqrt(p * p + q * q);
        var mid = Crossings(g, ox, oz, rise, along, -25, 25, 0.05);
        var lo = Crossings(g, ox, oz, rise, along, -25, 25, 0.05, 0.25).ToDictionary(c => Math.Round(c.T, 2), c => c.Off);
        var hi = Crossings(g, ox, oz, rise, along, -25, 25, 0.05, 0.75).ToDictionary(c => Math.Round(c.T, 2), c => c.Off);
        var widths = lo.Keys.Where(hi.ContainsKey).Select(k => hi[k] - lo[k]).Order().ToList();
        double jog = StairAmplitude(mid, period), width = widths[widths.Count / 2];
        log.WriteLine($"slant {p}/{q}, {rise / 10.0} m: {mid.Count} crossings, the outline jogs {jog:0.00} m per step; the face {width:0.00} m wide");
        Assert.True(mid.Count > 900, $"{mid.Count} crossings");
        Assert.True(jog <= 0.1, $"the outline jogs {jog:0.00} m with every step of the samples");
        Assert.True(width < 3, $"the face is {width:0.00} m wide");
    }

    /// <summary>
    /// A cliff round a circle (a mesa 40 samples across): its outline is a smooth curve too, off its running mean (over 4 samples of
    /// its length) by little; where the circle runs nearly along the grid the samples step it once in up to six, which the straightening
    /// draws as a gentle wave, not a step (it runs a metre or so further in there than across the grid's diagonals: off round, logged).
    /// </summary>
    [Fact]
    public void ACurvedCliffRunsSmooth()
    {
        const double r = 20;
        var (_, _, g, ox, oz) = Map((x, z) => (x - 64) * (x - 64) + (z - 64) * (z - 64) <= r * r, 200, new(10.5f, 10.5f));
        Func<double, (Vector2, Vector2)> along = t =>
        {
            double a = t / r;
            var nn = new Vector2((float)Math.Cos(a), (float)Math.Sin(a));
            return (new Vector2(64, 64) + nn * (float)r, -nn);   // toward the high side: inward
        };
        var c = Crossings(g, ox, oz, 200, along, 0, 2 * Math.PI * r, 0.1);
        double worst = 0;
        foreach (var (t, o) in c)
        {
            double m = c.Where(q => Math.Abs(q.T - t) <= 2).Average(q => q.Off);
            worst = Math.Max(worst, Math.Abs(o - m));
        }
        double mean = c.Average(q => q.Off), round = c.Max(q => Math.Abs(q.Off - mean));
        log.WriteLine($"circle r {r}: {c.Count} crossings, worst off its running mean {worst:0.00} m; off round {round:0.00} m");
        Assert.True(worst <= 0.3, $"the outline jogs {worst:0.00} m off its line");
    }

    /// <summary>
    /// The floor at a wall's foot: about the spawn on the simulation's ground within the tolerance, the rest of the drivable ground
    /// within the bound but for the samples' steps at the walls' feet (two samples about), which the straightened faces fill.
    /// </summary>
    [Fact]
    public void TheFloorAtTheirFootStaysOnTheSimulationsGround()
    {
        Func<int, int, bool> high = (x, z) => 2 * (z - 64) >= x - 64 || (x - 30) * (x - 30) + (z - 30) * (z - 30) <= 100;
        var (_, surf, _, ox, oz) = Map(high, 400, new(10.5f, 120.5f));
        bool Near(int x, int z)
        {
            bool hi = false, lo = false;
            for (int dz = -2; dz <= 3; dz++) for (int dx = -2; dx <= 3; dx++) if (high(x + dx, z + dz)) hi = true; else lo = true;
            return hi && lo;
        }
        double worst = 0, worstFree = 0; int cells = 0, held = 0;
        for (int z = 0; z < 127; z++)
            for (int x = 0; x < 127; x++)
            {
                if (!surf.Open(ox + x, oz + z) || Near(x, z)) continue;
                cells++;
                bool strict = surf.Strict(ox + x, oz + z);
                if (strict) held++;
                for (double v = 0; v <= 1; v += 0.25)
                    for (double u = 0; u <= 1; u += 0.25)
                    {
                        double d = Math.Abs(surf.Point(ox + x + u, oz + z + v, out _).Y - surf.Bilinear(ox + x + u, oz + z + v));
                        if (strict) worst = Math.Max(worst, d); else worstFree = Math.Max(worstFree, d);
                    }
            }
        log.WriteLine($"{cells} drivable cells, {held} held: worst {worst:0.0000} m; the rest worst {worstFree:0.000} m");
        Assert.True(cells > 5000 && held > 5);
        Assert.True(worst <= TerrainSurface.Tolerance + 1e-6, $"{worst}");
        Assert.True(worstFree <= TerrainSurface.Gap + 1e-4, $"{worstFree}");
    }
}
