using System.Numerics;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// The modern look's drawn terrain as a surface the simulation can stand on (Play Options' Smooth Terrain Physics,
/// docs/deviations.md): the very triangles the finest level of detail draws (TerrainLodMesh level 0: a vertex every 1.25 m at
/// <see cref="ITerrainSurface.Point"/>, each 5 m cell's quads folded along the diagonal <see cref="TerrainSplit"/> picks), per
/// 32-sample chunk where the map has a tile, as the drawing has its chunks. A point of free ground is drawn moved in plan
/// too (its relief along the softened surface's normal, at most <see cref="Reach"/>), so the height at (x, z) is that of the
/// highest triangle over it in plan: a fold (an overhang of the relief) stands as a wall down to the ground under it.
/// <para>
/// A chunk's page is made the first time a query needs it (about 17 000 points; a few milliseconds over the cores) and its
/// neighbours are made then on the pool, so a car rarely waits for one; the least used are let go past <see cref="MaxPages"/>.
/// Every page is a pure function of the surface, so when or on which thread it is made changes nothing: the same bits on every
/// machine (the surface's maths are DetMath's), which multiplayer and replays need.
/// </para>
/// </summary>
public sealed class DrawnGround
{
    /// <summary>Samples along a page's side: the drawing's chunk (TerrainNode.Chunk).</summary>
    public const int Chunk = 32;
    /// <summary>Quads along a page's side at the finest level (TerrainLodMesh.Quads(0)).</summary>
    public const int Quads = Chunk * 4;
    /// <summary>Samples between a page's vertices (1.25 m).</summary>
    public const double Step = (double)Chunk / Quads;
    /// <summary>
    /// The furthest a drawn point lies in plan from where its sample coordinates put it, metres: the relief moves a point by less
    /// than its freedom, which is at most <see cref="TerrainSurface.MaxFree"/>, and the drivable ground's bound only shortens the move.
    /// </summary>
    public const double Reach = TerrainSurface.MaxFree;
    public const double Spacing = TerrainSurface.Spacing;

    /// <summary>One chunk's finest level: its vertices (game frame, metres), its quads' folds and how far its points moved in plan.</summary>
    public sealed class Page
    {
        public required int X0 { get; init; }
        public required int Z0 { get; init; }
        /// <summary>(Quads + 1)² vertices, row by row (z, then x).</summary>
        public required Vector3[] V { get; init; }
        /// <summary>Quads² quads: true folds along (i, j)–(i+1, j+1), false along (i+1, j)–(i, j+1).</summary>
        public required bool[] Main { get; init; }
        /// <summary>The furthest any vertex lies in plan from its grid point, metres.</summary>
        public required double Moved { get; init; }
        /// <summary>The same per block of 16×16 quads (a 20 m square, its edges' vertices included), 8×8 blocks row by row.</summary>
        public required double[] BlockMoved { get; init; }
    }

    /// <summary>Quads along a block's side (<see cref="Page.BlockMoved"/>).</summary>
    public const int BlockQuads = 16;
    private const int Blocks = Quads / BlockQuads;

    // a slot for every chunk of the 80×80 grid, made on first use
    private const int Grid = MissionFile.ZmapGrid * TerrainTiles.Tile / Chunk;
    private readonly ITerrainSurface _surf;
    private readonly TerrainTiles _tiles;
    private readonly Lazy<Page>?[] _pages = new Lazy<Page>?[Grid * Grid];
    private readonly long[] _used = new long[Grid * Grid];
    private readonly bool[] _touched = new bool[Grid * Grid];
    private readonly object _trim = new();
    private long _tick;
    private int _count;

    /// <summary>The most pages kept (~200 KB each); past it the least recently used are let go and made again if asked for.</summary>
    public int MaxPages { get; init; } = 384;

    public ITerrainSurface Surface => _surf;
    public int PageCount => Volatile.Read(ref _count);

    public DrawnGround(ITerrainSurface surface, TerrainTiles tiles)
    {
        _surf = surface;
        _tiles = tiles;
    }

    /// <summary>Whether the drawing has a chunk at chunk coordinates (cx, cz): its sample corner (32·cx, 32·cz) lies in a tile of the map.</summary>
    public bool Covers(int cx, int cz)
    {
        if (cx < 0 || cz < 0 || cx >= Grid || cz >= Grid) return false;
        return _tiles.TileAt(cz * Chunk / TerrainTiles.Tile, cx * Chunk / TerrainTiles.Tile) != MissionFile.ZmapEmpty;
    }

    /// <summary>The drawn point (i, j) of the chunk at sample corner (x0, z0): what TerrainLodMesh level 0 puts there.</summary>
    public static Vector3 Vertex(ITerrainSurface s, int x0, int z0, int i, int j) => s.Point(x0 + i * Step, z0 + j * Step, out _);

    private Lazy<Page> Slot(int cx, int cz, out bool made)
    {
        int k = cz * Grid + cx;
        made = false;
        var lz = Volatile.Read(ref _pages[k]);
        if (lz is not null) return lz;
        var mine = new Lazy<Page>(() => Build(cx, cz));
        lz = Interlocked.CompareExchange(ref _pages[k], mine, null) ?? mine;
        if (ReferenceEquals(lz, mine)) { made = true; Interlocked.Increment(ref _count); }
        return lz;
    }

    /// <summary>The page of chunk (cx, cz), made now if it is not there (<see cref="Covers"/> it first).</summary>
    public Page Get(int cx, int cz)
    {
        int k = cz * Grid + cx;
        var p = Slot(cx, cz, out bool made).Value;
        _used[k] = Interlocked.Increment(ref _tick);
        // the first query on this page: its neighbours on the pool, so a car driving on finds them made
        if (!_touched[k]) { _touched[k] = true; Prefetch(cx, cz); }
        if (made && Volatile.Read(ref _count) > MaxPages) Trim(k);
        return p;
    }

    /// <summary>Makes the pages about chunk (cx, cz) on the pool (the ones not made yet).</summary>
    public void Prefetch(int cx, int cz, int radius = 1)
    {
        for (int dz = -radius; dz <= radius; dz++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int x = cx + dx, z = cz + dz;
                if (!Covers(x, z) || Volatile.Read(ref _pages[z * Grid + x]) is not null) continue;
                var lazy = Slot(x, z, out bool made);
                if (made) Task.Run(() => { _ = lazy.Value; _used[z * Grid + x] = Interlocked.Increment(ref _tick); });
            }
    }

    /// <summary>Makes every page within <paramref name="radius"/> metres of (x, z) now, over the cores (a mission's start about its cars).</summary>
    public void Warm(double x, double z, double radius)
    {
        int cx0 = ChunkOf(x - radius), cx1 = ChunkOf(x + radius), cz0 = ChunkOf(z - radius), cz1 = ChunkOf(z + radius);
        var keys = new List<(int, int)>();
        for (int cz = cz0; cz <= cz1; cz++)
            for (int cx = cx0; cx <= cx1; cx++)
                if (Covers(cx, cz)) keys.Add((cx, cz));
        Parallel.ForEach(keys, k => _ = Slot(k.Item1, k.Item2, out _).Value);
    }

    private static int ChunkOf(double world) => (int)Math.Floor(world / Spacing / Chunk);

    private void Trim(int keep)
    {
        lock (_trim)
        {
            if (Volatile.Read(ref _count) <= MaxPages) return;
            var made = new List<int>();
            for (int k = 0; k < _pages.Length; k++)
                if (k != keep && Volatile.Read(ref _pages[k]) is { IsValueCreated: true }) made.Add(k);
            // the least recently used go; what a thread already holds stays valid in its hands
            foreach (int k in made.OrderBy(k => _used[k]).Take(Volatile.Read(ref _count) - MaxPages * 3 / 4))
            {
                Volatile.Write(ref _pages[k], null);
                _touched[k] = false;
                Interlocked.Decrement(ref _count);
            }
        }
    }

    /// <summary>Chunk (cx, cz)'s finest level, as TerrainLodMesh.Build makes it.</summary>
    public Page Build(int cx, int cz)
    {
        int x0 = cx * Chunk, z0 = cz * Chunk;
        const int n = Quads + 1;
        var v = new Vector3[n * n];
        var moved = new double[n * n];
        var surf = _surf;
        Parallel.For(0, n, j =>
        {
            for (int i = 0; i < n; i++)
            {
                var p = v[j * n + i] = Vertex(surf, x0, z0, i, j);
                double dx = p.X - (x0 + i * Step) * Spacing, dz = p.Z - (z0 + j * Step) * Spacing;
                moved[j * n + i] = Math.Sqrt(dx * dx + dz * dz);
            }
        });
        var blocks = new double[Blocks * Blocks];
        for (int b = 0; b < blocks.Length; b++)
        {
            int bi = b % Blocks, bj = b / Blocks;
            double m = 0;
            for (int j = bj * BlockQuads; j <= (bj + 1) * BlockQuads; j++)
                for (int i = bi * BlockQuads; i <= (bi + 1) * BlockQuads; i++)
                    m = Math.Max(m, moved[j * n + i]);
            blocks[b] = m;
        }
        var split = new TerrainSplit.Window(surf, x0, z0, Chunk);
        var main = new bool[Quads * Quads];
        for (int j = 0; j < Quads; j++)
            for (int i = 0; i < Quads; i++)
                main[j * Quads + i] = split.Main(0, i, j);
        return new Page { X0 = x0, Z0 = z0, V = v, Main = main, Moved = blocks.Max(), BlockMoved = blocks };
    }

    /// <summary>
    /// The drawn ground's height (metres) and face normal (game frame, up) at world (x, z): the highest drawn triangle over the point
    /// in plan. False where the drawing has no chunk there (past the map's tiles: the outside ground, which the caller has as it was).
    /// </summary>
    public bool TryQuery(double x, double z, out float height, out Vector3 normal)
    {
        double fx = x / Spacing, fz = z / Spacing, rs = Reach / Spacing;
        double best = double.NegativeInfinity;
        Vector3 bn = Vector3.UnitY;
        bool found = false;
        int hx = (int)Math.Floor(fx / Chunk), hz = (int)Math.Floor(fz / Chunk);
        if (Covers(hx, hz)) Scan(Get(hx, hz), fx, fz, ref best, ref bn, ref found);
        // the chunks about it whose moved points might reach it (none moves further than Reach): only near a chunk's edge
        double ux = fx - hx * Chunk, uz = fz - hz * Chunk;
        int cx0 = ux < rs ? hx - 1 : hx, cx1 = ux > Chunk - rs ? hx + 1 : hx, cz0 = uz < rs ? hz - 1 : hz, cz1 = uz > Chunk - rs ? hz + 1 : hz;
        for (int cz = cz0; cz <= cz1; cz++)
            for (int cx = cx0; cx <= cx1; cx++)
            {
                if (cx == hx && cz == hz || !Covers(cx, cz)) continue;
                double ox = Math.Max(0, Math.Max(cx * Chunk - fx, fx - (cx + 1) * Chunk)), oz = Math.Max(0, Math.Max(cz * Chunk - fz, fz - (cz + 1) * Chunk));
                if (ox * ox + oz * oz > rs * rs) continue;
                Scan(Get(cx, cz), fx, fz, ref best, ref bn, ref found);
            }
        height = (float)best;
        normal = bn;
        return found;
    }

    private static void Scan(Page pg, double fx, double fz, ref double best, ref Vector3 bn, ref bool found)
    {
        // a triangle covers the point only if one of its corners moved at least the point's distance from its quad's square: the
        // page's furthest move, then the furthest of the blocks within that of the point
        double r0 = pg.Moved / Spacing + 1e-9;
        double lx = fx - pg.X0, lz = fz - pg.Z0;
        if (lx < -r0 || lz < -r0 || lx > Chunk + r0 || lz > Chunk + r0) return;
        const double bs = BlockQuads * Step;
        int bi0 = Math.Max(0, (int)Math.Floor((lx - r0) / bs)), bi1 = Math.Min(Blocks - 1, (int)Math.Floor((lx + r0) / bs));
        int bj0 = Math.Max(0, (int)Math.Floor((lz - r0) / bs)), bj1 = Math.Min(Blocks - 1, (int)Math.Floor((lz + r0) / bs));
        double r = 0;
        for (int bj = bj0; bj <= bj1; bj++)
            for (int bi = bi0; bi <= bi1; bi++)
                r = Math.Max(r, pg.BlockMoved[bj * Blocks + bi]);
        r = r / Spacing + 1e-9;
        if (lx < -r || lz < -r || lx > Chunk + r || lz > Chunk + r) return;
        int i0 = Math.Max(0, (int)Math.Floor((lx - r) / Step)), i1 = Math.Min(Quads - 1, (int)Math.Floor((lx + r) / Step));
        int j0 = Math.Max(0, (int)Math.Floor((lz - r) / Step)), j1 = Math.Min(Quads - 1, (int)Math.Floor((lz + r) / Step));
        double px = fx * Spacing, pz = fz * Spacing;
        const int n = Quads + 1;
        var v = pg.V;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int a = j * n + i, b = a + 1, c = a + n, d = c + 1;
                // the drawing's two triangles of the quad (TerrainLodMesh: a-c-d and a-d-b, or a-c-b and b-c-d)
                if (pg.Main[j * Quads + i])
                {
                    Tri(v[a], v[c], v[d], px, pz, ref best, ref bn, ref found);
                    Tri(v[a], v[d], v[b], px, pz, ref best, ref bn, ref found);
                }
                else
                {
                    Tri(v[a], v[c], v[b], px, pz, ref best, ref bn, ref found);
                    Tri(v[b], v[c], v[d], px, pz, ref best, ref bn, ref found);
                }
            }
    }

    /// <summary>The triangle's height over (px, pz) if it covers it in plan, kept if higher than the best so far, with its face normal.</summary>
    private static void Tri(Vector3 A, Vector3 B, Vector3 C, double px, double pz, ref double best, ref Vector3 bn, ref bool found)
    {
        double ux = (double)B.X - A.X, uz = (double)B.Z - A.Z, wx = (double)C.X - A.X, wz = (double)C.Z - A.Z;
        double det = ux * wz - wx * uz;
        if (det == 0) return;   // edge-on in plan: its neighbours have the point
        double qx = px - A.X, qz = pz - A.Z;
        double l1 = (qx * wz - wx * qz) / det, l2 = (ux * qz - qx * uz) / det;
        const double eps = 1e-9;
        if (l1 < -eps || l2 < -eps || l1 + l2 > 1 + eps) return;
        double uy = (double)B.Y - A.Y, wy = (double)C.Y - A.Y;
        double h = A.Y + l1 * uy + l2 * wy;
        if (found && h <= best) return;
        best = h; found = true;
        // (B − A) × (C − A), turned up
        double nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (ny < 0) len = -len;
        bn = new Vector3((float)(nx / len), (float)(ny / len), (float)(nz / len));
    }

    /// <summary>A hash of the pages of these chunks (every vertex's bits and every fold): what a test pins, the same on every machine.</summary>
    public ulong Hash(IEnumerable<(int Cx, int Cz)> chunks)
    {
        ulong h = 14695981039346656037UL;
        void Add(uint u) { for (int k = 0; k < 4; k++) { h = (h ^ (byte)(u >> (8 * k))) * 1099511628211UL; } }
        foreach (var (cx, cz) in chunks)
        {
            if (!Covers(cx, cz)) continue;
            var p = Get(cx, cz);
            Add((uint)cx); Add((uint)cz);
            foreach (var q in p.V) { Add(BitConverter.SingleToUInt32Bits(q.X)); Add(BitConverter.SingleToUInt32Bits(q.Y)); Add(BitConverter.SingleToUInt32Bits(q.Z)); }
            foreach (bool m in p.Main) Add(m ? 1u : 0u);
        }
        return h;
    }
}
