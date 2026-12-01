using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Tests;
using I76.Formats.Vegetation;
using I76.Game.World;
using Xunit;
using Xunit.Abstractions;

namespace I76.Game.Tests;

/// <summary>
/// Smooth Terrain off draws the classic modern terrain (<see cref="ClassicTerrainSurface"/>), the very one the game drew before the
/// smoothed surface: its points, every level's meshes (one diagonal everywhere), the plants' ground and the horizon's floor hash to
/// what that code made (pinned from it, at A01's cliff at x 2300, z 50100, M13's and T01's spawns), whether the meshes and plants
/// work their points out themselves or read them from the shared drawn ground (<see cref="DrawnGround"/>).
/// </summary>
public class ClassicTerrainTests(ITestOutputHelper log)
{
    private static (MissionWorld W, int Cx, int Cz) Load(string mission, double ax, double az)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);
        if (ax < 0) { var s = TerrainSurface.Spawns(w)[0] * 5; (ax, az) = (s.X, s.Y); }
        return (w, (int)Math.Floor(ax / 160), (int)Math.Floor(az / 160));
    }

    private static ITerrainSurface Classic(MissionWorld w) => ModernTerrain.Of(w, smooth: false).Make();

    private sealed class Fnv
    {
        public ulong H = 14695981039346656037UL;
        public void U(uint u) { for (int k = 0; k < 4; k++) H = (H ^ (byte)(u >> (8 * k))) * 1099511628211UL; }
        public void F(float f) => U(BitConverter.SingleToUInt32Bits(f));
        public void D(double d) { ulong b = BitConverter.DoubleToUInt64Bits(d); U((uint)b); U((uint)(b >> 32)); }
    }

    private static IEnumerable<(int X0, int Z0)> About(MissionWorld w, int cx, int cz)
    {
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int x0 = (cx + dx) * TerrainNode.Chunk, z0 = (cz + dz) * TerrainNode.Chunk;
                if (w.Terrain.TileAt(z0 / TerrainTiles.Tile, x0 / TerrainTiles.Tile) != MissionFile.ZmapEmpty) yield return (x0, z0);
            }
    }

    private static ulong Points(MissionWorld w, ITerrainSurface surf, int cx, int cz)
    {
        var f = new Fnv();
        foreach (var (x0, z0) in About(w, cx, cz))
        {
            for (int j = 0; j <= 128; j++)
                for (int i = 0; i <= 128; i++)
                {
                    var p = surf.Point(x0 + i * 0.25, z0 + j * 0.25, out double sy);
                    f.F(p.X); f.F(p.Y); f.F(p.Z); f.D(sy);
                }
            for (int j = 0; j < 32; j++)
                for (int i = 0; i < 32; i++) { f.U(surf.Open(x0 + i, z0 + j) ? 1u : 0u); f.D(surf.Bilinear(x0 + i + 0.3, z0 + j + 0.6)); }
            var n = surf.BroadNormal(x0 + 7.5, z0 + 21.25);
            f.F(n.X); f.F(n.Y); f.F(n.Z);
            var (lo, hi) = surf.HeightRange(x0, z0, TerrainNode.Chunk);
            f.F(lo); f.F(hi);
        }
        return f.H;
    }

    private static ulong Meshes(MissionWorld w, ITerrainSurface surf, int cx, int cz)
    {
        var f = new Fnv();
        foreach (var (x0, z0) in About(w, cx, cz))
            for (int level = 0; level < TerrainLodMesh.Levels; level++)
            {
                var m = TerrainLodMesh.Build(surf, x0, z0, level);
                foreach (var v in m.Vertices) { f.F(v.X); f.F(v.Y); f.F(v.Z); }
                foreach (var v in m.Normals) { f.F(v.X); f.F(v.Y); f.F(v.Z); }
                foreach (var v in m.Uv) { f.F(v.X); f.F(v.Y); }
                foreach (float v in m.Custom0) f.F(v);
                foreach (float v in m.Custom1) f.F(v);
                foreach (float v in m.Custom2) f.F(v);
                foreach (int i in m.Indices) f.U((uint)i);
                f.F(m.Bounds.Position.X); f.F(m.Bounds.Position.Y); f.F(m.Bounds.Position.Z);
                f.F(m.Bounds.Size.X); f.F(m.Bounds.Size.Y); f.F(m.Bounds.Size.Z);
            }
        return f.H;
    }

    private static ulong Plants(MissionWorld w, IVegTerrain ground, int cx, int cz)
    {
        var f = new Fnv();
        var rng = new Random(3);
        for (int k = 0; k < 20000; k++)
        {
            double x = (cx - 1 + 3 * rng.NextDouble()) * 160, z = (cz - 1 + 3 * rng.NextDouble()) * 160;
            f.F(ground.Height(x, z));
        }
        return f.H;
    }

    public static readonly TheoryData<string, double, double, ulong, ulong, ulong> Pinned = new()
    {
        // from the TerrainSurface, TerrainLodMesh and SurfaceTerrain of before the smoothed surface (the classic one's code, as it was)
        { "a01", 2300, 50100, 0x7ca1fad2dc129cc3UL, 0x500fa040a444153cUL, 0xff35a50c7e11ccd2UL },
        { "m13", -1, -1, 0xd0892503fda9f6a9UL, 0x7d94ab9dd95c122eUL, 0x381afc737b46132aUL },
        { "t01", -1, -1, 0x78ac3cfaa5bf008cUL, 0x34c3846ee3a369efUL, 0x32797e538aa89f2cUL },
    };

    [InstallTheory]
    [MemberData(nameof(Pinned))]
    public void OffDrawsTheClassicTerrainToTheBit(string mission, double ax, double az, ulong points, ulong meshes, ulong plants)
    {
        var (w, cx, cz) = Load(mission, ax, az);
        var surf = Classic(w);
        Assert.False(surf.Folds);
        ulong hp = Points(w, surf, cx, cz), hm = Meshes(w, surf, cx, cz), hv = Plants(w, new SurfaceTerrain(surf, w.Terrain), cx, cz);
        log.WriteLine($"{mission}: points 0x{hp:x16}, meshes 0x{hm:x16}, plants 0x{hv:x16}");
        Assert.Equal(points, hp);
        Assert.Equal(meshes, hm);
        Assert.Equal(plants, hv);
        // the same read from the drawn ground's shared pages (as the game draws, plants and lays shadows on them)
        var shared = Classic(w);
        var pages = DrawnGround.For(shared, w.Terrain);
        Assert.Equal(meshes, Meshes(w, shared, cx, cz));
        Assert.True(pages.PageCount > 0, "the meshes shared their points");
        Assert.Equal(plants, Plants(w, new SurfaceTerrain(shared, w.Terrain, pages), cx, cz));
        // and what is laid on the ground (the shadows, the skid marks) is on those triangles: the classic diagonal, (i+1, j)–(i, j+1)
        foreach (var (x0, z0) in About(w, cx, cz))
            for (int level = 0; level < DrawnGround.Levels; level++)
                Assert.All(pages.Get(x0 / TerrainNode.Chunk, z0 / TerrainNode.Chunk, level).Main, m => Assert.False(m));
    }

    /// <summary>
    /// A made-up map (no install): two tiles of hills crossed by a 25 m wall at a slant and a mesa, seeded at one corner, so the fill,
    /// the held and pinned-free cells, the lean-back and the relief all show; its points and every level's meshes as that code made them.
    /// </summary>
    [Fact]
    public void OffDrawsTheClassicTerrainToTheBitOnAMadeUpMap()
    {
        const int T = TerrainTiles.Tile, tiles = 2;
        var grid = new byte[MissionFile.ZmapGrid * MissionFile.ZmapGrid];
        Array.Fill(grid, MissionFile.ZmapEmpty);
        for (int i = 0; i < tiles; i++) grid[i] = (byte)i;
        var ter = new byte[tiles * T * T * 2];
        for (int t = 0; t < tiles; t++)
            for (int z = 0; z < T; z++)
                for (int x = 0; x < T; x++)
                {
                    int gx = t * T + x;
                    double h = 300 + 40 * Math.Sin(gx * 0.11) + 30 * Math.Cos(z * 0.13);
                    if (z > 0.6 * gx + 10) h += 250;                                      // a wall at a slant
                    if ((gx - 180) * (gx - 180) + (z - 60) * (z - 60) < 400) h += 300;     // a mesa
                    int i = (t * T * T + z * T + x) * 2;
                    ter[i] = (byte)(ushort)h; ter[i + 1] = (byte)((ushort)h >> 8);
                }
        var map = new TerrainTiles(ter, tiles, grid);
        var surf = new ClassicTerrainSurface(map, [new System.Numerics.Vector2(5, 5)]);
        var f = new Fnv();
        for (int z0 = 0; z0 < T; z0 += TerrainNode.Chunk)
            for (int x0 = 0; x0 < tiles * T; x0 += TerrainNode.Chunk)
            {
                for (int j = 0; j <= 64; j++)
                    for (int i = 0; i <= 64; i++)
                    {
                        var p = surf.Point(x0 + i * 0.5, z0 + j * 0.5, out double sy);
                        f.F(p.X); f.F(p.Y); f.F(p.Z); f.D(sy);
                    }
                for (int level = 0; level < TerrainLodMesh.Levels; level++)
                {
                    var m = TerrainLodMesh.Build(surf, x0, z0, level);
                    foreach (var v in m.Vertices) { f.F(v.X); f.F(v.Y); f.F(v.Z); }
                    foreach (var v in m.Normals) { f.F(v.X); f.F(v.Y); f.F(v.Z); }
                    foreach (float v in m.Custom0) f.F(v);
                    foreach (float v in m.Custom1) f.F(v);
                    foreach (int i in m.Indices) f.U((uint)i);
                }
            }
        log.WriteLine($"made-up map: 0x{f.H:x16}");
        Assert.Equal(0x084568759197043fUL, f.H);
    }

    /// <summary>The horizon's floor under the classic terrain (the whole map's), as that code made it.</summary>
    [InstallTheory]
    [InlineData("t01", 0x601b60856838d2b5UL)]
    public void TheHorizonFloorIsTheClassicOne(string mission, ulong pinned)
    {
        var (w, _, _) = Load(mission, 0, 0);
        var surf = Classic(w);
        var (r0, r1, c0, c1) = w.Terrain.Bounds();
        float tw = TerrainTiles.Tile * TerrainNode.SampleSize;
        var bounds = (c0 * tw, r0 * tw, (c1 + 1) * tw, (r1 + 1) * tw);
        var tiles = new List<(float, float, float, float)>();
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
                if (w.Terrain.TileAt(r, c) != MissionFile.ZmapEmpty) tiles.Add((c * tw, r * tw, (c + 1) * tw, (r + 1) * tw));
        var grid = HorizonTerrain.FloorGrid(w, surf, tiles.ToArray(), bounds, new System.Numerics.Vector2(1000, -2000), out var rim);
        var f = new Fnv();
        foreach (float v in grid) f.F(v);
        foreach (bool b in rim) f.U(b ? 1u : 0u);
        log.WriteLine($"{mission}: floor 0x{f.H:x16}");
        Assert.Equal(pinned, f.H);
    }
}
