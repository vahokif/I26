using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Tests;
using I76.Game.World;
using Xunit;
using Xunit.Abstractions;

namespace I76.Game.Tests;

/// <summary>
/// The 1997 look's terrain by the Smooth Terrain rule: off, the original's height grid as it always was (its meshes and the heights
/// what is laid on the ground reads, Drawn1997, pinned from the code of before the rule reached the 1997 look); on, the smoothed
/// ground the cars drive on (DrawnGround), at A01's cliff at x 2300, z 50100, M13's spawn pit and T02's spawn on its road.
/// </summary>
public class Smooth1997Tests(ITestOutputHelper log)
{
    private static (MissionWorld W, int Cx, int Cz) Load(string mission, double ax, double az)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);
        if (ax < 0) { var s = TerrainSurface.Spawns(w)[0] * 5; (ax, az) = (s.X, s.Y); }
        return (w, (int)Math.Floor(ax / 160), (int)Math.Floor(az / 160));
    }

    private sealed class Fnv
    {
        public ulong H = 14695981039346656037UL;
        public void U(uint u) { for (int k = 0; k < 4; k++) H = (H ^ (byte)(u >> (8 * k))) * 1099511628211UL; }
        public void F(float f) => U(BitConverter.SingleToUInt32Bits(f));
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

    private static ulong Meshes(MissionWorld w, int cx, int cz)
    {
        var f = new Fnv();
        foreach (var (x0, z0) in About(w, cx, cz))
        {
            var (v, n, uv, uv2, idx) = TerrainNode.FaithfulArrays(w, x0, z0);
            foreach (var p in v) { f.F(p.X); f.F(p.Y); f.F(p.Z); }
            foreach (var p in n) { f.F(p.X); f.F(p.Y); f.F(p.Z); }
            foreach (var p in uv) { f.F(p.X); f.F(p.Y); }
            foreach (var p in uv2) { f.F(p.X); f.F(p.Y); }
            foreach (int i in idx) f.U((uint)i);
        }
        return f.H;
    }

    private static ulong Heights(MissionWorld w, int cx, int cz)
    {
        var f = new Fnv();
        var d = new Drawn1997(w, null);
        var rng = new Random(5);
        for (int k = 0; k < 20000; k++)
        {
            double x = (cx - 1 + 3 * rng.NextDouble()) * 160, z = (cz - 1 + 3 * rng.NextDouble()) * 160;
            f.F(d.Terrain(x, z));
        }
        return f.H;
    }

    // from TerrainNode.FaithfulArrays and Drawn1997 of before the rule reached the 1997 look
    public static readonly TheoryData<string, double, double, ulong, ulong> Pinned = new()
    {
        { "a01", 2300, 50100, 0x56f45b179a53e4dbUL, 0x7795770ae2254bafUL },
        { "m13", -1, -1, 0x38c4415d7828d020UL, 0x481f962407e84ea0UL },
        { "t02", -1, -1, 0xe408c242e68d82e8UL, 0xcd11bd0321cb1b27UL },
    };

    [InstallTheory]
    [MemberData(nameof(Pinned))]
    public void OffDrawsTheGridToTheBit(string mission, double ax, double az, ulong meshes, ulong heights)
    {
        var (w, cx, cz) = Load(mission, ax, az);
        ulong hm = Meshes(w, cx, cz), hh = Heights(w, cx, cz);
        log.WriteLine($"{mission}: meshes 0x{hm:x16}, heights 0x{hh:x16}");
        Assert.Equal(meshes, hm);
        Assert.Equal(heights, hh);
    }

    public static readonly TheoryData<string, double, double> Places = new()
    {
        { "a01", 2300, 50100 },
        { "m13", -1, -1 },
        { "t02", -1, -1 },
    };

    /// <summary>
    /// On, the 1997 look draws the modern look's levels (TerrainNode.Smooth1997): at the levels it draws by distance (1.25, 2.5 and 5 m), every
    /// vertex stands on that level's drawn ground (DrawnGround, what the drop shadows, skid marks, slicks and clutter read), the finest on
    /// the cars' own ground; and its sample coordinates (the ground texture's, 8 samples a repeat) are where it stands, as the grid's are.
    /// </summary>
    [InstallTheory]
    [MemberData(nameof(Places))]
    public void OnDrawsTheGroundTheCarsDriveOn(string mission, double ax, double az)
    {
        var (w, cx, cz) = Load(mission, ax, az);
        w.SmoothTerrain = true;
        var surf = ModernTerrain.Of(w).Make();
        var cars = new DrawnGround(surf, w.Terrain);   // the simulation's (Ground.Smooth), made on its own
        var pages = DrawnGround.For(surf, w.Terrain);  // the drawing's, which the meshes hand their points to
        // the meshes about the place, which hand their points to the drawing's pages, and the pages beyond them a query near an edge reads
        var meshes = About(w, cx, cz).SelectMany(o => Enumerable.Range(0, 3).Select(l => (o.X0, o.Z0, L: l, M: TerrainLodMesh.Build(surf, o.X0, o.Z0, l)))).ToList();
        for (int dz = -2; dz <= 2; dz++)
            for (int dx = -2; dx <= 2; dx++)
                for (int l = 0; l <= 2; l++)
                    if (pages.Covers(cx + dx, cz + dz)) pages.Get(cx + dx, cz + dz, l);
        double worst0 = 0, worstL = 0, worstUv = 0;
        int n = 0;
        foreach (var (x0, z0, level, m) in meshes)
            for (int k = 0; k < m.Vertices.Length; k++)
            {
                // chunk-local Godot frame: the node stands at (5 x0, 0, -5 z0), z mirrored
                double gx = m.Vertices[k].X + x0 * 5.0, gz = -m.Vertices[k].Z + z0 * 5.0, y = m.Vertices[k].Y;
                worstUv = Math.Max(worstUv, Math.Max(Math.Abs(m.Uv[k].X * 5.0 - gx), Math.Abs(m.Uv[k].Y * 5.0 - gz)));
                // a vertex of a moved point may stand under a neighbour's fold (the highest triangle is the ground): only those that did not
                int i = k % (TerrainLodMesh.Quads(level) + 1), j = k / (TerrainLodMesh.Quads(level) + 1);
                double step = (double)TerrainNode.Chunk / TerrainLodMesh.Quads(level);
                if (Math.Abs(gx - (x0 + i * step) * 5) > 1e-3 || Math.Abs(gz - (z0 + j * step) * 5) > 1e-3) continue;
                Assert.True(pages.TryHeight(gx, gz, level, out float hl), $"level {level} page at {gx:0.0},{gz:0.0}");
                worstL = Math.Max(worstL, Math.Abs(hl - y));
                if (level == 0)
                {
                    Assert.True(cars.TryQuery(gx, gz, out float h0, out _));
                    worst0 = Math.Max(worst0, Math.Abs(h0 - y));
                }
                n++;
            }
        log.WriteLine($"{mission}: {n} vertices; finest on the cars' ground within {worst0 * 1000:0.000} mm, each level on its drawn ground within {worstL * 1000:0.000} mm; texture coordinates within {worstUv * 1000:0.000} mm");
        // chunk-local floats against game-frame ones: a few float steps of a 50 km coordinate
        Assert.True(worst0 < 0.002, $"finest level {worst0} m off the cars' ground");
        Assert.True(worstL < 0.002, $"a level {worstL} m off its drawn ground");
        Assert.True(worstUv < 0.01, $"texture coordinates {worstUv} m off");
    }

    /// <summary>
    /// The levels' 1997 shader (terrain_faithful_lod.gdshader) lights a vertex from the gradient its normal gives, (-n.x / n.y, n.z / n.y)
    /// in Godot's frame: the grid's own normals give back the gradient its mesh carries (UV2), the engine's light's input.
    /// </summary>
    [InstallTheory]
    [MemberData(nameof(Places))]
    public void TheLevelsShaderReadsTheGridsGradientFromItsNormal(string mission, double ax, double az)
    {
        var (w, cx, cz) = Load(mission, ax, az);
        var (_, nrm, _, uv2, _) = TerrainNode.FaithfulArrays(w, cx * TerrainNode.Chunk, cz * TerrainNode.Chunk);
        double worst = 0;
        for (int k = 0; k < nrm.Length; k++)
        {
            double gx = -nrm[k].X / nrm[k].Y, gz = nrm[k].Z / nrm[k].Y;
            worst = Math.Max(worst, Math.Max(Math.Abs(gx - uv2[k].X), Math.Abs(gz - uv2[k].Y)) / Math.Max(1, Math.Abs(uv2[k].X) + Math.Abs(uv2[k].Y)));
        }
        Assert.True(worst < 1e-5, $"gradient {worst} off");
    }
}
