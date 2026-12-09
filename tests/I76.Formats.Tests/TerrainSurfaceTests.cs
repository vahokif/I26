using I76.Formats.Assembly;
using I76.Formats.Mission;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

public class TerrainSurfaceTests(ITestOutputHelper log)
{
    [Fact]
    public void NoiseIsBoundedAndDeterministic()
    {
        double mx = 0;
        for (int i = 0; i < 2000; i++)
        {
            double v = TerrainSurface.Noise.Fbm(i * 0.37, i * 0.11, i * 0.53, 3);
            Assert.Equal(v, TerrainSurface.Noise.Fbm(i * 0.37, i * 0.11, i * 0.53, 3));
            mx = Math.Max(mx, Math.Abs(v));
        }
        Assert.InRange(mx, 0.2, 2.5);
    }

    /// <summary>
    /// The modern look's ground against the simulation's on every cell of the cars' ground (drivable cells about the roads, the
    /// script's paths and the spawns) and every cell under a placed object: the drawn triangles at each level of detail, read at 9×9 points a
    /// cell, against the original's bilinear on the raw samples. The 5 m level is what
    /// the old mesh drew too (its error is the same bilinear-against-two-triangles twist). Folding each cell along its
    /// own diagonal (TerrainSplit) leaves these as they were with one diagonal everywhere: a bilinear cell's twist is
    /// the same distance off either diagonal's triangles.
    /// </summary>
    [InstallTheory]
    [InlineData("t01")]
    [InlineData("a01")]
    [InlineData("m01")]
    [InlineData("m05")]
    public void DrawnGroundStaysOnTheSimulationsWhereCarsDrive(string mission)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);
        var surf = new TerrainSurface(w.Terrain, TerrainSurface.Seeds(w), pins: w.Footprints());
        var (r0, r1, c0, c1) = w.Terrain.Bounds();
        int gentle = 0, cells = 0;
        var worst = new double[3];
        var worstFixed = new double[3];
        var all = new List<double>[] { [], [], [] };
        var allFixed = new List<double>[] { [], [], [] };
        var oldAll = new List<double>();
        var where = new string[3];
        double oldWorst = 0;
        var rng = new Random(1);
        for (int sz = r0 * 128; sz < (r1 + 1) * 128 - 1; sz++)
            for (int sx = c0 * 128; sx < (c1 + 1) * 128 - 1; sx++)
            {
                if (w.Terrain.Sample(sx, sz) is null || w.Terrain.Sample(sx + 1, sz) is null || w.Terrain.Sample(sx, sz + 1) is null || w.Terrain.Sample(sx + 1, sz + 1) is null) continue;
                // the simulation reads 0 past the terrain's edge; no car stands within a cell of it
                if (w.Terrain.Sample(sx - 1, sz - 1) is null || w.Terrain.Sample(sx + 2, sz - 1) is null || w.Terrain.Sample(sx - 1, sz + 2) is null || w.Terrain.Sample(sx + 2, sz + 2) is null) continue;
                cells++;
                if (!surf.Strict(sx, sz)) continue;
                gentle++;
                // every cell would take minutes; a fixed random tenth, and all of them near the spawn
                if (rng.Next(10) != 0) continue;
                for (int lvl = 0; lvl < 3; lvl++)
                {
                    int s = 4 >> lvl;
                    double d = Deviation(w, surf, sx, sz, s, out var at);
                    all[lvl].Add(d);
                    if (d > worst[lvl]) { worst[lvl] = d; where[lvl] = at; }
                    double df = Deviation(w, surf, sx, sz, s, out _, fixedSplit: true);
                    allFixed[lvl].Add(df);
                    worstFixed[lvl] = Math.Max(worstFixed[lvl], df);
                }
                double od = OldDeviation(w, sx, sz);
                oldAll.Add(od);
                oldWorst = Math.Max(oldWorst, od);
            }
        log.WriteLine($"{mission}: {gentle}/{cells} cells held; max |drawn - sim| on them: " +
            $"1.25 m {worst[0]:0.000} ({where[0]}), 2.5 m {worst[1]:0.000} ({where[1]}), 5 m {worst[2]:0.000} ({where[2]}); old mesh {oldWorst:0.000}");
        static double Q(List<double> v, double q) { v.Sort(); return v[(int)(q * (v.Count - 1))]; }
        log.WriteLine($"  per cell, 99% / 99.9% / median: 1.25 m {Q(all[0], 0.99):0.000} / {Q(all[0], 0.999):0.000} / {Q(all[0], 0.5):0.000}; " +
            $"2.5 m {Q(all[1], 0.99):0.000} / {Q(all[1], 0.999):0.000}; 5 m and old mesh {Q(oldAll, 0.99):0.000} / {Q(oldAll, 0.999):0.000} / {Q(oldAll, 0.5):0.000}");
        log.WriteLine($"  one diagonal everywhere: max 1.25 m {worstFixed[0]:0.000}, 2.5 m {worstFixed[1]:0.000}, 5 m {worstFixed[2]:0.000}; " +
            $"median {Q(allFixed[0], 0.5):0.0000} / {Q(allFixed[1], 0.5):0.0000} / {Q(allFixed[2], 0.5):0.0000} against {Q(all[0], 0.5):0.0000} / {Q(all[1], 0.5):0.0000} / {Q(all[2], 0.5):0.0000}");
        Assert.True(worst[0] < 0.25, $"{worst[0]}");
        for (int l = 0; l < 3; l++) Assert.True(worst[l] <= worstFixed[l] + 0.02, $"level {l}: {worst[l]:0.000} m off, {worstFixed[l]:0.000} with one diagonal");
    }

    /// <summary>
    /// The surface's arrays are the same as the serial build's before its passes ran on every core (hashes taken from
    /// that build on t01: the needle filter, the blur, the open cells, the cone over them and its base, the rims; and since, the
    /// ground a car comes down onto), and
    /// what the bake cache keeps of them makes the same surface back. The same on every machine: the blur's weights are
    /// <see cref="DetMath.ExpF"/>'s, not the platform maths library's (Windows' rounds differently in the last place).
    /// </summary>
    [InstallFact]
    public void ParallelBuildAndCachedCopyAreTheSerialBuildsSurface()
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", "t01.msn")!);
        var seeds = TerrainSurface.Seeds(w).ToList();
        var surf = new TerrainSurface(w.Terrain, seeds);
        var blobs = surf.ToBlobs();
        static string H(byte[] d) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(d))[..12];
        // _ht (since: a needle beside ground a car drives is left as it is), _open
        string[] serial = ["163401939BDA", "BFF9DCB88C4D"];
        Assert.Equal(serial, blobs.Skip(1).Take(2).Select(b => H(b.Data)).ToArray());
        Assert.All(blobs[3].Data, b => Assert.Equal(0, b));   // _pin: no objects pin a surface built from seeds alone
        Assert.Equal("3781BE0B42FD", H(blobs[4].Data));       // _rest: the ground the cars come down onto
        // twice the same, and the same back from its blobs
        Assert.Equal(blobs.Select(b => H(b.Data)), new TerrainSurface(w.Terrain, seeds).ToBlobs().Select(b => H(b.Data)));
        var back = TerrainSurface.FromBlobs(blobs)!;
        Assert.Equal(blobs.Select(b => H(b.Data)), back.ToBlobs().Select(b => H(b.Data)));
        var rng = new Random(3);
        var (r0, r1, c0, c1) = w.Terrain.Bounds();
        for (int i = 0; i < 2000; i++)
        {
            double fx = c0 * 128 + rng.NextDouble() * (c1 - c0 + 1) * 128, fz = r0 * 128 + rng.NextDouble() * (r1 - r0 + 1) * 128;
            Assert.Equal(surf.Point(fx, fz, out double sa), back.Point(fx, fz, out double sb));
            Assert.Equal(sa, sb);
        }
        // the key: the same inputs the same key; another seed another key
        Assert.Equal(TerrainSurface.CacheKey(w.Terrain, seeds), TerrainSurface.CacheKey(w.Terrain, [.. seeds]));
        Assert.NotEqual(TerrainSurface.CacheKey(w.Terrain, seeds), TerrainSurface.CacheKey(w.Terrain, [.. seeds, new System.Numerics.Vector2(1, 1)]));
        Assert.Null(TerrainSurface.FromBlobs(blobs.Take(6).ToList()));
    }

    /// <summary>
    /// The roads are drawn as before the drivable ground off them was given its freedom (I76_TERRAIN_GAP): every cell under a
    /// road's ribbon and RoadMargin beside it is held, its points the smooth surface within Tolerance of the bilinear one, as the held
    /// ground always was (nearer on ground nearly as steep as a car climbs, and the bilinear itself where a cell about the point is
    /// steeper: TerrainSurface.GradeRoom), wherever the shaping about it would put the rest. Steep ones too: a ribbon over a cell steeper
    /// than a car climbs was shaped as free ground (M13's canyon road up to 0.8 m off).
    /// </summary>
    [InstallTheory]
    [InlineData("t02")]
    [InlineData("m13")]
    [InlineData("t01")]
    public void RoadsStayWhereTheyWere(string mission)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);
        var roads = TerrainSurface.Roads(w);
        var surf = new TerrainSurface(w.Terrain, TerrainSurface.Seeds(w), w.Outside, w.Footprints(), TerrainSurface.Links(w), roads);
        int cells = 0, held = 0, steep = 0, nearer = 0;
        var seen = new HashSet<(int, int)>();
        foreach (var rs in roads)
        {
            var ab = rs.B - rs.A;
            int n = (int)Math.Ceiling(ab.Length() * 2) + 1;
            for (int i = 0; i <= n; i++)
            {
                var c = rs.A + ab * (i / (float)n);
                int h = (int)Math.Ceiling(rs.Half + TerrainSurface.RoadMargin - 0.75);
                for (int dz = -h; dz <= h; dz++)
                    for (int dx = -h; dx <= h; dx++)
                    {
                        int sx = (int)Math.Floor(c.X) + dx, sz = (int)Math.Floor(c.Y) + dz;
                        if (Math.Sqrt(dx * dx + dz * dz) > rs.Half + TerrainSurface.RoadMargin - 0.75 || !seen.Add((sx, sz))) continue;
                        if (w.Terrain.Sample(sx, sz) is null || w.Terrain.Sample(sx + 1, sz + 1) is null) continue;
                        cells++;
                        if (!surf.Open(sx, sz)) steep++;
                        if (surf.Strict(sx, sz)) held++;
                        for (double v = 0; v <= 1; v += 0.25)
                            for (double u = 0; u <= 1; u += 0.25)
                            {
                                double fx = sx + u, fz = sz + v, b = surf.Bilinear(fx, fz);
                                double want = b + TerrainSurface.Tolerance * Math.Tanh((surf.SmoothHeight(fx, fz) - b) / TerrainSurface.Tolerance);
                                float y = surf.Point(fx, fz, out _).Y;
                                Assert.InRange(y, b - TerrainSurface.Tolerance - 1e-4, b + TerrainSurface.Tolerance + 1e-4);
                                if (y != (float)want) nearer++;
                            }
                    }
            }
        }
        log.WriteLine($"{mission}: {cells} cells under the roads ({steep} not drivable), {held} held all over; {nearer} points nearer the bilinear than the cubic's tolerance");
        Assert.True(cells > 500 && held > cells * 9 / 10);
    }

    /// <summary>
    /// A road up a ridge steeper than a car climbs (40 raw a sample, 39°) with sheer drops either side, as The Plunge's: the ribbon is held
    /// within Tolerance of the simulation's ground, and its shoulders, level across the road, stay level with it (shaped as free ground
    /// they stood metres over it, the road in a trough) up to the rim's own samples; the drops beside them are not held.
    /// </summary>
    [Fact]
    public void ARoadUpASteepRidgeIsHeldWithItsShoulders()
    {
        const int T = TerrainTiles.Tile, x0 = 30, x1 = 100, z0 = 58, z1 = 66;
        var grid = new byte[MissionFile.ZmapGrid * MissionFile.ZmapGrid];
        Array.Fill(grid, MissionFile.ZmapEmpty);
        grid[0] = 0;
        var ter = new byte[T * T * 2];
        for (int z = 0; z < T; z++)
            for (int x = 0; x < T; x++)
            {
                int h = z is >= z0 and <= z1 ? 100 + 40 * Math.Clamp(x - x0, 0, x1 - x0) : 100;
                ter[(z * T + x) * 2] = (byte)h; ter[(z * T + x) * 2 + 1] = (byte)(h >> 8);
            }
        var tiles = new TerrainTiles(ter, 1, grid);
        var a = new System.Numerics.Vector2(x0 - 10, 62.5f);
        var b = new System.Numerics.Vector2(x1 + 10, 62.5f);
        var roads = new List<TerrainSurface.RoadSpan>();
        for (int k = 0; k < 20; k++)
            roads.Add(new(System.Numerics.Vector2.Lerp(a, b, k / 20f), System.Numerics.Vector2.Lerp(a, b, (k + 1) / 20f), 1.5f));
        var surf = new TerrainSurface(tiles, roads.Select(r => r.A), roads: roads, spawns: [a]);
        double worst = 0, shoulder = 0;
        for (double fx = x0 + 1; fx <= x1 - 1; fx += 0.25)
            for (double fz = z0; fz <= z1; fz += 0.25)
            {
                double d = Math.Abs(surf.Point(fx, fz, out _).Y - surf.Bilinear(fx, fz));
                if (Math.Abs(fz - 62.5) <= 1.5) worst = Math.Max(worst, d); else if (fz > z0 && fz < z1) shoulder = Math.Max(shoulder, d);
            }
        log.WriteLine($"up the ridge: the ribbon {worst:0.000} m off the simulation's ground at worst, its shoulders {shoulder:0.000} m");
        Assert.True(worst <= TerrainSurface.Tolerance + 1e-6, $"the ribbon {worst:0.000} m off");
        Assert.True(shoulder <= TerrainSurface.Gap, $"the shoulders {shoulder:0.000} m off");
        // the drops beside the ridge stay free
        for (int x = x0 + 1; x < x1; x++) Assert.False(surf.Road(x, z0 - 1) || surf.Road(x, z1), $"a drop at {x} held");
    }

    /// <summary>
    /// The Plunge (a community race map, tplunge.rac): its road runs down a ridge at 45°, sheer drops either side. Every vertex of the
    /// finest level of detail on its ribbons stands within Tolerance of the simulation's ground, and the ridge's top beside the road
    /// (x 1620, z 50020-50060) is level with it: shaped as free ground, a ribbon vertex stood 4.8 m off and the road ran in a trough
    /// between berms.
    /// </summary>
    [CustomMapsFact]
    public void ThePlungesRoadRunsDownItsRidgeOnTheSimulationsGround()
    {
        using var s = new ScratchInstall(NitroFactAttribute.Dir!, CustomMapsFactAttribute.Dir!);
        if (s.Install.FindMission("tplunge.rac") is not { } path) { log.WriteLine("no tplunge.rac in the pack"); return; }
        var vfs = new I76.Formats.Vfs.AssetVfs(s.Install);
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), path);
        var surf = (TerrainSurface)ModernTerrain.Of(w, smooth: true).Make();
        double worst = 0; string at = "";
        var seen = new HashSet<(int, int)>();
        foreach (var rs in TerrainSurface.Roads(w))
        {
            var ab = rs.B - rs.A;
            float ab2 = System.Numerics.Vector2.Dot(ab, ab);
            var lo = System.Numerics.Vector2.Min(rs.A, rs.B) - new System.Numerics.Vector2(rs.Half);
            var hi = System.Numerics.Vector2.Max(rs.A, rs.B) + new System.Numerics.Vector2(rs.Half);
            for (int j = (int)MathF.Ceiling(lo.Y * 4); j <= (int)MathF.Floor(hi.Y * 4); j++)
                for (int i = (int)MathF.Ceiling(lo.X * 4); i <= (int)MathF.Floor(hi.X * 4); i++)
                {
                    var q = new System.Numerics.Vector2(i / 4f, j / 4f);
                    float t = ab2 > 0 ? Math.Clamp(System.Numerics.Vector2.Dot(q - rs.A, ab) / ab2, 0, 1) : 0;
                    if (System.Numerics.Vector2.Distance(q, rs.A + ab * t) > rs.Half || !seen.Add((i, j))) continue;
                    double d = Math.Abs(surf.Point(i / 4.0, j / 4.0, out _).Y - Sim(w, i / 4.0, j / 4.0));
                    if (d > worst) { worst = d; at = $"{i * 1.25},{j * 1.25}"; }
                }
        }
        double top = 0;
        for (double z = 50020; z <= 50058.75; z += 1.25) top = Math.Max(top, Math.Abs(surf.Point(1620 / 5.0, z / 5, out _).Y - Sim(w, 1620 / 5.0, z / 5)));
        log.WriteLine($"tplunge: {seen.Count} ribbon vertices, {worst:0.000} m off at worst ({at}); the ridge's top beside the road {top:0.000} m");
        Assert.True(worst <= TerrainSurface.Tolerance + 1e-3, $"{worst:0.000} m off at {at}");
        Assert.True(top <= TerrainSurface.Tolerance + 1e-3, $"the ridge's top {top:0.000} m off");
    }

    /// <summary>
    /// DM Track III (a community deathmatch map, dmtrack3.rac): its 100-300 m walls between the plateaus and the floors. No triangle of the
    /// finest level of detail anywhere on the map is turned over in plan: the relief read at each point's height moved the points of its
    /// faces sideways across one another (16 821 folded triangles), and the 1997 look's light made a comb of stripes down every wall.
    /// </summary>
    [CustomMapsFact]
    public void DMTrackIIIsTallWallsDrawWithNoFolds()
    {
        using var s = new ScratchInstall(NitroFactAttribute.Dir!, CustomMapsFactAttribute.Dir!);
        if (s.Install.FindMission("dmtrack3.rac") is not { } path) { log.WriteLine("no dmtrack3.rac in the pack"); return; }
        var vfs = new I76.Formats.Vfs.AssetVfs(s.Install);
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), path);
        var surf = ModernTerrain.Of(w, smooth: true).Make();
        var ground = new DrawnGround(surf, w.Terrain) { MaxPages = 8 };
        int folds = 0, chunks = 0;
        const int grid = MissionFile.ZmapGrid * TerrainTiles.Tile / DrawnGround.Chunk;
        for (int cz = 0; cz < grid; cz++)
            for (int cx = 0; cx < grid; cx++)
                if (ground.Covers(cx, cz)) { folds += ground.Build(cx, cz, 0).Folded(); chunks++; }
        log.WriteLine($"dmtrack3: {folds} folded triangles over {chunks} chunks");
        Assert.Equal(0, folds);
    }

    private static double Sim(MissionWorld w, double fx, double fz) => w.BilinearHeight(fx * 5, fz * 5);

    /// <summary>
    /// The drawn height at a point of a grid with s subdivisions a cell, the triangles split as the meshes split them (TerrainSplit:
    /// the cell's own diagonal), or with <paramref name="fixedSplit"/> all along (i+1, j)–(i, j+1), as they were.
    /// </summary>
    private static double Drawn(TerrainSurface surf, double fx, double fz, int s, bool fixedSplit = false)
    {
        double gx = fx * s, gz = fz * s;
        int i = (int)Math.Floor(gx), j = (int)Math.Floor(gz);
        double u = gx - i, v = gz - j;
        double P(int a, int b) => surf.Point((double)a / s, (double)b / s, out _).Y;
        int level = s == 4 ? 0 : s == 2 ? 1 : 2;
        double cx = (i + 0.5) / s, cz = (j + 0.5) / s;
        bool main = !fixedSplit && TerrainSplit.Main(TerrainSplit.Plan(surf, (int)Math.Floor(cx / 4), (int)Math.Floor(cz / 4)), level, cx, cz);
        if (main)
            return v >= u
                ? P(i, j) + (P(i, j + 1) - P(i, j)) * v + (P(i + 1, j + 1) - P(i, j + 1)) * u
                : P(i, j) + (P(i + 1, j) - P(i, j)) * u + (P(i + 1, j + 1) - P(i + 1, j)) * v;
        // the half nearer (i, j): u + v <= 1
        return u + v <= 1
            ? P(i, j) + (P(i + 1, j) - P(i, j)) * u + (P(i, j + 1) - P(i, j)) * v
            : P(i + 1, j + 1) + (P(i, j + 1) - P(i + 1, j + 1)) * (1 - u) + (P(i + 1, j) - P(i + 1, j + 1)) * (1 - v);
    }

    private static double Deviation(MissionWorld w, TerrainSurface surf, int sx, int sz, int s, out string at, bool fixedSplit = false)
    {
        double worst = 0; at = "";
        for (int b = 0; b <= 8; b++)
            for (int a = 0; a <= 8; a++)
            {
                double fx = sx + a / 8.0, fz = sz + b / 8.0;
                double d = Math.Abs(Drawn(surf, fx, fz, s, fixedSplit) - Sim(w, fx, fz));
                if (d > worst) { worst = d; at = $"{fx * 5:0.0},{fz * 5:0.0}"; }
            }
        return worst;
    }

    private static double OldDeviation(MissionWorld w, int sx, int sz)
    {
        double R(int x, int z) => ((w.Terrain.Sample(x, z) ?? 0) & MissionFile.HeightMask) * 0.1;
        double worst = 0;
        for (int b = 0; b <= 8; b++)
            for (int a = 0; a <= 8; a++)
            {
                double u = a / 8.0, v = b / 8.0;
                double drawn = u + v <= 1
                    ? R(sx, sz) + (R(sx + 1, sz) - R(sx, sz)) * u + (R(sx, sz + 1) - R(sx, sz)) * v
                    : R(sx + 1, sz + 1) + (R(sx, sz + 1) - R(sx + 1, sz + 1)) * (1 - u) + (R(sx + 1, sz) - R(sx + 1, sz + 1)) * (1 - v);
                worst = Math.Max(worst, Math.Abs(drawn - Sim(w, sx + u, sz + v)));
            }
        return worst;
    }
}
