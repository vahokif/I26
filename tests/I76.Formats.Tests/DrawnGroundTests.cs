using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// The modern look's drawn ground as the simulation stands on it with Smooth Terrain (<see cref="DrawnGround"/>): the same
/// bits on every machine, the highest drawn triangle over a point, and the cars' roads where the original has them.
/// </summary>
public class DrawnGroundTests(ITestOutputHelper log)
{
    private static (MissionWorld W, DrawnGround G, Vector2 Spawn) Load(string mission)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);
        return (w, new DrawnGround(TerrainSurface.ForWorld(w), w.Terrain), TerrainSurface.Spawns(w)[0] * (float)TerrainSurface.Spacing);
    }

    private static IEnumerable<(int, int)> About(Vector2 at, int r = 1)
    {
        int cx = (int)Math.Floor(at.X / 160), cz = (int)Math.Floor(at.Y / 160);
        for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++)
                yield return (cx + dx, cz + dz);
    }

    /// <summary>
    /// The pages about each mission's first spawn hash to the same value on every machine (Windows x64, Linux x64, Arm64): the
    /// surface's arrays, its points and the folds are IEEE arithmetic and DetMath only. A change to the modern terrain's shape changes
    /// these on purpose (and the drawing with them); any other change here means a machine would drive on other ground.
    /// </summary>
    [InstallTheory]
    [InlineData("a01", 0x70f9c4e2997ee821UL)]
    [InlineData("m13", 0xad5c0946e91cbd61UL)]
    [InlineData("t01", 0xd54c32e626a8073dUL)]
    public void TheBuiltSurfaceIsTheSameOnEveryMachine(string mission, ulong pinned)
    {
        var (_, g, spawn) = Load(mission);
        ulong h = g.Hash(About(spawn));
        log.WriteLine($"{mission}: 0x{h:x16}");
        Assert.Equal(pinned, h);
    }

    /// <summary>
    /// The ground the cars drive on is the same from the mission's first tick on, whichever way the surface came: built, or back from
    /// the bake cache (its blobs) with the repairs it made; and a page let go and made again is the same page (a car never meets other
    /// ground later than it met at first).
    /// </summary>
    [InstallTheory]
    [InlineData("a01")]
    [InlineData("m13")]
    public void TheCarsGroundIsTheSameBuiltCachedAndMadeAgain(string mission)
    {
        var (w, g, spawn) = Load(mission);
        var made = ModernTerrain.Of(w, smooth: true);
        var built = (TerrainSurface)made.Make();
        var back = made.FromBlobs(built.ToBlobs())!;
        ulong h = g.Hash(About(spawn));
        Assert.Equal(h, new DrawnGround(built, w.Terrain).Hash(About(spawn)));
        Assert.Equal(h, new DrawnGround(back, w.Terrain).Hash(About(spawn)));
        // one page kept: every query past the first makes its pages again
        var small = new DrawnGround(back, w.Terrain) { MaxPages = 1 };
        var rng = new Random(7);
        var pts = Enumerable.Range(0, 300).Select(_ => (X: spawn.X + (rng.NextDouble() - 0.5) * 600, Z: spawn.Y + (rng.NextDouble() - 0.5) * 600)).ToList();
        var first = pts.Select(p => g.TryQuery(p.X, p.Z, out float y, out _) ? y : float.NaN).ToList();
        for (int k = pts.Count - 1; k >= 0; k--)
        {
            bool ok = small.TryQuery(pts[k].X, pts[k].Z, out float y, out _);
            Assert.Equal(float.IsNaN(first[k]), !ok);
            if (ok) Assert.Equal(first[k], y);
        }
    }

    /// <summary>
    /// A query is the highest drawn triangle over the point: against every triangle of the pages about it, at random points about
    /// M13's spawn (its canyon walls) and A01's.
    /// </summary>
    [InstallTheory]
    [InlineData("m13")]
    [InlineData("a01")]
    public void AQueryIsTheHighestTriangleOverThePoint(string mission)
    {
        var (_, g, spawn) = Load(mission);
        var pages = About(spawn).Where(c => g.Covers(c.Item1, c.Item2)).Select(c => g.Get(c.Item1, c.Item2)).ToList();
        log.WriteLine($"{mission}: moved up to {pages.Max(p => p.Moved):0.00} m");
        var rng = new Random(5);
        int n = 0;
        for (int k = 0; k < 400; k++)
        {
            double x = spawn.X + (rng.NextDouble() - 0.5) * 300, z = spawn.Y + (rng.NextDouble() - 0.5) * 300;
            double best = double.NegativeInfinity;
            foreach (var p in pages)
                for (int j = 0; j < DrawnGround.Quads; j++)
                    for (int i = 0; i < DrawnGround.Quads; i++)
                    {
                        const int m = DrawnGround.Quads + 1;
                        int a = j * m + i, b = a + 1, c = a + m, d = c + 1;
                        var tris = p.Main[j * DrawnGround.Quads + i] ? new[] { (a, c, d), (a, d, b) } : new[] { (a, c, b), (b, c, d) };
                        foreach (var (t0, t1, t2) in tris)
                            if (Over(p.V[t0], p.V[t1], p.V[t2], x, z) is { } h) best = Math.Max(best, h);
                    }
            if (double.IsNegativeInfinity(best)) continue;
            Assert.True(g.TryQuery(x, z, out float q, out var nrm));
            Assert.True(Math.Abs(q - best) < 1e-4, $"at {x:0.00},{z:0.00}: query {q:0.0000}, triangles {best:0.0000}");
            Assert.True(nrm.Y > 0 && Math.Abs(nrm.Length() - 1) < 1e-5);
            n++;
        }
        Assert.True(n > 300, $"{n} points");
    }

    private static double? Over(Vector3 A, Vector3 B, Vector3 C, double x, double z)
    {
        double det = ((double)B.X - A.X) * ((double)C.Z - A.Z) - ((double)C.X - A.X) * ((double)B.Z - A.Z);
        if (det == 0) return null;
        double l1 = ((x - A.X) * ((double)C.Z - A.Z) - ((double)C.X - A.X) * (z - A.Z)) / det;
        double l2 = (((double)B.X - A.X) * (z - A.Z) - (x - A.X) * ((double)B.Z - A.Z)) / det;
        if (l1 < -1e-9 || l2 < -1e-9 || l1 + l2 > 1 + 1e-9) return null;
        return A.Y + l1 * ((double)B.Y - A.Y) + l2 * ((double)C.Y - A.Y);
    }

    /// <summary>
    /// The roads the cars drive stay on the original's ground: across every road's ribbon, held however steep (M13's canyon road at
    /// its walls stood up to 0.8 m off when they were shaped as free ground), the drawn ground is within the surface's 4 cm of the
    /// simulation's bilinear at the 1.25 m vertices, and between them by no more than the bilinear's own twist over a 1.25 m quad (a
    /// quarter of the 5 m cell's twist / 16).
    /// </summary>
    [InstallTheory]
    [InlineData("a01")]
    [InlineData("m13")]
    [InlineData("t01")]
    [InlineData("m01")]
    public void RoadRibbonsStayOnTheOriginalsGround(string mission)
    {
        var (w, g, _) = Load(mission);
        var surf = (TerrainSurface)g.Surface;
        int held = 0;
        double worst = 0;
        foreach (var rs in TerrainSurface.Roads(w))
        {
            var dir = rs.B - rs.A;
            float len = MathF.Sqrt(DetMath.Dot(dir, dir));
            if (len < 1e-4f) continue;
            var across = new Vector2(-dir.Y, dir.X) / len;
            int steps = Math.Max(2, (int)(len * 4));
            for (int s = 0; s <= steps; s++)
                for (double a = -1; a <= 1; a += 0.25)
                {
                    var q = (rs.A + dir * ((float)s / steps) + across * (float)(a * rs.Half)) * (float)TerrainSurface.Spacing;
                    int sx = (int)Math.Floor(q.X / 5), sz = (int)Math.Floor(q.Y / 5);
                    if (!g.TryQuery(q.X, q.Y, out float h, out _)) continue;
                    double d = Math.Abs(h - w.BilinearHeight(q.X, q.Y));
                    held++;
                    double twist = Math.Abs(surf.Sample(sx, sz) + surf.Sample(sx + 1, sz + 1) - surf.Sample(sx + 1, sz) - surf.Sample(sx, sz + 1));
                    double bound = TerrainSurface.Tolerance + twist / 64 + 1e-3;
                    worst = Math.Max(worst, d);
                    Assert.True(d <= bound, $"{mission} road at {q.X:0.0},{q.Y:0.0}: drawn {d:0.000} m off the original's (bound {bound:0.000})");
                }
        }
        log.WriteLine($"{mission}: {held} ribbon points, worst {worst:0.000} m");
        Assert.True(held > 1000);
    }
}
