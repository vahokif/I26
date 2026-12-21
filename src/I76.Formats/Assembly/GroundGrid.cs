using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// The ground the cars drive on with Smooth Terrain, as integers (docs/deviations.md "Smooth Terrain", docs/multiplayer.md "The
/// ground"): the finest drawn level of every chunk the map has (<see cref="DrawnGround"/>: a vertex every 1.25 m, which Smooth
/// Terrain's surface never moves in plan), each vertex's height in whole millimetres and each quad's fold. Every height and normal the
/// simulation asks of the smoothed ground comes from here (<see cref="TryQuery"/>: the quad's triangle by its fold, integer corners,
/// IEEE arithmetic only), so every machine that holds the same grid drives on the same bits, whatever its own float surface would
/// have made. The host (or single player) builds it from its surface once per map (<see cref="Build"/>, kept on disk by
/// <see cref="GroundStore"/>); a client downloads the host's.
/// <para>
/// Sent and kept as <see cref="Packed"/>: each vertex's offset from the original's bilinear surface (the tiles' samples, in mm),
/// predicted from its left, upper and upper-left neighbours by the median edge detector (MED, as JPEG-LS), the residuals as zigzag
/// varints, each chunk on its own (so it unpacks over the cores), then each covered chunk's folds as bits, all behind a small header,
/// packed with zlib (deflate 9) in 1 MB pieces. Its identity
/// (<see cref="Hash"/>) is SHA-256 over the unpacked payload, the same whatever zlib made of it.
/// </para>
/// </summary>
public sealed class GroundGrid
{
    /// <summary>The payload's layout and the rules it is made by; bumped with any change.</summary>
    public const int Format = 1;
    /// <summary>Vertices per sample along a side (1.25 m apart).</summary>
    public const int Per = 4;
    /// <summary>Quads along a chunk's side, and vertices.</summary>
    public const int Q = DrawnGround.Quads, N = Q + 1;
    /// <summary>The mm a quad spans.</summary>
    private const double QuadMm = DrawnGround.Spacing * 1000 / Per;
    private const int FoldWords = Q * Q / 64;
    private const int MaxChunks = MissionFile.ZmapGrid * TerrainTiles.Tile / DrawnGround.Chunk;
    private static ReadOnlySpan<byte> Magic => "I26G"u8;
    /// <summary>The most a payload may unpack to (T02, the biggest stock map, is 17 MB).</summary>
    private const int MaxPayload = 512 << 20;

    /// <summary>The chunks' rectangle (chunk coordinates, 32 samples each).</summary>
    public int Cx0 { get; }
    public int Cz0 { get; }
    public int Cw { get; }
    public int Ch { get; }
    /// <summary>SHA-256 of the payload: what a join names it by and a client checks a download against.</summary>
    public byte[] Hash { get; }
    /// <summary>How many chunks it covers.</summary>
    public int Chunks { get; }

    private readonly int[]?[] _h;       // per chunk: N × N heights, mm, row by row (z, then x); null where the map has no tile
    private readonly ulong[]?[] _fold;  // per chunk: Q × Q bits, row by row; set: the quad folds along (i, j)–(i+1, j+1)
    private Task<byte[]>? _packed;
    private readonly object _packLock = new();

    private readonly TerrainTiles _tiles;

    private GroundGrid(int cx0, int cz0, int cw, int ch, int[]?[] h, ulong[]?[] fold, byte[] hash, TerrainTiles tiles)
    {
        Cx0 = cx0; Cz0 = cz0; Cw = cw; Ch = ch; _tiles = tiles;
        _h = h; _fold = fold; Hash = hash;
        Chunks = h.Count(a => a is not null);
    }

    /// <summary>The hash's first 8 bytes, hex: how the log names a grid.</summary>
    public string ShortHash => GroundHash.Short(Hash);

    /// <summary>Whether chunk (cx, cz) is in the grid.</summary>
    public bool Covers(int cx, int cz) => Chunk(cx, cz) >= 0;

    /// <summary>Whether this grid is of the map of <paramref name="tiles"/> (the same tiles object, or the same terrain).</summary>
    public bool Fits(TerrainTiles tiles) => ReferenceEquals(tiles, _tiles) || tiles.ContentHash() == _tiles.ContentHash();

    private int Chunk(int cx, int cz)
    {
        int ci = cx - Cx0, cj = cz - Cz0;
        if ((uint)ci >= (uint)Cw || (uint)cj >= (uint)Ch) return -1;
        int k = cj * Cw + ci;
        return _h[k] is null ? -1 : k;
    }

    /// <summary>Vertex (i, j) of chunk (cx, cz) in mm (the chunk must be covered).</summary>
    public int HeightMm(int cx, int cz, int i, int j) => _h[Chunk(cx, cz)]![j * N + i];

    /// <summary>Whether quad (i, j) of chunk (cx, cz) folds along (i, j)–(i+1, j+1).</summary>
    public bool Main(int cx, int cz, int i, int j) => Bit(_fold[Chunk(cx, cz)]!, j * Q + i);

    private static bool Bit(ulong[] f, int q) => ((f[q >> 6] >> (q & 63)) & 1) != 0;

    /// <summary>
    /// The smoothed ground's height (metres) and face normal (game frame, up) at world (x, z): the triangle of the quad over the point
    /// (the quad folded as the drawing folds it), its corners' integer heights. False off the grid's chunks (past the map's tiles: the
    /// original's ground there, as <see cref="DrawnGround.TryQuery"/>). Integer and IEEE arithmetic only: the same bits on every machine.
    /// </summary>
    public bool TryQuery(double x, double z, out float height, out Vector3 normal)
    {
        double fx = x / DrawnGround.Spacing, fz = z / DrawnGround.Spacing;
        int cx = (int)Math.Floor(fx / DrawnGround.Chunk), cz = (int)Math.Floor(fz / DrawnGround.Chunk);
        int k = Chunk(cx, cz);
        if (k < 0) { height = 0; normal = Vector3.UnitY; return false; }
        var h = _h[k]!;
        double u = (fx - cx * DrawnGround.Chunk) * Per, v = (fz - cz * DrawnGround.Chunk) * Per;
        int i = Math.Clamp((int)Math.Floor(u), 0, Q - 1), j = Math.Clamp((int)Math.Floor(v), 0, Q - 1);
        u -= i; v -= j;
        int a = j * N + i;
        int ha = h[a], hb = h[a + 1], hc = h[a + N], hd = h[a + N + 1];
        int du, dv;
        double y;
        if (Bit(_fold[k]!, j * Q + i))
        {
            // along (i, j)–(i+1, j+1): a-c-d above the diagonal, a-d-b below
            if (v >= u) { du = hd - hc; dv = hc - ha; }
            else { du = hb - ha; dv = hd - hb; }
            y = ha + du * u + dv * v;
        }
        else if (u + v <= 1)
        {
            // along (i+1, j)–(i, j+1): a-c-b before it, b-c-d past it
            du = hb - ha; dv = hc - ha;
            y = ha + du * u + dv * v;
        }
        else
        {
            du = hd - hc; dv = hd - hb;
            y = hd - du * (1 - u) - dv * (1 - v);
        }
        height = (float)(y / 1000);
        double gx = du / QuadMm, gz = dv / QuadMm;
        double inv = 1 / Math.Sqrt(gx * gx + gz * gz + 1);
        normal = new Vector3((float)(-gx * inv), (float)inv, (float)(-gz * inv));
        return true;
    }

    /// <summary>
    /// The grid of a drawn ground: every chunk the map has, its finest page (made, kept on disk or worked out now, over the cores) with
    /// each height rounded to the millimetre. Throws for a surface that moves its points in plan (the classic one: not Smooth Terrain's).
    /// </summary>
    public static GroundGrid Build(DrawnGround g, TerrainTiles tiles)
    {
        var covered = new List<(int Cx, int Cz)>();
        for (int cz = 0; cz < MaxChunks; cz++)
            for (int cx = 0; cx < MaxChunks; cx++)
                if (g.Covers(cx, cz)) covered.Add((cx, cz));
        if (covered.Count == 0) throw new InvalidOperationException("the map has no tiles");
        int cx0 = covered.Min(c => c.Cx), cz0 = covered.Min(c => c.Cz);
        int cw = covered.Max(c => c.Cx) - cx0 + 1, ch = covered.Max(c => c.Cz) - cz0 + 1;
        var h = new int[]?[cw * ch];
        var f = new ulong[]?[cw * ch];
        Parallel.ForEach(covered, c =>
        {
            var p = g.Finest(c.Cx, c.Cz);
            if (p.Moved != 0) throw new InvalidOperationException($"the surface moves chunk {c.Cx},{c.Cz}'s points in plan: no grid of it");
            var hk = new int[N * N];
            for (int k = 0; k < hk.Length; k++) hk[k] = (int)Math.Round(p.V[k].Y * 1000.0);
            var fk = new ulong[FoldWords];
            for (int q = 0; q < Q * Q; q++) if (p.Main[q]) fk[q >> 6] |= 1UL << (q & 63);
            int k2 = (c.Cz - cz0) * cw + c.Cx - cx0;
            h[k2] = hk;
            f[k2] = fk;
        });
        var payload = Encode(cx0, cz0, cw, ch, h, f, tiles);
        return new GroundGrid(cx0, cz0, cw, ch, h, f, SHA256.HashData(payload), tiles) { _payload = payload };
    }

    private byte[]? _payload;

    /// <summary>
    /// The grid as it is sent and kept (<see cref="Pack"/>), worked out once on the pool (about a second on a big map) the first time it
    /// is asked for.
    /// </summary>
    public Task<byte[]> Packed()
    {
        lock (_packLock)
            return _packed ??= Task.Run(() =>
            {
                var payload = _payload ?? Encode(Cx0, Cz0, Cw, Ch, _h, _fold, _tiles);
                _payload = null;
                return Pack(payload);
            });
    }

    /// <summary>The grid's payload (what <see cref="Hash"/> is of), unpacked.</summary>
    public byte[] Payload() => _payload ?? Encode(Cx0, Cz0, Cw, Ch, _h, _fold, _tiles);

    /// <summary>The payload's bytes in each separately packed piece: the pieces pack and unpack over the cores, for under 1% more bytes.</summary>
    public const int Segment = 1 << 20;

    /// <summary>
    /// The payload packed with zlib at its smallest (deflate 9) in <see cref="Segment"/> pieces over the cores: the payload's length, the
    /// pieces' count and each one's packed length (u32 each), then the pieces. Not Brotli, though it packs 15–20% smaller: in the game's
    /// process .NET's Brotli can call into another copy of the Brotli library the engine has loaded (its fonts' WOFF2), and a grid's
    /// unpacking crashed there (a Linux build whose engine links the system's libbrotli); zlib's interface does not change between
    /// copies, and the bake cache uses it in the game already.
    /// </summary>
    public static byte[] Pack(byte[] payload)
    {
        int n = (payload.Length + Segment - 1) / Segment;
        var parts = new byte[n][];
        Parallel.For(0, n, i =>
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                z.Write(payload, i * Segment, Math.Min(Segment, payload.Length - i * Segment));
            parts[i] = ms.ToArray();
        });
        var all = new byte[8 + 4 * n + parts.Sum(p => p.Length)];
        BitConverter.TryWriteBytes(all, payload.Length);
        BitConverter.TryWriteBytes(all.AsSpan(4), n);
        int at = 8 + 4 * n;
        for (int i = 0; i < n; i++)
        {
            BitConverter.TryWriteBytes(all.AsSpan(8 + 4 * i), parts[i].Length);
            parts[i].CopyTo(all, at);
            at += parts[i].Length;
        }
        return all;
    }

    /// <summary>The payload of packed bytes (the pieces unpacked over the cores), or null if they are not a grid's (a bad length, a broken stream).</summary>
    public static byte[]? Unpack(byte[] packed)
    {
        if (packed.Length < 8) return null;
        int len = BitConverter.ToInt32(packed, 0), n = BitConverter.ToInt32(packed, 4);
        if (len < 16 || len > MaxPayload || n != (len + Segment - 1) / Segment || packed.Length < 8 + 4L * n) return null;
        var from = new int[n + 1];
        from[0] = 8 + 4 * n;
        for (int i = 0; i < n; i++)
        {
            int m = BitConverter.ToInt32(packed, 8 + 4 * i);
            if (m <= 0 || (long)from[i] + m > packed.Length) return null;
            from[i + 1] = from[i] + m;
        }
        if (from[n] != packed.Length) return null;
        var payload = new byte[len];
        bool ok = true;
        Parallel.For(0, n, i =>
        {
            int start = i * Segment, size = Math.Min(Segment, len - start);
            try
            {
                using var z = new ZLibStream(new MemoryStream(packed, from[i], from[i + 1] - from[i]), CompressionMode.Decompress);
                z.ReadExactly(payload, start, size);
                // nothing left over: the piece is exactly as long as it says
                if (z.ReadByte() != -1) ok = false;
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException or IOException) { ok = false; }
        });
        return ok ? payload : null;
    }

    /// <summary>
    /// The grid of packed bytes, made for the map of <paramref name="tiles"/> (the bilinear surface its offsets are from), or null if
    /// they are not a grid of this format or do not fit the map (another map's chunks). <paramref name="hash"/>: what they must hash to.
    /// </summary>
    public static GroundGrid? Open(byte[] packed, TerrainTiles tiles, byte[]? hash = null)
    {
        var payload = Unpack(packed);
        if (payload is null) return null;
        var h = SHA256.HashData(payload);
        if (hash is not null && !h.AsSpan().SequenceEqual(hash)) return null;
        var g = Decode(payload, tiles, h);
        if (g is not null) lock (g._packLock) g._packed = Task.FromResult(packed);
        return g;
    }

    // the payload: "I26G", the format, the chunk rectangle (u16 each), the covered chunks' mask (a bit each, row by row); then for each
    // covered chunk (row by row) its residuals' byte count (u32), then those residuals in the same order (each chunk's vertices row by
    // row, zigzag varints: each chunk on its own, so a grid unpacks over the cores), then each covered chunk's folds (Q × Q bits,
    // little-endian words)
    private static byte[] Encode(int cx0, int cz0, int cw, int ch, int[]?[] h, ulong[]?[] f, TerrainTiles tiles)
    {
        var ms = new MemoryStream();
        ms.Write(Magic);
        ms.WriteByte(Format);
        Span<byte> b = stackalloc byte[8];
        foreach (int v in new[] { cx0, cz0, cw, ch }) { BitConverter.TryWriteBytes(b, (ushort)v); ms.Write(b[..2]); }
        var mask = new byte[(cw * ch + 7) / 8];
        for (int k = 0; k < cw * ch; k++) if (h[k] is not null) mask[k >> 3] |= (byte)(1 << (k & 7));
        ms.Write(mask);
        var covered = Enumerable.Range(0, cw * ch).Where(k => h[k] is not null).ToArray();
        var res = new byte[covered.Length][];
        Parallel.For(0, covered.Length, t =>
        {
            int k = covered[t];
            var enc = new Encoder { Out = new MemoryStream(N * N) };
            Walk(cx0 + k % cw, cz0 + k / cw, h[k]!, tiles, ref enc);
            res[t] = enc.Out.ToArray();
        });
        foreach (var r in res) { BitConverter.TryWriteBytes(b, (uint)r.Length); ms.Write(b[..4]); }
        foreach (var r in res) ms.Write(r);
        foreach (int k in covered)
            foreach (ulong w in f[k]!) { BitConverter.TryWriteBytes(b, w); ms.Write(b); }
        return ms.ToArray();
    }

    private static GroundGrid? Decode(byte[] payload, TerrainTiles tiles, byte[] hash)
    {
        try
        {
            var p = payload.AsSpan();
            if (p.Length < 13 || !p[..4].SequenceEqual(Magic) || p[4] != Format) return null;
            int o = 5;
            int U16() { int v = BitConverter.ToUInt16(payload, o); o += 2; return v; }
            int cx0 = U16(), cz0 = U16(), cw = U16(), ch = U16();
            if (cw < 1 || ch < 1 || cx0 + cw > MaxChunks || cz0 + ch > MaxChunks || o + (cw * ch + 7) / 8 > payload.Length) return null;
            var h = new int[]?[cw * ch];
            var f = new ulong[]?[cw * ch];
            var covered = new List<int>();
            for (int k = 0; k < cw * ch; k++)
                if ((payload[o + (k >> 3)] & (1 << (k & 7))) != 0)
                {
                    // the chunks must be this map's (the tiles decide where the drawing has chunks)
                    int cx = cx0 + k % cw, cz = cz0 + k / cw;
                    if (tiles.TileAt(cz * DrawnGround.Chunk / TerrainTiles.Tile, cx * DrawnGround.Chunk / TerrainTiles.Tile) == MissionFile.ZmapEmpty) return null;
                    covered.Add(k);
                }
            o += (cw * ch + 7) / 8;
            if (covered.Count == 0 || o + 4L * covered.Count > payload.Length) return null;
            var from = new int[covered.Count + 1];
            from[0] = o + 4 * covered.Count;
            for (int t = 0; t < covered.Count; t++)
            {
                long next = from[t] + (long)BitConverter.ToUInt32(payload, o + 4 * t);
                if (next > payload.Length) return null;
                from[t + 1] = (int)next;
            }
            o = from[^1];
            if (payload.Length - o != covered.Count * FoldWords * 8) return null;
            bool ok = true;
            Parallel.For(0, covered.Count, t =>
            {
                int k = covered[t];
                var hk = new int[N * N];
                var dec = new Decoder { Data = payload, At = from[t], End = from[t + 1] };
                try { Walk(cx0 + k % cw, cz0 + k / cw, hk, tiles, ref dec); }
                catch (InvalidDataException) { ok = false; return; }
                if (dec.At != dec.End) { ok = false; return; }
                var fk = new ulong[FoldWords];
                int fo = o + t * FoldWords * 8;
                for (int w = 0; w < FoldWords; w++) fk[w] = BitConverter.ToUInt64(payload, fo + 8 * w);
                h[k] = hk;
                f[k] = fk;
            });
            return ok ? new GroundGrid(cx0, cz0, cw, ch, h, f, hash, tiles) : null;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or AggregateException) { return null; }
    }

    /// <summary>
    /// Every vertex of chunk (cx, cz), row by row, with its MED prediction (from its left, upper and upper-left vertices' offsets; 0 past
    /// the chunk's edge). <paramref name="visit"/> gets the vertex's offset from the bilinear surface (read from the heights: encoding)
    /// and the prediction, and returns the offset (decoding: worked out from the residual); the vertex's height is then that offset plus
    /// the bilinear surface.
    /// </summary>
    private static void Walk<T>(int cx, int cz, int[] h, TerrainTiles tiles, ref T visit) where T : struct, IVisit
    {
        const int Ns = DrawnGround.Chunk + 2;
        int sx0 = cx * DrawnGround.Chunk, sz0 = cz * DrawnGround.Chunk;
        // the samples under the chunk and one past it (0 where the map has none), in 0.1 m units
        Span<int> raw = stackalloc int[Ns * Ns];
        for (int j = 0; j < Ns; j++)
            for (int i = 0; i < Ns; i++) raw[j * Ns + i] = tiles.Height(sx0 + i, sz0 + j) ?? 0;
        var q = new int[N * N];
        for (int J = 0; J < N; J++)
        {
            int sz = J / Per, fz = J % Per;
            for (int I = 0; I < N; I++)
            {
                int k = J * N + I;
                int pred = J == 0 ? (I > 0 ? q[k - 1] : 0) : I == 0 ? q[k - N] : Med(q[k - 1], q[k - N], q[k - N - 1]);
                // the original's bilinear surface at the vertex, mm: the four samples' weights in sixteenths, times 100 mm a unit
                int sx = I / Per, fx = I % Per, r = sz * Ns + sx;
                int b16 = raw[r] * (Per - fx) * (Per - fz) + raw[r + 1] * fx * (Per - fz) + raw[r + Ns] * (Per - fx) * fz + raw[r + Ns + 1] * fx * fz;
                int baseMm = (b16 * 25 + 2) >> 2;
                q[k] = visit.Visit(h[k] - baseMm, pred);
                h[k] = q[k] + baseMm;
            }
        }
    }

    /// <summary>What <see cref="Walk"/> does at a vertex: takes its offset (encoding) or works it out (decoding) from the prediction.</summary>
    private interface IVisit { int Visit(int offset, int pred); }

    /// <summary>Encoding: the residual as a zigzag varint.</summary>
    private struct Encoder : IVisit
    {
        public MemoryStream Out;
        public int Visit(int q, int pred)
        {
            int r = q - pred;
            uint z = (uint)((r << 1) ^ (r >> 31));
            while (z >= 0x80) { Out.WriteByte((byte)(z | 0x80)); z >>= 7; }
            Out.WriteByte((byte)z);
            return q;
        }
    }

    /// <summary>Decoding: the next zigzag varint, plus the prediction.</summary>
    private struct Decoder : IVisit
    {
        public byte[] Data;
        public int At, End;
        public int Visit(int _, int pred)
        {
            uint z = 0;
            for (int sh = 0; ; sh += 7)
            {
                if (At >= End || sh > 28) throw new InvalidDataException("residuals cut short");
                byte c = Data[At++];
                z |= (uint)(c & 0x7f) << sh;
                if (c < 0x80) break;
            }
            return ((int)(z >> 1) ^ -(int)(z & 1)) + pred;
        }
    }

    private static int Med(int l, int u, int c) =>
        c >= Math.Max(l, u) ? Math.Min(l, u) : c <= Math.Min(l, u) ? Math.Max(l, u) : l + u - c;
}
