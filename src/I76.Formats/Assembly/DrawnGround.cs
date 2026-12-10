using System.Numerics;
using System.Runtime.CompilerServices;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// The modern look's drawn terrain as a surface the simulation can stand on (Play Options' Smooth Terrain,
/// docs/deviations.md): the very triangles the finest level of detail draws (TerrainLodMesh level 0: a vertex every 1.25 m at
/// <see cref="ITerrainSurface.Point"/>, each 5 m cell's quads folded along the diagonal <see cref="TerrainSplit"/> picks), per
/// 32-sample chunk where the map has a tile, as the drawing has its chunks. A point of free ground is drawn moved in plan
/// too (its relief along the softened surface's normal, at most <see cref="Reach"/>), so the height at (x, z) is that of the
/// highest triangle over it in plan: a fold (an overhang of the relief) stands as a wall down to the ground under it.
/// <para>
/// A chunk's page is made the first time a query needs it (about 17 000 points; a few milliseconds over the cores), and the chunks each
/// car is heading for are made in the background first (<see cref="AheadOf"/>: one thread, one page at a time), so a car rarely waits for
/// one; the least used are let go past <see cref="MaxPages"/>.
/// Every page is a pure function of the surface, so when or on which thread it is made changes nothing: the same bits on every
/// machine (the surface's maths are DetMath's), which multiplayer and replays need.
/// </para>
/// <para>
/// The pages are also the drawing's own points, shared per surface (<see cref="For"/>): the coarser levels 1 to 3 (2.5, 5 and 10 m)
/// are kept as pages of their own, which the terrain's meshes hand over as they are built (<see cref="Offer"/>); what is laid on
/// the drawn ground (the drop shadows, the skid marks) reads the level drawn there without making anything on the caller's thread
/// (<see cref="TryHeight"/>), and the plants and the meshes read the finest level's points from here rather than working each out
/// again (<see cref="TryVertex"/>, <see cref="Peek"/>).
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
    /// <summary>The levels kept as pages: 0 (1.25 m) to 3 (10 m), the ones drawn within 2 km.</summary>
    public const int Levels = 4;
    /// <summary>
    /// The furthest a drawn point lies in plan from where its sample coordinates put it, metres: the relief moves a point by less
    /// than its freedom, at most <see cref="ClassicTerrainSurface.MaxFree"/> (the classic surface's relief; Smooth Terrain's moves none in plan).
    /// </summary>
    public const double Reach = ClassicTerrainSurface.MaxFree;
    public const double Spacing = TerrainSurface.Spacing;

    /// <summary>Quads along a page's side at a level (TerrainLodMesh.Quads).</summary>
    public static int QuadsAt(int level) => Quads >> level;
    /// <summary>Samples between a level's vertices.</summary>
    public static double StepAt(int level) => (double)Chunk / QuadsAt(level);

    /// <summary>One chunk's level: its vertices (game frame, metres), its quads' folds and how far its points moved in plan.</summary>
    public sealed class Page
    {
        public required int X0 { get; init; }
        public required int Z0 { get; init; }
        /// <summary>The level of detail (0 the finest); the vertices are <see cref="StepAt"/> samples apart.</summary>
        public int Level { get; init; }
        /// <summary>(Quads + 1)² vertices, row by row (z, then x).</summary>
        public required Vector3[] V { get; init; }
        /// <summary>The height each vertex's shading normal is taken from (ITerrainSurface.Point's shadeY), as V; null if not kept.</summary>
        public float[]? Shade { get; init; }
        /// <summary>Quads² quads: true folds along (i, j)–(i+1, j+1), false along (i+1, j)–(i, j+1).</summary>
        public required bool[] Main { get; init; }
        /// <summary>The furthest any vertex lies in plan from its grid point, metres.</summary>
        public required double Moved { get; init; }
        /// <summary>The same per block of 16×16 quads (a 20 m square at level 0, its edges' vertices included), row by row.</summary>
        public required double[] BlockMoved { get; init; }
        public int Quads => QuadsAt(Level);

        /// <summary>
        /// How many of quad (i, j)'s two triangles are turned over in plan: their corners moved sideways so far that the triangle faces the
        /// other way, or has no area (in plan every triangle of the grid winds the same way, x then z). A fold: none should be.
        /// </summary>
        public int Folded(int i, int j)
        {
            int n = Quads + 1;
            Vector3 a = V[j * n + i], b = V[j * n + i + 1], c = V[(j + 1) * n + i], d = V[(j + 1) * n + i + 1];
            static int Over(Vector3 p, Vector3 q, Vector3 r) => (q.X - p.X) * (r.Z - p.Z) - (q.Z - p.Z) * (r.X - p.X) <= 0 ? 1 : 0;
            return Main[j * Quads + i] ? Over(a, b, d) + Over(a, d, c) : Over(a, b, c) + Over(b, d, c);
        }

        /// <summary>The turned-over triangles of the whole page (<see cref="Folded(int, int)"/>).</summary>
        public int Folded()
        {
            int f = 0;
            for (int j = 0; j < Quads; j++)
                for (int i = 0; i < Quads; i++) f += Folded(i, j);
            return f;
        }
    }

    /// <summary>Quads along a block's side (<see cref="Page.BlockMoved"/>), the whole page where it has fewer.</summary>
    public const int BlockQuads = 16;
    private static int BlockQuadsAt(int level) => Math.Min(BlockQuads, QuadsAt(level));
    private static int BlocksAt(int level) => QuadsAt(level) / BlockQuadsAt(level);

    // a slot for every chunk of the 80×80 grid, made on first use, per level
    private const int Grid = MissionFile.ZmapGrid * TerrainTiles.Tile / Chunk;
    private readonly ITerrainSurface _surf;
    private readonly TerrainTiles _tiles;
    private readonly Lazy<Page>?[][] _pages = new Lazy<Page>?[Levels][];
    private readonly long[][] _used = new long[Levels][];
    private readonly object _trim = new();
    private long _tick;
    private readonly int[] _count = new int[Levels];
    private int _requests;

    /// <summary>The most pages of the finest level kept (~280 KB each); past it the least recently used are let go and made again if asked for.</summary>
    public int MaxPages { get; init; } = 384;
    // a coarser level's pages are a quarter the size of the next finer one's: four times as many in the same room
    private int MaxPagesAt(int level) => MaxPages << (2 * level);

    public ITerrainSurface Surface => _surf;

    /// <summary>Where the finest pages are kept between visits (null: nowhere); set before the first page is asked for.</summary>
    public DrawnPageStore? Store { get; set; }
    /// <summary>The finest level's pages made.</summary>
    public int PageCount => Volatile.Read(ref _count[0]);
    public int PageCountAt(int level) => Volatile.Read(ref _count[level]);

    public DrawnGround(ITerrainSurface surface, TerrainTiles tiles)
    {
        _surf = surface;
        _tiles = tiles;
        for (int l = 0; l < Levels; l++) { _pages[l] = new Lazy<Page>?[Grid * Grid]; _used[l] = new long[Grid * Grid]; }
    }

    private static readonly ConditionalWeakTable<ITerrainSurface, DrawnGround> Shared = new();

    /// <summary>
    /// The one drawn ground of a surface: what the drawing (its meshes' points), the plants, what is laid on the ground and the simulation
    /// (Smooth Terrain) share, so a chunk's points are worked out once. A surface edited in place (the map editor's) must not
    /// share it: its pages would keep the old ground.
    /// </summary>
    public static DrawnGround For(ITerrainSurface surface, TerrainTiles tiles) => Shared.GetValue(surface, s => new DrawnGround(s, tiles));

    /// <summary>The surface's shared drawn ground if one was made (<see cref="For"/>), else null.</summary>
    public static DrawnGround? Of(ITerrainSurface surface) => Shared.TryGetValue(surface, out var g) ? g : null;

    /// <summary>Whether the drawing has a chunk at chunk coordinates (cx, cz): its sample corner (32·cx, 32·cz) lies in a tile of the map.</summary>
    public bool Covers(int cx, int cz)
    {
        if (cx < 0 || cz < 0 || cx >= Grid || cz >= Grid) return false;
        return _tiles.TileAt(cz * Chunk / TerrainTiles.Tile, cx * Chunk / TerrainTiles.Tile) != MissionFile.ZmapEmpty;
    }

    /// <summary>The drawn point (i, j) of the chunk at sample corner (x0, z0): what TerrainLodMesh level 0 puts there.</summary>
    public static Vector3 Vertex(ITerrainSurface s, int x0, int z0, int i, int j) => s.Point(x0 + i * Step, z0 + j * Step, out _);

    private Lazy<Page> Slot(int cx, int cz, int level, out bool made)
    {
        int k = cz * Grid + cx;
        made = false;
        var lz = Volatile.Read(ref _pages[level][k]);
        if (lz is not null) return lz;
        var mine = new Lazy<Page>(() => Build(cx, cz, level));
        lz = Interlocked.CompareExchange(ref _pages[level][k], mine, null) ?? mine;
        if (ReferenceEquals(lz, mine)) { made = true; Interlocked.Increment(ref _count[level]); }
        return lz;
    }

    /// <summary>The page of chunk (cx, cz), made now if it is not there (<see cref="Covers"/> it first).</summary>
    public Page Get(int cx, int cz) => Get(cx, cz, 0);

    /// <summary>A level's page of chunk (cx, cz), made now if it is not there (<see cref="Covers"/> it first).</summary>
    public Page Get(int cx, int cz, int level)
    {
        int k = cz * Grid + cx;
        var p = Slot(cx, cz, level, out bool made).Value;
        _used[level][k] = Interlocked.Increment(ref _tick);
        if (made && Volatile.Read(ref _count[level]) > MaxPagesAt(level)) Trim(level, k);
        return p;
    }

    /// <summary>
    /// Chunk (cx, cz)'s finest page if it is made or kept (<see cref="Store"/>: then read back now, on the caller's thread), else null
    /// (nothing is worked out).
    /// </summary>
    public Page? PeekOrKept(int cx, int cz)
    {
        if (Peek(cx, cz, 0) is { } p) return p;
        if (Store is null || !Covers(cx, cz) || Store.Load(cx, cz) is not { } kept) return null;
        Offer(kept);
        return Peek(cx, cz, 0) ?? kept;
    }

    /// <summary>A level's page of chunk (cx, cz) if it is made, else null (nothing is made).</summary>
    public Page? Peek(int cx, int cz, int level)
    {
        if (cx < 0 || cz < 0 || cx >= Grid || cz >= Grid) return null;
        int k = cz * Grid + cx;
        if (Volatile.Read(ref _pages[level][k]) is not { IsValueCreated: true } lz) return null;
        _used[level][k] = Volatile.Read(ref _tick);   // (no tick of its own: a query is many peeks, and the order of use is near enough)
        return lz.Value;
    }

    /// <summary>The most pages <see cref="Request"/> has making at once.</summary>
    public static int MaxRequests { get; } = Math.Max(2, Environment.ProcessorCount / 4);

    /// <summary>
    /// Starts a level's page of chunk (cx, cz) on the pool if it is not made or being made (and the map has the chunk); false when
    /// <see cref="MaxRequests"/> are already being made (ask again later).
    /// </summary>
    public bool Request(int cx, int cz, int level)
    {
        if (!Covers(cx, cz)) return true;
        int k = cz * Grid + cx;
        if (Volatile.Read(ref _pages[level][k]) is not null) return true;
        if (Interlocked.Increment(ref _requests) > MaxRequests) { Interlocked.Decrement(ref _requests); return false; }
        var lazy = Slot(cx, cz, level, out bool made);
        if (!made) { Interlocked.Decrement(ref _requests); return true; }
        Task.Run(() =>
        {
            try { _ = lazy.Value; _used[level][k] = Interlocked.Increment(ref _tick); }
            finally { Interlocked.Decrement(ref _requests); }
            if (Volatile.Read(ref _count[level]) > MaxPagesAt(level)) Trim(level, k);
        });
        return true;
    }

    /// <summary>
    /// A page made elsewhere from the same surface (the terrain's mesh of that chunk and level: the same points and folds to the bit), kept
    /// unless the chunk's page is already there or being made.
    /// </summary>
    public void Offer(Page p)
    {
        if (p.Level < 0 || p.Level >= Levels || p.X0 % Chunk != 0 || p.Z0 % Chunk != 0) return;
        int q = QuadsAt(p.Level);
        if (p.V.Length != (q + 1) * (q + 1) || p.Main.Length != q * q || p.BlockMoved.Length != BlocksAt(p.Level) * BlocksAt(p.Level)) return;
        int cx = p.X0 / Chunk, cz = p.Z0 / Chunk;
        if (!Covers(cx, cz)) return;
        int k = cz * Grid + cx;
        if (Volatile.Read(ref _pages[p.Level][k]) is not null) return;
        var lz = new Lazy<Page>(() => p);
        _ = lz.Value;
        if (Interlocked.CompareExchange(ref _pages[p.Level][k], lz, null) is not null) return;
        if (p.Level == 0) Store?.Save(p);
        Interlocked.Increment(ref _count[p.Level]);
        _used[p.Level][k] = Interlocked.Increment(ref _tick);
        if (Volatile.Read(ref _count[p.Level]) > MaxPagesAt(p.Level)) Trim(p.Level, k);
    }

    /// <summary>Makes the pages about chunk (cx, cz) in the background (the ones not made yet), one at a time (<see cref="Ahead"/>).</summary>
    public void Prefetch(int cx, int cz, int radius = 1)
    {
        for (int dz = -radius; dz <= radius; dz++)
            for (int dx = -radius; dx <= radius; dx++) Ahead(cx + dx, cz + dz);
    }

    /// <summary>
    /// A car at world (x, z) going (vx, vz) metres a second: the pages of the chunks it will be on over the next <see cref="AheadSeconds"/>
    /// made in the background before it is there (<see cref="Ahead"/>). The simulation calls it for each car every tick; it changes nothing
    /// a query returns (a page is the same whenever it is made), only when the work is done.
    /// </summary>
    public void AheadOf(double x, double z, double vx, double vz)
    {
        for (int k = 0; k <= AheadSteps; k++)
        {
            double t = AheadSeconds * k / AheadSteps;
            Ahead(ChunkOf(x + vx * t), ChunkOf(z + vz * t));
        }
    }

    /// <summary>How far ahead in time a car's pages are made (<see cref="AheadOf"/>), and in how many steps along its way.</summary>
    public const double AheadSeconds = 2;
    private const int AheadSteps = 4;

    /// <summary>Starts chunk (cx, cz)'s finest page on the background builder if the map has it and it is not made or being made.</summary>
    public void Ahead(int cx, int cz)
    {
        if (!Covers(cx, cz) || Volatile.Read(ref _pages[0][cz * Grid + cx]) is not null) return;
        var lazy = Slot(cx, cz, 0, out bool made);
        if (!made) return;
        int k = cz * Grid + cx;
        Background.Enqueue(() => { _ = lazy.Value; _used[0][k] = Interlocked.Increment(ref _tick); });
    }

    /// <summary>
    /// The pages made ahead of need (<see cref="Ahead"/>): one thread for every drawn ground, below normal priority, the newest asked first
    /// (the way the cars go now), each page on that thread alone (no fan-out over the cores, which the frame needs). A query that needs a
    /// page meanwhile makes it at once (or waits for the one being made).
    /// </summary>
    private static class Background
    {
        private static readonly System.Collections.Concurrent.ConcurrentStack<Action> Work = new();
        private static readonly SemaphoreSlim Signal = new(0);
        private static Thread? _thread;
        private static readonly object Gate = new();
        [ThreadStatic] public static bool OnIt;

        public static void Enqueue(Action a)
        {
            Work.Push(a);
            if (_thread is null)
                lock (Gate)
                    if (_thread is null)
                    {
                        _thread = new Thread(Run) { IsBackground = true, Name = "DrawnGround pages", Priority = ThreadPriority.BelowNormal };
                        _thread.Start();
                    }
            Signal.Release();
        }

        private static void Run()
        {
            OnIt = true;
            while (true)
            {
                Signal.Wait();
                if (!Work.TryPop(out var a)) continue;
                try { a(); } catch (Exception) { }   // a page that cannot be made is made again (and fails) where it is needed
            }
        }
    }

    /// <summary>
    /// Whether a page made on this thread fans its rows out over the cores: on the thread that needs it now (the simulation's), not on the
    /// background builder's or the pool's (the plants', what is laid on the ground: they make theirs while the frame goes on).
    /// </summary>
    private static bool FanOut => !Background.OnIt && !Thread.CurrentThread.IsThreadPoolThread;

    /// <summary>Makes every page within <paramref name="radius"/> metres of (x, z) now, over the cores (a mission's start about its cars).</summary>
    public void Warm(double x, double z, double radius)
    {
        int cx0 = ChunkOf(x - radius), cx1 = ChunkOf(x + radius), cz0 = ChunkOf(z - radius), cz1 = ChunkOf(z + radius);
        var keys = new List<(int, int)>();
        for (int cz = cz0; cz <= cz1; cz++)
            for (int cx = cx0; cx <= cx1; cx++)
                if (Covers(cx, cz)) keys.Add((cx, cz));
        Parallel.ForEach(keys, k => _ = Slot(k.Item1, k.Item2, 0, out _).Value);
    }

    private static int ChunkOf(double world) => (int)Math.Floor(world / Spacing / Chunk);

    private void Trim(int level, int keep)
    {
        lock (_trim)
        {
            int max = MaxPagesAt(level);
            if (Volatile.Read(ref _count[level]) <= max) return;
            var pages = _pages[level];
            var used = _used[level];
            var made = new List<int>();
            for (int k = 0; k < pages.Length; k++)
                if (k != keep && Volatile.Read(ref pages[k]) is { IsValueCreated: true }) made.Add(k);
            // the least recently used go; what a thread already holds stays valid in its hands
            foreach (int k in made.OrderBy(k => used[k]).Take(Volatile.Read(ref _count[level]) - max * 3 / 4))
            {
                Volatile.Write(ref pages[k], null);
                Interlocked.Decrement(ref _count[level]);
            }
        }
    }

    /// <summary>Chunk (cx, cz)'s finest level, as TerrainLodMesh.Build makes it.</summary>
    public Page Build(int cx, int cz) => Build(cx, cz, 0);

    /// <summary>
    /// Chunk (cx, cz)'s level, as TerrainLodMesh.Build makes it: a coarser level's points are every second (fourth, ...) of a finer
    /// level's, so they are taken from a finer page of the chunk that is already made.
    /// </summary>
    public Page Build(int cx, int cz, int level)
    {
        if (level == 0 && Store?.Load(cx, cz) is { } kept) return kept;
        var p = Compute(cx, cz, level);
        if (level == 0) Store?.Save(p);
        return p;
    }

    /// <summary>
    /// Chunk (cx, cz)'s finest page for a whole-map pass (the ground grid's build, <see cref="GroundGrid.Build"/>): the one made, else the
    /// one kept on disk, else worked out now on this thread; neither kept among the pages nor written to the store, so a pass over every
    /// chunk does not push out the pages the drawing holds or fill the disk.
    /// </summary>
    public Page Finest(int cx, int cz) => Peek(cx, cz, 0) ?? Store?.Load(cx, cz) ?? Compute(cx, cz, 0);

    private Page Compute(int cx, int cz, int level)
    {
        int x0 = cx * Chunk, z0 = cz * Chunk;
        int q = QuadsAt(level), n = q + 1;
        double step = StepAt(level);
        var v = new Vector3[n * n];
        var shade = new float[n * n];
        var moved = new double[n * n];
        Page? finer = null;
        for (int l = level - 1; l >= 0 && finer is null; l--)
            if (Peek(cx, cz, l) is { Shade: not null } f) finer = f;
        var surf = _surf;
        void Row(int j)
        {
            for (int i = 0; i < n; i++)
            {
                Vector3 p;
                if (finer is not null)
                {
                    int s = 1 << (level - finer.Level), fk = j * s * (finer.Quads + 1) + i * s;
                    p = finer.V[fk];
                    shade[j * n + i] = finer.Shade![fk];
                }
                else
                {
                    p = surf.Point(x0 + i * step, z0 + j * step, out double sy);
                    shade[j * n + i] = (float)sy;
                }
                v[j * n + i] = p;
                double dx = p.X - (x0 + i * step) * Spacing, dz = p.Z - (z0 + j * step) * Spacing;
                moved[j * n + i] = Math.Sqrt(dx * dx + dz * dz);
            }
        }
        if (finer is null && level == 0 && FanOut) Parallel.For(0, n, Row);
        else for (int j = 0; j < n; j++) Row(j);
        var split = new TerrainSplit.Window(surf, x0, z0, Chunk);
        var main = new bool[q * q];
        for (int j = 0; j < q; j++)
            for (int i = 0; i < q; i++)
                main[j * q + i] = split.Main(level, i, j);
        return Make(x0, z0, level, v, shade, main, moved);
    }

    /// <summary>A page from its vertices and folds (row by row), with how far its points moved in plan: what a mesh's build hands to <see cref="Offer"/>.</summary>
    public static Page Make(int x0, int z0, int level, Vector3[] v, float[]? shade, bool[] main)
    {
        int n = QuadsAt(level) + 1;
        double step = StepAt(level);
        var moved = new double[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                double dx = v[j * n + i].X - (x0 + i * step) * Spacing, dz = v[j * n + i].Z - (z0 + j * step) * Spacing;
                moved[j * n + i] = Math.Sqrt(dx * dx + dz * dz);
            }
        return Make(x0, z0, level, v, shade, main, moved);
    }

    private static Page Make(int x0, int z0, int level, Vector3[] v, float[]? shade, bool[] main, double[] moved)
    {
        int n = QuadsAt(level) + 1, bq = BlockQuadsAt(level), blocks = BlocksAt(level);
        var bm = new double[blocks * blocks];
        for (int b = 0; b < bm.Length; b++)
        {
            int bi = b % blocks, bj = b / blocks;
            double m = 0;
            for (int j = bj * bq; j <= (bj + 1) * bq; j++)
                for (int i = bi * bq; i <= (bi + 1) * bq; i++)
                    m = Math.Max(m, moved[j * n + i]);
            bm[b] = m;
        }
        return new Page { X0 = x0, Z0 = z0, Level = level, V = v, Shade = shade, Main = main, Moved = bm.Max(), BlockMoved = bm };
    }

    /// <summary>
    /// The drawn ground's height (metres) and face normal (game frame, up) at world (x, z): the highest drawn triangle over the point
    /// in plan. False where the drawing has no chunk there (past the map's tiles: the outside ground, which the caller has as it was).
    /// </summary>
    public bool TryQuery(double x, double z, out float height, out Vector3 normal) => Query(x, z, 0, build: true, out height, out normal) == Found.Yes;

    /// <summary>
    /// A level's drawn height at world (x, z) (as <see cref="TryQuery"/> has the finest's), from the pages already made: false where
    /// the drawing has no chunk there, or where a page it needs is not made yet (which is then asked for on the pool, <see cref="Request"/>).
    /// Makes nothing on the caller's thread.
    /// </summary>
    public bool TryHeight(double x, double z, int level, out float height) => Query(x, z, level, build: false, out height, out _) == Found.Yes;

    private enum Found { Yes, None, NotMade }

    private Found Query(double x, double z, int level, bool build, out float height, out Vector3 normal)
    {
        double fx = x / Spacing, fz = z / Spacing, rs = Reach / Spacing;
        double best = double.NegativeInfinity;
        Vector3 bn = Vector3.UnitY;
        bool found = false, missing = false;
        int hx = (int)Math.Floor(fx / Chunk), hz = (int)Math.Floor(fz / Chunk);
        Page? Take(int cx, int cz)
        {
            if (build) return Get(cx, cz, level);
            if (Peek(cx, cz, level) is { } p) return p;
            missing = true;
            Request(cx, cz, level);
            return null;
        }
        if (Covers(hx, hz) && Take(hx, hz) is { } home) Scan(home, fx, fz, ref best, ref bn, ref found);
        // the chunks about it whose moved points might reach it (none moves further than Reach): only near a chunk's edge
        double ux = fx - hx * Chunk, uz = fz - hz * Chunk;
        int cx0 = ux < rs ? hx - 1 : hx, cx1 = ux > Chunk - rs ? hx + 1 : hx, cz0 = uz < rs ? hz - 1 : hz, cz1 = uz > Chunk - rs ? hz + 1 : hz;
        for (int cz = cz0; cz <= cz1; cz++)
            for (int cx = cx0; cx <= cx1; cx++)
            {
                if (cx == hx && cz == hz || !Covers(cx, cz)) continue;
                double ox = Math.Max(0, Math.Max(cx * Chunk - fx, fx - (cx + 1) * Chunk)), oz = Math.Max(0, Math.Max(cz * Chunk - fz, fz - (cz + 1) * Chunk));
                if (ox * ox + oz * oz > rs * rs) continue;
                if (Take(cx, cz) is { } pg) Scan(pg, fx, fz, ref best, ref bn, ref found);
            }
        height = (float)best;
        normal = bn;
        return missing ? Found.NotMade : found ? Found.Yes : Found.None;
    }

    private static void Scan(Page pg, double fx, double fz, ref double best, ref Vector3 bn, ref bool found)
    {
        int q = pg.Quads, n = q + 1, blocks = BlocksAt(pg.Level);
        double step = StepAt(pg.Level), bs = BlockQuadsAt(pg.Level) * step;
        // a triangle covers the point only if one of its corners moved at least the point's distance from its quad's square: the
        // page's furthest move, then the furthest of the blocks within that of the point
        double r0 = pg.Moved / Spacing + 1e-9;
        double lx = fx - pg.X0, lz = fz - pg.Z0;
        if (lx < -r0 || lz < -r0 || lx > Chunk + r0 || lz > Chunk + r0) return;
        int bi0 = Math.Max(0, (int)Math.Floor((lx - r0) / bs)), bi1 = Math.Min(blocks - 1, (int)Math.Floor((lx + r0) / bs));
        int bj0 = Math.Max(0, (int)Math.Floor((lz - r0) / bs)), bj1 = Math.Min(blocks - 1, (int)Math.Floor((lz + r0) / bs));
        double r = 0;
        for (int bj = bj0; bj <= bj1; bj++)
            for (int bi = bi0; bi <= bi1; bi++)
                r = Math.Max(r, pg.BlockMoved[bj * blocks + bi]);
        r = r / Spacing + 1e-9;
        if (lx < -r || lz < -r || lx > Chunk + r || lz > Chunk + r) return;
        int i0 = Math.Max(0, (int)Math.Floor((lx - r) / step)), i1 = Math.Min(q - 1, (int)Math.Floor((lx + r) / step));
        int j0 = Math.Max(0, (int)Math.Floor((lz - r) / step)), j1 = Math.Min(q - 1, (int)Math.Floor((lz + r) / step));
        double px = fx * Spacing, pz = fz * Spacing;
        var v = pg.V;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int a = j * n + i, b = a + 1, c = a + n, d = c + 1;
                // the drawing's two triangles of the quad (TerrainLodMesh: a-c-d and a-d-b, or a-c-b and b-c-d)
                if (pg.Main[j * q + i])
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

    /// <summary>
    /// The finest level's drawn point at sample coordinates (a, b) on its grid (multiples of <see cref="Step"/>) and the height its shading
    /// normal is taken from, from the chunk's page (made now if it is not there, unless not <paramref name="build"/>); false where the map
    /// has no chunk there or the page is not made.
    /// </summary>
    public bool TryVertex(double a, double b, out Vector3 point, out float shade, bool build = true)
    {
        int cx = (int)Math.Floor(a / Chunk), cz = (int)Math.Floor(b / Chunk);
        if (!Covers(cx, cz) || (build ? Get(cx, cz, 0) : Peek(cx, cz, 0)) is not { } p) { point = default; shade = 0; return false; }
        int i = (int)Math.Round((a - p.X0) / Step), j = (int)Math.Round((b - p.Z0) / Step), k = j * (Quads + 1) + i;
        point = p.V[k];
        shade = p.Shade?[k] ?? 0;
        return true;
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
