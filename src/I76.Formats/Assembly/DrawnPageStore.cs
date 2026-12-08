using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;

namespace I76.Formats.Assembly;

/// <summary>
/// The drawn ground's finest pages kept on disk (<see cref="DrawnGround.Store"/>), in the bake cache beside the surface they come from:
/// a page made once (by the simulation, the plants or a mesh) is read back the next time it is needed, this visit or the next, instead
/// of being worked out again. Keyed by the surface's key, this build of the code (its module's version id: any change to how a point is
/// worked out makes new keys) and the switches that reshape the drawn ground; the cache's own checksum guards each file. A page read back
/// is the page made, to the bit (heights, shading heights and folds; the plan positions stored as their difference from the grid's).
/// Written on one background thread, one file a page (about 40 to 90 KB).
/// </summary>
public sealed class DrawnPageStore
{
    private const int Format = 1;
    private const string Kind = "pages";
    private readonly BakeCache _cache;
    private readonly string _prefix;
    private readonly ConcurrentDictionary<long, bool> _known = new();
    private readonly BlockingCollection<DrawnGround.Page> _writes = new(new ConcurrentQueue<DrawnGround.Page>(), 256);
    private int _written;

    public DrawnPageStore(BakeCache cache, string surfaceKey, string shape)
    {
        _cache = cache;
        using var k = new BakeCache.Key("drawn-page");
        k.Add(Format).Add(surfaceKey).Add(shape).Add(typeof(DrawnPageStore).Assembly.ManifestModule.ModuleVersionId.ToString());
        _prefix = k.Finish()[..32];
        var t = new Thread(Writer) { IsBackground = true, Name = "DrawnGround page store", Priority = ThreadPriority.BelowNormal };
        t.Start();
    }

    /// <summary>Pages read back and written this session (for the frame profile and the build trace).</summary>
    public static int Loaded, Saved;

    private static long Id(int cx, int cz) => ((long)cx << 32) | (uint)cz;
    private string KeyOf(int cx, int cz) => $"{_prefix}-{cx}-{cz}";

    /// <summary>The finest page of chunk (cx, cz) if it was kept, else null.</summary>
    public DrawnGround.Page? Load(int cx, int cz)
    {
        if (_known.TryGetValue(Id(cx, cz), out bool have) && !have) return null;
        var blobs = _cache.Read(Kind, KeyOf(cx, cz));
        var p = blobs is null ? null : Decode(blobs, cx, cz);
        _known[Id(cx, cz)] = p is not null;
        if (p is not null) Interlocked.Increment(ref Loaded);
        return p;
    }

    /// <summary>Keeps a finest page (in the background; once a session per chunk).</summary>
    public void Save(DrawnGround.Page p)
    {
        if (p.Level != 0 || p.Shade is null) return;
        if (_known.TryGetValue(Id(p.X0 / DrawnGround.Chunk, p.Z0 / DrawnGround.Chunk), out bool have) && have) return;
        _known[Id(p.X0 / DrawnGround.Chunk, p.Z0 / DrawnGround.Chunk)] = true;
        _writes.TryAdd(p);   // full: that page is made again next time
    }

    private void Writer()
    {
        foreach (var p in _writes.GetConsumingEnumerable())
        {
            try
            {
                if (_cache.Write(Kind, KeyOf(p.X0 / DrawnGround.Chunk, p.Z0 / DrawnGround.Chunk), Encode(p), parallel: false, trim: false))
                    Interlocked.Increment(ref Saved);
                if (++_written % 64 == 0) _cache.Trim();
            }
            catch (Exception) { }   // a page not kept is made again
        }
    }

    // a page as blobs: the heights' bits as differences along each row (the first from the row above's first), the shading heights'
    // bits XOR the heights', the plan positions' bits XOR the grid's, and the folds one bit each
    private static List<BakeCache.Blob> Encode(DrawnGround.Page p)
    {
        int n = p.Quads + 1, q = p.Quads;
        var y = new int[n * n];
        var sh = new int[n * n];
        var px = new int[n * n];
        var pz = new int[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int k = j * n + i;
                int b = BitConverter.SingleToInt32Bits(p.V[k].Y);
                int prev = i > 0 ? BitConverter.SingleToInt32Bits(p.V[k - 1].Y) : j > 0 ? BitConverter.SingleToInt32Bits(p.V[k - n].Y) : 0;
                y[k] = unchecked(b - prev);
                sh[k] = BitConverter.SingleToInt32Bits(p.Shade![k]) ^ b;
                var g = Grid(p.X0, p.Z0, i, j);
                px[k] = BitConverter.SingleToInt32Bits(p.V[k].X) ^ BitConverter.SingleToInt32Bits(g.X);
                pz[k] = BitConverter.SingleToInt32Bits(p.V[k].Z) ^ BitConverter.SingleToInt32Bits(g.Y);
            }
        var main = new byte[(q * q + 7) / 8];
        for (int k = 0; k < q * q; k++) if (p.Main[k]) main[k >> 3] |= (byte)(1 << (k & 7));
        static byte[] B(int[] a) => MemoryMarshal.AsBytes(a.AsSpan()).ToArray();
        return [new(0, 0, B([p.X0, p.Z0, n])), new(1, 0, Shuffle(B(y))), new(2, 0, Shuffle(B(sh))), new(3, 0, Shuffle(B(px))), new(4, 0, Shuffle(B(pz))), new(5, 0, main)];
    }

    private static DrawnGround.Page? Decode(List<BakeCache.Blob> b, int cx, int cz)
    {
        int n = DrawnGround.Quads + 1, q = DrawnGround.Quads;
        if (b.Count != 6 || b[0].Data.Length != 12) return null;
        var head = MemoryMarshal.Cast<byte, int>(b[0].Data);
        if (head[0] != cx * DrawnGround.Chunk || head[1] != cz * DrawnGround.Chunk || head[2] != n) return null;
        for (int t = 1; t <= 4; t++) if (b[t].Data.Length != n * n * 4) return null;
        if (b[5].Data.Length != (q * q + 7) / 8) return null;
        var y = MemoryMarshal.Cast<byte, int>(Unshuffle(b[1].Data));
        var sh = MemoryMarshal.Cast<byte, int>(Unshuffle(b[2].Data));
        var px = MemoryMarshal.Cast<byte, int>(Unshuffle(b[3].Data));
        var pz = MemoryMarshal.Cast<byte, int>(Unshuffle(b[4].Data));
        int x0 = head[0], z0 = head[1];
        var v = new Vector3[n * n];
        var shade = new float[n * n];
        var bits = new int[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int k = j * n + i;
                int prev = i > 0 ? bits[k - 1] : j > 0 ? bits[k - n] : 0;
                bits[k] = unchecked(y[k] + prev);
                var g = Grid(x0, z0, i, j);
                v[k] = new Vector3(BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(g.X) ^ px[k]), BitConverter.Int32BitsToSingle(bits[k]),
                    BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(g.Y) ^ pz[k]));
                shade[k] = BitConverter.Int32BitsToSingle(sh[k] ^ bits[k]);
            }
        var main = new bool[q * q];
        for (int k = 0; k < q * q; k++) main[k] = (b[5].Data[k >> 3] & (1 << (k & 7))) != 0;
        return DrawnGround.Make(x0, z0, 0, v, shade, main);
    }

    /// <summary>Where a finest page's vertex lies in plan with no relief (game frame, metres), as a surface's Point works it out.</summary>
    private static Vector2 Grid(int x0, int z0, int i, int j) =>
        new((float)((x0 + i * DrawnGround.Step) * DrawnGround.Spacing), (float)((z0 + j * DrawnGround.Step) * DrawnGround.Spacing));

    // the bytes of each 4-byte value grouped by place (all lowest bytes, then the next...): the high bytes of small differences pack well
    private static byte[] Shuffle(byte[] a)
    {
        int n = a.Length / 4;
        var o = new byte[a.Length];
        for (int k = 0; k < n; k++)
            for (int c = 0; c < 4; c++) o[c * n + k] = a[k * 4 + c];
        return o;
    }

    private static byte[] Unshuffle(byte[] a)
    {
        int n = a.Length / 4;
        var o = new byte[a.Length];
        for (int k = 0; k < n; k++)
            for (int c = 0; c < 4; c++) o[k * 4 + c] = a[c * n + k];
        return o;
    }
}
