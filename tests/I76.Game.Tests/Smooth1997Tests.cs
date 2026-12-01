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
}
