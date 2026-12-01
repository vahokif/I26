using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// The modern look's ground over walls and towers far taller than any stock map's, up to the most the format holds
/// (12 bits, 409.5 m): it stands as tall as the simulation's (and the 1997 look's), within the surface's freedom.
/// </summary>
public class TallTerrainTests(ITestOutputHelper log)
{
    private const int T = TerrainTiles.Tile;
    private const int Floor = 100;   // raw: 10 m

    /// <summary>One tile of level ground with the given raw heights painted over rectangles (x0, z0, x1, z1 inclusive).</summary>
    private static TerrainTiles Tile(params (int X0, int Z0, int X1, int Z1, int Raw)[] blocks) => Tile((x, z) =>
    {
        int h = Floor;
        foreach (var b in blocks) if (x >= b.X0 && x <= b.X1 && z >= b.Z0 && z <= b.Z1) h = b.Raw;
        return h;
    });

    /// <summary>One tile, its raw height at each sample (x, z) of it.</summary>
    private static TerrainTiles Tile(Func<int, int, int> raw)
    {
        var grid = new byte[MissionFile.ZmapGrid * MissionFile.ZmapGrid];
        Array.Fill(grid, MissionFile.ZmapEmpty);
        grid[0] = 0;
        var ter = new byte[T * T * 2];
        for (int z = 0; z < T; z++)
            for (int x = 0; x < T; x++)
            {
                int h = raw(x, z);
                ter[(z * T + x) * 2] = (byte)h; ter[(z * T + x) * 2 + 1] = (byte)(h >> 8);
            }
        return new TerrainTiles(ter, 1, grid);
    }

    /// <summary>The highest the drawn ground stands over a rectangle of samples, on the finest level's grid (1.25 m).</summary>
    private static double DrawnTop(TerrainSurface s, int x0, int z0, int x1, int z1)
    {
        double top = double.MinValue;
        for (double fz = z0 - 1; fz <= z1 + 1; fz += 0.25)
            for (double fx = x0 - 1; fx <= x1 + 1; fx += 0.25) top = Math.Max(top, s.Point(fx, fz, out _).Y);
        return top;
    }

    public static TheoryData<int, int> Walls => new()
    {
        // thickness in samples, raw height: thin walls of a custom map, up to the format's top (4095 = 409.5 m)
        { 1, 3000 }, { 2, 3000 }, { 2, 4095 }, { 3, 1500 }, { 6, 2000 }, { 10, 4095 }, { 2, 600 },
    };

    [Theory]
    [MemberData(nameof(Walls))]
    public void AWallStandsAsTallAsTheSimulationsAtAnyHeight(int thick, int raw)
    {
        // a wall across the tile, ground a car reaches on both sides (a seed in the middle of each)
        var tiles = Tile((60, 10, 60 + thick - 1, 117, raw));
        var s = new TerrainSurface(tiles, [new(30.5f, 64.5f), new(100.5f, 64.5f)]);
        double sim = raw * MissionWorld.HeightScale;
        double top = DrawnTop(s, 60, 30, 60 + thick - 1, 98);
        log.WriteLine($"wall {thick} samples thick, {sim:0.0} m: drawn top {top:0.0} m");
        Assert.InRange(top, sim - TerrainSurface.MaxFree, sim + TerrainSurface.MaxFree);
        // and no point further off the simulation's height than HeightRange allows for (the chunks' boxes, which culling reads):
        // the freedom, and the relief along the normal on top
        double worst = 0;
        for (double fz = 30; fz <= 98; fz += 0.25)
            for (double fx = 55; fx <= 60 + thick + 4; fx += 0.25)
                worst = Math.Max(worst, Math.Abs(s.Point(fx, fz, out _).Y - s.Bilinear(fx, fz)));
        log.WriteLine($"  most off the simulation's: {worst:0.0} m");
        Assert.True(worst <= 2 * TerrainSurface.MaxFree, $"{worst}");
        var (lo, hi) = s.HeightRange(56, 32, 32);
        Assert.True(lo <= Floor * MissionWorld.HeightScale && hi >= top, $"{lo}..{hi} against {top}");
    }

    [Fact]
    public void ATowerWithARoadOnTopKeepsItsTop()
    {
        // two towers 160 m tall, 4 samples a side (3x3 level cells on top), a road (seeds) over both, a gap between them for a bridge
        var tiles = Tile((40, 40, 43, 43, 1700), (40, 52, 43, 55, 1700));
        var s = new TerrainSurface(tiles, [new(20.5f, 64.5f), new(41.5f, 41.5f), new(41.5f, 53.5f)]);
        Assert.True(s.Open(41, 41) && s.Open(41, 53));
        double sim = 170;
        // the deck lands on the towers' tops: the drawn top over each, and at its middle the simulation's
        Assert.InRange(DrawnTop(s, 40, 40, 43, 43), sim - 0.1, sim + TerrainSurface.MaxFree);
        Assert.InRange(s.Point(41.5, 53.5, out _).Y, sim - 0.1, sim + 0.1);
        // a narrower tower no road reaches (2 samples a side, a single level cell on top too steep at its rim to be gentle)
        var thin = new TerrainSurface(Tile((40, 40, 41, 41, 1700)), [new(20.5f, 64.5f)]);
        double top = DrawnTop(thin, 40, 40, 41, 41);
        log.WriteLine($"thin tower 170 m: drawn top {top:0.0} m");
        Assert.InRange(top, sim - TerrainSurface.MaxFree, sim + TerrainSurface.MaxFree);
    }

    public static TheoryData<string, int> TallWalls => new()
    {
        // a plateau's wall straight along the grid, one at a slant (a sample across every second row) and a round pit; 30 m (a stock
        // map's cliff), 100 m to the format's top
        { "straight", 300 }, { "straight", 1000 }, { "straight", 3000 }, { "slant", 1000 }, { "slant", 4095 }, { "pit", 2000 },
    };

    /// <summary>The wall's tile: the floor (10 m) where a car drives (seeded), the ground <paramref name="rise"/> raw over it beyond the wall.</summary>
    private static (TerrainTiles Tiles, TerrainSurface Surf) TallWall(string shape, int rise)
    {
        Func<int, int, bool> high = shape switch
        {
            "straight" => (x, z) => z >= 64,
            "slant" => (x, z) => 2 * z + x >= 200,
            _ => (x, z) => (x - 64) * (x - 64) + (z - 64) * (z - 64) > 30 * 30,
        };
        var tiles = Tile((x, z) => high(x, z) ? Floor + rise : Floor);
        return (tiles, new TerrainSurface(tiles, [shape == "pit" ? new(64.5f, 64.5f) : new(20.5f, 20.5f)]));
    }

    /// <summary>
    /// A wall of any height draws as one face: no triangle of the finest level (1.25 m) is turned over in plan anywhere on the tile, and
    /// the 1997 look's light (all or nothing by the slope's sign on a face this steep, as the engine's) on the face of a wall the sun
    /// runs along (straight, the light along x) turns between lit and unlit in broad bands, not a comb of stripes a few metres wide. The relief that moves free ground sideways was read at the
    /// point's height and along the drawn face's own normal: on a face the grid's points stand tens of metres apart in height, it jumped
    /// from point to point and moved them across one another (a community map's 100-300 m walls, the light a comb of stripes down them).
    /// </summary>
    [Theory]
    [MemberData(nameof(TallWalls))]
    public void ATallWallDrawsAsOneFaceWithNoFolds(string shape, int rise)
    {
        var (tiles, s) = TallWall(shape, rise);
        var ground = new DrawnGround(s, tiles);
        int folds = 0, stripes = 0, faceRows = 0;
        double lo = Floor * MissionWorld.HeightScale, hi = (Floor + rise) * MissionWorld.HeightScale;
        for (int cz = 0; cz < T / DrawnGround.Chunk; cz++)
            for (int cx = 0; cx < T / DrawnGround.Chunk; cx++)
            {
                var p = ground.Build(cx, cz, 0);
                folds += p.Folded();
                if (shape != "straight") continue;
                // the 1997 look's light along each row of points on the face's middle (TerrainLodMesh's normal from the neighbours, the
                // shader's slope from it, the default light): how often it turns between lit and unlit along the wall
                int n = p.Quads + 1;
                Vector3 Q(int i, int j) => new(p.V[j * n + i].X, p.Shade![j * n + i], p.V[j * n + i].Z);
                for (int j = 1; j < n - 1; j++)
                {
                    // the light's runs along the row: lit (d over 0.5) or unlit (under 0), from where it turned; a run of fewer than four
                    // points (5 m) between two turns is a stripe of the comb
                    int was = 0, turned = -1;
                    bool face = false;
                    for (int i = 1; i < n - 1; i++)
                    {
                        double y = p.V[j * n + i].Y;
                        if (y < lo + 0.2 * (hi - lo) || y > lo + 0.8 * (hi - lo)) { was = 0; turned = -1; continue; }
                        face = true;
                        var nn = Vector3.Normalize(Vector3.Cross(Q(i, j + 1) - Q(i, j - 1), Q(i + 1, j) - Q(i - 1, j)));
                        double gx = -nn.X / Math.Max(nn.Y, 0.05);
                        double d = 0.2588 - gx * 0.9659;
                        int lit = d < 0 ? -1 : d > 0.5 ? 1 : 0;
                        if (lit != 0 && was != 0 && lit != was)
                        {
                            if (turned >= 0 && i - turned < 4) stripes++;
                            turned = i;
                        }
                        if (lit != 0) was = lit;
                    }
                    if (face) faceRows++;
                }
            }
        log.WriteLine($"{shape} wall {rise * MissionWorld.HeightScale:0} m: {folds} folded triangles; the 1997 light's stripes under 5 m wide: {stripes} along {faceRows} rows of its face");
        Assert.Equal(0, folds);
        Assert.True(stripes <= 2 * faceRows, $"{stripes} stripes of the light along {faceRows} rows");
    }

    /// <summary>
    /// What a car meets at a tall wall's foot (Smooth Terrain: the drawn triangles, the highest over a point): along every line across the
    /// wall the ground rises up the face and never falls back, and where it first stands 3 m over the floor runs smooth along
    /// the wall (no more than half a metre between lines 1.25 m apart): a face to slide along, not a saw of folds.
    /// </summary>
    [Theory]
    [InlineData("straight", 1000)]
    [InlineData("slant", 3000)]
    public void ATallWallsFootIsSmoothToDriveAlong(string shape, int rise)
    {
        var (tiles, s) = TallWall(shape, rise);
        var ground = new DrawnGround(s, tiles);
        double floor = Floor * MissionWorld.HeightScale, top = floor + rise * MissionWorld.HeightScale, worstJump = 0, worstFall = 0;
        double? last = null;
        // lines across the wall (along z), 1.25 m apart along it, inside the tile
        for (double x = 100; x <= 540; x += 1.25)
        {
            double? at = null, prev = null;
            for (double z = 0; z <= 600; z += 0.25)
            {
                if (!ground.TryQuery(x, z, out float y, out _)) continue;
                // on the face (the floor and the top have their own bumps)
                if (prev is { } pv && y > floor + 3 && y < top - 3) worstFall = Math.Max(worstFall, pv - y);
                prev = y;
                if (at is null && y > floor + 3) at = z;
            }
            Assert.NotNull(at);
            if (last is { } l) worstJump = Math.Max(worstJump, Math.Abs(at!.Value - l) - (shape == "slant" ? 0.625 : 0));
            last = at;
        }
        log.WriteLine($"{shape} wall {rise * MissionWorld.HeightScale:0} m: the foot's line jumps {worstJump:0.00} m at worst between lines; the ground falls back {worstFall:0.00} m at worst");
        Assert.True(worstJump <= 0.5, $"{worstJump}");
        Assert.True(worstFall <= 0.05, $"{worstFall}");
    }
}
