using System.Security.Cryptography;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// A fingerprint of Smooth Terrain's ground (<see cref="DrawnGround"/>), for a network game to check that a client's is the host's
/// (docs/multiplayer.md "The ground"): SHA-256 over the smoothed surface's arrays (<see cref="IMapSurface.ToBlobs"/>, what its whole-map
/// build worked out) and a sample of its drawn points (16 a chunk, a 4 × 4 lattice of the finest level's vertices), where the drawing has chunks.
/// The surface's maths are IEEE arithmetic and DetMath's, so every machine should come to the same bits; this says when one does not.
/// </summary>
public static class GroundHash
{
    private const string Tag = "I26GROUND1";

    /// <summary>The fingerprint of the ground a surface draws (null for a surface that is not held whole: a map too big, BlockedSurface).</summary>
    public static byte[]? Of(ITerrainSurface surface, TerrainTiles tiles)
    {
        if (surface is not IMapSurface map) return null;
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(System.Text.Encoding.ASCII.GetBytes(Tag));
        Span<byte> b = stackalloc byte[16];
        foreach (var blob in map.ToBlobs())
        {
            BitConverter.TryWriteBytes(b, blob.Tag);
            BitConverter.TryWriteBytes(b[8..], blob.Meta);
            BitConverter.TryWriteBytes(b[12..], blob.Data.Length);
            h.AppendData(b);
            h.AppendData(blob.Data);
        }
        var g = new DrawnGround(surface, tiles);
        var chunks = new List<(int Cx, int Cz)>();
        const int grid = MissionFile.ZmapGrid * TerrainTiles.Tile / DrawnGround.Chunk;
        for (int cz = 0; cz < grid; cz++)
            for (int cx = 0; cx < grid; cx++)
                if (g.Covers(cx, cz)) chunks.Add((cx, cz));
        const int per = 4, every = DrawnGround.Quads / per;
        var pts = new int[chunks.Count * per * per * 3];
        Parallel.For(0, chunks.Count, k =>
        {
            var (cx, cz) = chunks[k];
            for (int j = 0; j < per; j++)
                for (int i = 0; i < per; i++)
                {
                    var p = DrawnGround.Vertex(surface, cx * DrawnGround.Chunk, cz * DrawnGround.Chunk, i * every + every / 2, j * every + every / 2);
                    int o = ((k * per + j) * per + i) * 3;
                    pts[o] = BitConverter.SingleToInt32Bits(p.X);
                    pts[o + 1] = BitConverter.SingleToInt32Bits(p.Y);
                    pts[o + 2] = BitConverter.SingleToInt32Bits(p.Z);
                }
        });
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pts.AsSpan()));
        return h.GetHashAndReset();
    }

    /// <summary>A fingerprint's first 8 bytes, hex: how the log names it.</summary>
    public static string Short(byte[]? hash) => hash is null ? "none" : Convert.ToHexString(hash, 0, Math.Min(8, hash.Length)).ToLowerInvariant();
}
