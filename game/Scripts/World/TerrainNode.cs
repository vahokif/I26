using Godot;
using I76.Formats.Assembly;
using I76.Formats.Mission;

namespace I76.Game.World;

/// <summary>
/// The mission heightfield as chunked meshes: each 128×128-sample tile is
/// cut into 4×4 chunks of 32×32 quads, one vertex per sample, 5 world units
/// apart, height raw*0.1. This is not the engine's quadtree (a recorded
/// deviation): the depth buffer is always on and there is no popping.
///
/// Samples outside any tile repeat the nearest sample inside the chunk's own
/// tile, so mesh edges stay closed and gradients stay finite.
///
/// That mesh is the 1997 look's while Smooth Terrain is off. The modern look draws each chunk from its
/// surface instead (<see cref="ModernTerrain"/>: Smooth Terrain's, or the classic one), at levels of detail
/// (<see cref="TerrainLodMesh"/>: 1.25, 2.5 and 5 m between vertices) chosen by
/// distance, the finer levels built as the camera nears and morphed in the vertex
/// shader into the coarser one's shape before a chunk changes level. With Smooth Terrain on
/// (<see cref="MissionWorld.SmoothTerrain"/>) the 1997 look draws those same levels, the ground the cars drive on, with its own
/// material (terrain_faithful_lod.gdshader: the engine's light, texture and road layer as on the grid).
/// </summary>
public partial class TerrainNode : Node3D
{
    /// <summary>The render layer terrain chunks draw on (the rear-view mirror's objects-only mode leaves it out).</summary>
    public const uint TerrainLayer = 2;
    /// <summary>The sky-fog quad also sits on this layer, so the weapon camera can leave it out (it keeps layer 1, so every other camera draws it as before).</summary>
    public const uint SkyFogLayer = 1u << 6;
    public const int Chunk = 32;
    public const float SampleSize = 5f;

    public Material? FaithfulMaterial { get; set; }
    /// <summary>The modern material for the chunk at sample origin (x0, z0): shared, or its own when a road crosses it.</summary>
    public Func<int, int, Material>? ModernFor { get; set; }
    /// <summary>The 1997 material for the chunk at sample origin (x0, z0): shared, or its own when a road crosses it.</summary>
    public Func<int, int, Material>? FaithfulFor { get; set; }
    private sealed class ChunkState(MeshInstance3D mi, Material? modern, Material? faithful, ArrayMesh faithfulMesh, int x0, int z0)
    {
        public readonly MeshInstance3D Mi = mi;
        public Material? Modern = modern;
        public Material? Faithful = faithful;
        public readonly ArrayMesh FaithfulMesh = faithfulMesh;
        public readonly int X0 = x0, Z0 = z0;
        public readonly ArrayMesh?[] Lod = new ArrayMesh?[TerrainLodMesh.Levels];
        public readonly Task<TerrainLodMesh>?[] Pending = new Task<TerrainLodMesh>?[TerrainLodMesh.Levels];
        public Aabb Box;          // chunk-local, holding every level's vertices and where they morph to
        public Vector3 Origin;    // the chunk's position in this node
        public ChunkState[] Next = [];   // the chunks beside it (up to four)
        public MeshInstance3D? Caster;   // the modern look's shadow caster: the next coarser level (ShadowCasters)
        public ArrayMesh? CasterMesh;
        public bool Casting = true;
        public int Level = -1;    // the level drawn, -1 the 1997 mesh
        public int Want;
        public float Distance;
        // the map editor's edits (RefreshRegion): the chunk's version moves with each; a mesh is current when built at it
        public int Ver;
        public readonly int[] BuiltVer = new int[TerrainLodMesh.Levels];
        public bool FaithfulStale;
        public bool Attached;          // the levels' geometry (the coarsest level, the box) is there
        public Material? FaithfulLod;  // the 1997 material for the levels (Smooth Terrain on), made from Faithful when first shown
        public Task<TerrainLodMesh>? Rebuild;
        public int RebuildVer, RebuildLevel;
    }
    private readonly List<ChunkState> _chunks = [];
    private readonly Dictionary<(int, int), ChunkState> _byOrigin = [];
    private readonly List<ChunkState> _now = [];
    public int ChunkCount => _chunks.Count;
    public ITerrainSurface? Surface { get; private set; }
    private bool _modern = true;

    // Level ranges, metres from the camera to a chunk's box (TerrainLodMesh.Range, with the morph's start and settle).
    public static float[] Range => TerrainLodMesh.Range;
    public const float Settle = TerrainLodMesh.Settle, Back = 5f;
    /// <summary>
    /// The modern look's chunks cast their sun shadows from the next coarser level (a separate shadows-only
    /// instance), not the level drawn: the finest level had most of the shadow pass's vertices (0.7 of its 0.8 ms
    /// in t01's chase view) for no shadow anyone can tell apart. That level is the shape the drawn one morphs
    /// toward, so the two stay within the morph's reach (but Smooth Terrain's surface, whose steep faces a coarser level stands proud of,
    /// casts from the level drawn). I76_TERRAIN_CASTERS=drawn casts from the drawn level.
    /// </summary>
    private static readonly bool ShadowCasters = System.Environment.GetEnvironmentVariable("I76_TERRAIN_CASTERS") != "drawn";
    /// <summary>I76_TERRAIN_CASTERS=coarse: Smooth Terrain's surface casts from the next coarser level too (for A/B).</summary>
    private static readonly bool CoarseCasters = System.Environment.GetEnvironmentVariable("I76_TERRAIN_CASTERS") == "coarse";
    private static readonly int EnvFinest = Math.Clamp(int.TryParse(System.Environment.GetEnvironmentVariable("I76_TERRAIN_LOD"), out int fl) ? fl : 0, 0, TerrainLodMesh.Levels - 1);
    /// <summary>The coarsest level a chunk casts its sun shadow from: the 5 m grid, as the shadows always were.</summary>
    private const int CasterCoarsest = 2;
    /// <summary>Smooth Terrain: how far (metres) the next coarser level may stand off a chunk's drawn level for it to cast the chunk's shadow.</summary>
    private const float CasterProud = 0.25f;
    private const float CasterReach = 3000f;
    private int _finest;
    /// <summary>
    /// No level finer than this: 0 all three (Graphic Detail's Terrain Detail High), 1 none finer than 2.5 m (Low).
    /// I76_TERRAIN_LOD=n raises it (2: the 5 m sample grid everywhere), for A/B costs.
    /// </summary>
    public int FinestLevel { get => Math.Max(_finest, EnvFinest); set => _finest = Math.Clamp(value, 0, TerrainLodMesh.Levels - 1); }
    // finer levels are built this far beyond their range, off the main thread, and dropped this far beyond it
    private static readonly float[] Prefetch = [150f, 250f, 300f, 500f], Evict = [300f, 600f, 600f, 800f];
    private const int MaxJobs = 6, MaxUploadsPerFrame = 3, MaxNowJobs = 24;
    private const double UploadBudgetMs = 4;
    /// <summary>Vertices drawn by the modern terrain last frame (all chunks, before culling).</summary>
    public long ModernVertices { get; private set; }

    /// <summary>Every chunk's sample origin, tile by tile, in the order <see cref="Build"/> makes them.</summary>
    public static List<(int X0, int Z0)> ChunkOrigins(TerrainTiles ter)
    {
        var o = new List<(int, int)>();
        for (int row = 0; row < MissionFile.ZmapGrid; row++)
            for (int col = 0; col < MissionFile.ZmapGrid; col++)
            {
                if (ter.TileAt(row, col) == MissionFile.ZmapEmpty) continue;
                for (int cz = 0; cz < TerrainTiles.Tile / Chunk; cz++)
                    for (int cx = 0; cx < TerrainTiles.Tile / Chunk; cx++)
                        o.Add((col * TerrainTiles.Tile + cx * Chunk, row * TerrainTiles.Tile + cz * Chunk));
            }
        return o;
    }

    /// <summary>
    /// The modern look's CPU share made ahead (<see cref="Prepare"/>, on another thread while the rest of the mission
    /// builds): <see cref="Build"/> waits for it instead of making it.
    /// </summary>
    public System.Threading.Tasks.Task<Prepared>? Early { get; set; }

    private MissionWorld? _world;

    public void Build(MissionWorld world)
    {
        _world = world;
        Nodes.AddOrUpdate(world, this);
        if (world.Terrain.Huge) { BuildStreamed(world); return; }
        // the 1997 meshes' arrays on every core, the nodes here
        var origins = ChunkOrigins(world.Terrain);
        var arrays = new (Vector3[], Vector3[], Vector2[], Vector2[], int[])[origins.Count];
        // a playtest of the map editor builds the ground it already built for its editor from the same heights: the arrays are kept for the session
        string scope = I76.Formats.Vfs.SessionStore.Active ? $"terrain97|{world.Terrain.ContentHash():x}|{world.Outside?.Key ?? "-"}|" : "";
        Parallel.For(0, origins.Count, i =>
        {
            var (x0, z0) = origins[i];
            arrays[i] = scope.Length == 0 ? FaithfulArrays(world, x0, z0)
                : I76.Formats.Vfs.SessionStore.GetOrAdd(scope + x0 + "," + z0, () => new Boxed(FaithfulArrays(world, x0, z0)),
                    b => b is null ? 0 : (b.A.V.Length * 24L + b.A.Uv.Length * 16L + b.A.I.Length * 4L))!.A;
        });
        MissionBuilder.Trace("terrain: 1997 arrays");
        for (int i = 0; i < origins.Count; i++) AddChunk(origins[i].X0, origins[i].Z0, arrays[i]);
        MissionBuilder.Trace("terrain: chunks added");
        if (Deferred)
        {
            // the modern look's share is built later (PrepareModern, AttachModern, FinishModern); with Smooth Terrain on the 1997 look
            // draws the levels' geometry, made now (the surface the cars drive on is made for them anyway)
            if (world.SmoothTerrain)
            {
                if (Early is { } e) Use(e.GetAwaiter().GetResult()); else Use(Prepare(world, _chunks.Select(c => (c.X0, c.Z0)).ToList()));
                for (int i = 0; i < _chunks.Count; i++) AttachGeometry(_chunks[i], _coarse[i], _range[i].Lo, _range[i].Hi);
                LinkChunks();
                _coarse = []; _range = [];
                MissionBuilder.Trace("terrain: levels for the 1997 look");
            }
            UseModern(false);
            return;
        }
        if (Early is { } early) Use(early.GetAwaiter().GetResult()); else PrepareModern(world);
        MissionBuilder.Trace("terrain: modern prepared");
        for (int i = 0; i < _chunks.Count; i++) AttachModern(i);
        FinishModern();
    }

    /// <summary>
    /// Leave the modern look's share out of <see cref="Build"/> (a mission that starts in the 1997 look): only the
    /// 1997 meshes and materials are made. The rest comes later, <see cref="PrepareModern"/> on any thread, then
    /// <see cref="AttachModern"/> for each chunk and <see cref="FinishModern"/> on the main thread.
    /// </summary>
    public bool Deferred { get => _deferred; set { _deferred = value; if (value) _modern = false; } }
    private bool _deferred;
    public bool ModernAttached { get; private set; }
    private TerrainLodMesh[] _coarse = [];
    private (float Lo, float Hi)[] _range = [];

    /// <summary>The modern look's pure CPU share for chunks at <paramref name="origins"/>.</summary>
    public sealed record Prepared(ITerrainSurface Surface, TerrainLodMesh[] Coarse, (float Lo, float Hi)[] Range);

    /// <summary>The modern look's pure CPU share, safe off the main thread: the reachable ground seeded from every placement, and every chunk's coarsest level.</summary>
    public static Prepared Prepare(MissionWorld world, IReadOnlyList<(int X0, int Z0)> origins)
    {
        var surf = SurfaceFor(world);
        var coarse = new TerrainLodMesh[origins.Count];
        var range = new (float, float)[origins.Count];
        Parallel.For(0, origins.Count, i =>
        {
            coarse[i] = TerrainLodMesh.BuildCached(surf, origins[i].X0, origins[i].Z0, TerrainLodMesh.Levels - 1);
            range[i] = surf.HeightRange(origins[i].X0, origins[i].Z0, Chunk);
        });
        return new Prepared(surf, coarse, range);
    }

    /// <summary>
    /// The modern look's surface for the mission, by its Smooth Terrain rule (<see cref="MissionWorld.SmoothTerrain"/>, <see cref="ModernTerrain"/>:
    /// the smoothed surface, or the classic one): from the bake cache, else made (its reachability fill and lean-back
    /// cone are serial, ~0.3 s on t01, more in a debug build) and kept there, keyed by the tiles, the seeds, the placed
    /// objects' outlines, whose cells it draws on the simulation's ground, and the drive-on structures' ends.
    /// </summary>
    internal static ITerrainSurface SurfaceFor(MissionWorld world)
    {
        // made once a mission (the drawing, the horizon's floor and Smooth Terrain share it); in the map editor each time, as
        // its edits change the surface in place
        bool editor = I76.Game.Editor.EditorSession.Active;
        var surf = editor ? MakeSurface(world) : Made.GetValue(world, w => new Lazy<ITerrainSurface>(() => MakeSurface(w))).Value;
        // its drawn points, shared by the meshes, the plants, what is laid on the ground and Smooth Terrain (not the editor's: it
        // changes the surface in place, and the pages would keep the old ground)
        if (!editor)
        {
            var pages = DrawnGround.For(surf, world.Terrain);
            // the finest pages kept between visits, beside the surface's own bake (the smoothed surface's: the classic one's points are cheap)
            if (pages.Store is null && surf is TerrainSurface { Key: { } key } && MissionBuilder.HeightCache is { } cache && PageStoreOn)
                lock (pages) pages.Store ??= new DrawnPageStore(cache, key, TerrainSurface.ShapeKey);
        }
        if (TerrainSurface.FreeAll && world.SmoothTerrain) ReportFreeGap(world, surf);   // (the smoothed surface's switch)
        return surf;
    }

    /// <summary>The level of detail the chunk at chunk coordinates (cx, cz) draws now: -1 for none, or the 1997 look's grid.</summary>
    public int DrawnLevel(int cx, int cz) => Levelled && _byOrigin.TryGetValue((cx * Chunk, cz * Chunk), out var c) ? c.Level : -1;

    /// <summary>The main camera in the game frame (metres), as of this node's last frame: the terrain's morph is by the distance from it.</summary>
    public System.Numerics.Vector3 Eye { get; private set; }
    /// <summary>Counts this node's frames (what <see cref="DrawnLevel"/> says holds for one).</summary>
    public int Frame { get; private set; }

    /// <summary>The modern look's drawn heights (null before the modern look is prepared, and in the map editor).</summary>
    public DrawnHeights? Drawn => _drawn ??= Surface is { } s && DrawnGround.Of(s) is { } g ? new DrawnHeights(this, g) : null;
    private DrawnHeights? _drawn;

    /// <summary>
    /// I76_TERRAIN_FREE=1 (TerrainSurface.FreeAll): says so, and how far the drawn ground stands off the simulation's on the drivable cells
    /// (each one's corner and middle, a cell in four on a big map), worked out off the main thread.
    /// </summary>
    private static MissionWorld? _freeReported;

    private static void ReportFreeGap(MissionWorld world, ITerrainSurface surf)
    {
        if (ReferenceEquals(Interlocked.Exchange(ref _freeReported, world), world)) return;   // once a mission (the surface is asked for again)
        GD.Print("terrain: I76_TERRAIN_FREE=1: the modern look's ground is shaped as free ground everywhere (drivable cells not held on the simulation's)");
        if (world.Terrain.Huge) return;
        Task.Run(() =>
        {
            var (r0, r1, c0, c1) = world.Terrain.Bounds();
            var gaps = new List<double>();
            int stride = (r1 - r0 + 1) * (c1 - c0 + 1) > 4 ? 2 : 1;
            for (int sz = r0 * TerrainTiles.Tile; sz < (r1 + 1) * TerrainTiles.Tile - 1; sz += stride)
                for (int sx = c0 * TerrainTiles.Tile; sx < (c1 + 1) * TerrainTiles.Tile - 1; sx += stride)
                {
                    if (!surf.Open(sx, sz)) continue;
                    // a cell in an empty tile is no ground of the simulation's (it reads 0 there)
                    var t = world.Terrain;
                    if (t.Sample(sx, sz) is null || t.Sample(sx + 1, sz) is null || t.Sample(sx, sz + 1) is null || t.Sample(sx + 1, sz + 1) is null) continue;
                    foreach (var (u, v) in new[] { (0.0, 0.0), (0.5, 0.5) })
                        gaps.Add(Math.Abs(surf.Point(sx + u, sz + v, out _).Y - world.BilinearHeight((sx + u) * SampleSize, (sz + v) * SampleSize)));
                }
            if (gaps.Count == 0) return;
            gaps.Sort();
            GD.Print($"terrain: I76_TERRAIN_FREE=1: drawn ground off the simulation's on drivable cells ({gaps.Count} points): median {gaps[gaps.Count / 2]:0.00} m, 99% {gaps[(int)(gaps.Count * 0.99)]:0.00} m, worst {gaps[^1]:0.00} m");
        });
    }

    /// <summary>I76_PAGE_STORE=0: no drawn pages kept on disk (DrawnPageStore).</summary>
    private static readonly bool PageStoreOn = System.Environment.GetEnvironmentVariable("I76_PAGE_STORE") != "0";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MissionWorld, Lazy<ITerrainSurface>> Made = new();

    private static ITerrainSurface MakeSurface(MissionWorld world)
    {
        var made = ModernTerrain.Of(world);
        GD.Print($"terrain: the modern look draws the {(made.Smooth ? "smoothed surface (Smooth Terrain on)" : "classic surface (Smooth Terrain off)")}");
        if (world.Terrain.Huge) return made.Surface();
        var cache = MissionBuilder.HeightCache;
        bool session = I76.Formats.Vfs.SessionStore.Active;
        string? key = cache is null && !session ? null : made.CacheKey();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (cache is not null && key is not null && cache.Read("surface", key) is { } blobs && made.FromBlobs(blobs) is { } hit)
        {
            hit.Key = key;
            if (MissionBuilder.TraceOn) GD.Print($"terrain: surface read back from the bake cache in {clock.ElapsedMilliseconds} ms");
            return hit;
        }
        var surf = made.Make();
        if (MissionBuilder.TraceOn) GD.Print($"terrain: surface made in {clock.ElapsedMilliseconds} ms{(surf is TerrainSurface { BuildReport: { } r } ? ": " + r : "")}");
        surf.Key = key;
        if (cache is not null && key is not null) MissionBuilder.Background(() => cache.Write("surface", key, surf.ToBlobs()));
        return surf;
    }

    /// <summary><see cref="Prepare"/> for this node's chunks, kept for <see cref="AttachModern"/> (any thread).</summary>
    public void PrepareModern(MissionWorld world)
    {
        if (_chunks.Count > 0 && _chunks.TrueForAll(c => c.Attached)) return;   // the 1997 look's levels (Smooth Terrain) were made with the chunks
        Use(Prepare(world, _chunks.Select(c => (c.X0, c.Z0)).ToList()));
    }

    private void Use(Prepared p)
    {
        if (p.Coarse.Length != _chunks.Count) throw new InvalidOperationException("prepared for other chunks");
        Surface = p.Surface; _coarse = p.Coarse; _range = p.Range;
    }

    /// <summary>One chunk's modern material, coarsest mesh and shadow caster (main thread).</summary>
    public void AttachModern(int i)
    {
        if (_chunks[i].Attached) { AttachModern(_chunks[i], null, 0, 0); return; }
        var (lo, hi) = _range.Length > i ? _range[i] : Surface!.HeightRange(_chunks[i].X0, _chunks[i].Z0, Chunk);
        AttachModern(_chunks[i], _coarse[i], lo, hi);
    }

    /// <summary>A chunk's levels: the coarsest level's mesh, and the box that holds every level's vertices (main thread).</summary>
    private void AttachGeometry(ChunkState c, TerrainLodMesh coarse, float lo, float hi)
    {
        // every level's points, wherever they morph: the samples' heights widened by the surface's freedom
        float f = (float)ClassicTerrainSurface.MaxFree, size = Chunk * SampleSize;
        c.Box = new Aabb(new Vector3(-f, lo, -size - f), new Vector3(size + 2 * f, hi - lo, size + 2 * f)).Merge(coarse.Bounds);
        c.Lod[TerrainLodMesh.Levels - 1] = coarse.ToMesh();
        c.Mi.CustomAabb = c.Box;
        _byOrigin[(c.X0, c.Z0)] = c;
        c.Origin = c.Mi.Position;
        c.Attached = true;
    }

    private void AttachModern(ChunkState c, TerrainLodMesh? coarse, float lo, float hi)
    {
        c.Modern ??= ModernFor!(c.X0, c.Z0);
        if (_pendingRoad.Remove((c.X0, c.Z0), out var pend))
        {
            if (_ownRoad.Add(c) && c.Modern is ShaderMaterial pm) c.Modern = (ShaderMaterial)pm.Duplicate();
            ApplyRoadLayer(c.Modern as ShaderMaterial, pend.Modern, null);
        }
        if (!c.Attached) AttachGeometry(c, coarse!, lo, hi);
        if (ShadowCasters && c.Caster is null)
        {
            c.Caster = new MeshInstance3D
            {
                Position = c.Mi.Position, MaterialOverride = c.Modern, Name = c.Mi.Name + "_caster", Layers = TerrainLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly, CustomAabb = c.Box, Visible = false,
            };
            AddChild(c.Caster);
        }
    }

    // ---- the map editor: a chunk's road layer painted anew ------------------------------------------------------------------

    private readonly HashSet<ChunkState> _ownRoad = [];
    private readonly Dictionary<(int, int), (Texture2D? Modern, Texture2D? Faithful, float LightY)> _pendingRoad = [];

    /// <summary>
    /// The map editor changed the roads under a chunk: its road layer (<see cref="RoadRaster"/>) painted anew, for the modern
    /// look and the 1997 look. A chunk shared its materials with the others until a road crossed it; here it gets its own.
    /// <paramref name="software"/>: the 1997 look's Software renderer's where a repaired texture reaches (TextureRepairs), else null (the 1997 look's).
    /// </summary>
    public void SetRoadLayer(int x0, int z0, Texture2D? modern, Texture2D? faithful, float roadLightY, Texture2D? software = null)
    {
        var c = _chunks.FirstOrDefault(k => k.X0 == x0 && k.Z0 == z0);
        if (c is null) return;
        if (c.Modern is null) { _pendingRoad[(x0, z0)] = (modern, faithful, roadLightY); }
        if (_ownRoad.Add(c))
        {
            if (c.Modern is ShaderMaterial m) c.Modern = (ShaderMaterial)m.Duplicate();
            if ((c.Faithful ?? FaithfulMaterial) is ShaderMaterial f) c.Faithful = (ShaderMaterial)f.Duplicate();
        }
        ApplyRoadLayer(c.Modern as ShaderMaterial, modern, null);
        ApplyRoadLayer(c.Faithful as ShaderMaterial, faithful, roadLightY);
        if (c.Faithful is ShaderMaterial fs)
        {
            fs.SetShaderParameter("has_road_software", software is not null);
            if (software is not null) fs.SetShaderParameter("road_layer_software", software);
        }
        ForgetFaithfulLod(c);
        c.Mi.MaterialOverride = LookMaterial(c, _modern);
    }

    private readonly HashSet<ChunkState> _ownFaithful = [];

    /// <summary>
    /// A chunk's 1997 road layer given after the mission was built (MissionBuilder.FaithfulRoadSteps): its own 1997 material.
    /// <paramref name="software"/>: the Software renderer's where a repaired texture reaches (TextureRepairs), else null (the 1997 look's).
    /// </summary>
    public void SetFaithfulRoadLayer(int x0, int z0, Texture2D layer, float roadLightY, Texture2D? software = null)
    {
        if (_chunks.FirstOrDefault(k => k.X0 == x0 && k.Z0 == z0) is not { } c) return;
        if (_ownFaithful.Add(c) && (c.Faithful ?? FaithfulMaterial) is ShaderMaterial f) c.Faithful = (ShaderMaterial)f.Duplicate();
        ApplyRoadLayer(c.Faithful as ShaderMaterial, layer, roadLightY);
        if (c.Faithful is ShaderMaterial fs)
        {
            fs.SetShaderParameter("has_road_software", software is not null);
            if (software is not null) fs.SetShaderParameter("road_layer_software", software);
        }
        ForgetFaithfulLod(c);
        if (!_modern) c.Mi.MaterialOverride = LookMaterial(c, false);
    }

    /// <summary>The chunk's own 1997 material changed: its copy for the levels (Smooth Terrain) is made again from it when next shown.</summary>
    private void ForgetFaithfulLod(ChunkState c)
    {
        c.FaithfulLod = null;
        if (c.Faithful is ShaderMaterial own) _lodMaterials.Remove(own);
    }

    private static void ApplyRoadLayer(ShaderMaterial? m, Texture2D? layer, float? lightY)
    {
        if (m is null) return;
        m.SetShaderParameter("has_road", layer is not null);
        if (layer is not null) m.SetShaderParameter("road_layer", layer);
        if (lightY is { } l) m.SetShaderParameter("road_light_y", l);
    }

    public int AttachCount => _chunks.Count;
    public (int X0, int Z0) ChunkOrigin(int i) => (_chunks[i].X0, _chunks[i].Z0);

    public void FinishModern()
    {
        LinkChunks();
        _coarse = []; _range = [];
        ModernAttached = true;
        if (_deferred) _deferred = false; else UseModern(_modern);
        // the coarsest levels were made without the craters (a mission started in the 1997 look and blasted before the switch): made again
        if (Craters is { Count: > 0 } craters)
            foreach (var c in craters.Stamps) RefreshCraters(c.X - c.Reach, c.Z - c.Reach, c.X + c.Reach, c.Z + c.Reach);
    }

    /// <summary>Each chunk's neighbours (up to four).</summary>
    private void LinkChunks()
    {
        foreach (var c in _chunks)
        {
            var next = new List<ChunkState>(4);
            foreach (var (dx, dz) in Neighbours)
                if (_byOrigin.TryGetValue((c.X0 + dx * Chunk, c.Z0 + dz * Chunk), out var o)) next.Add(o);
            c.Next = [.. next];
        }
    }

    /// <summary>The 1997 mesh's arrays for the chunk at (x0, z0): pure CPU, any thread.</summary>
    private sealed record Boxed((Vector3[] V, Vector3[] N, Vector2[] Uv, Vector2[] Uv2, int[] I) A);

    /// <summary>
    /// The 1997 mesh's arrays for the chunk at sample origin (x0, z0), chunk-local: one vertex per sample, as the engine's terrain is lit.
    /// Off the map's tiles the outside ground's samples (the simulation's), so a chunk at the map's edge runs into it and a chunk of the
    /// outside ground (OutsideTerrain) is drawn the same way.
    /// </summary>
    internal static (Vector3[] V, Vector3[] N, Vector2[] Uv, Vector2[] Uv2, int[] I) FaithfulArrays(MissionWorld w, int x0, int z0, I76.Sim.Terrain.Craters? craters = null)
    {
        int tileX = x0 - x0 % TerrainTiles.Tile, tileZ = z0 - z0 % TerrainTiles.Tile;
        var outside = w.Outside;
        int Sample(int sx, int sz)
        {
            if (w.Terrain.Sample(sx, sz) is { } v) return v & MissionFile.HeightMask;
            if (outside is not null) return outside.Raw(sx, sz);
            sx = Math.Clamp(sx, tileX, tileX + TerrainTiles.Tile - 1);
            sz = Math.Clamp(sz, tileZ, tileZ + TerrainTiles.Tile - 1);
            return (w.Terrain.Sample(sx, sz) ?? 0) & MissionFile.HeightMask;
        }
        // a needle drawn level with its neighbours (TerrainTriangles.Despiked); collision keeps the raw samples
        double Raw(int sx, int sz) => TerrainTriangles.Despiked(Sample, sx, sz);

        const int n = Chunk + 1;
        var v = new Vector3[n * n];
        var nrm = new Vector3[n * n];
        var uv = new Vector2[n * n];
        var uv2 = new Vector2[n * n];
        const double k = 0.1 / 5.0; // Raw -> sample units, 0.1/hdiv with hdiv = 5
        // Chunk-local positions; the node carries the chunk origin, which keeps the floats small.
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int sx = x0 + i, sz = z0 + j, idx = j * n + i;
                double h = Raw(sx, sz) * MissionWorld.HeightScale;
                v[idx] = new Vector3(i * SampleSize, (float)h, -j * SampleSize);
                double dhdx = (Raw(sx + 1, sz) - Raw(sx - 1, sz)) * k / 2;
                double dhdz = (Raw(sx, sz + 1) - Raw(sx, sz - 1)) * k / 2;
                // On a cliff (steeper than 45°) the engine's light is all or nothing by the gradient's sign, and every
                // jog in a rim flips it from one sample to the next: stripes down the face. The original's quadtree
                // seldom puts a vertex there (and lights the few over big faces); here a cliff vertex takes the
                // gradient over its 3x3 neighbourhood (Sobel) instead, so a face is lit as one. Gentler ground keeps
                // the engine's own central difference.
                if (dhdx * dhdx + dhdz * dhdz > 1)
                {
                    dhdx = (Raw(sx + 1, sz - 1) - Raw(sx - 1, sz - 1) + 2 * (Raw(sx + 1, sz) - Raw(sx - 1, sz)) + Raw(sx + 1, sz + 1) - Raw(sx - 1, sz + 1)) * k / 8;
                    dhdz = (Raw(sx - 1, sz + 1) - Raw(sx - 1, sz - 1) + 2 * (Raw(sx, sz + 1) - Raw(sx, sz - 1)) + Raw(sx + 1, sz + 1) - Raw(sx + 1, sz - 1)) * k / 8;
                }
                uv2[idx] = new Vector2((float)dhdx, (float)dhdz);
                uv[idx] = new Vector2(sx, sz);
                // Geometric normal for the modern path: sample-unit gradient is world-unit too
                // (height and spacing both scale by 5); Godot Z is mirrored.
                nrm[idx] = new Vector3((float)-dhdx, 1, (float)dhdz).Normalized();
            }
        // each cell cut along the diagonal whose ends are nearer in height, so stepped cliff rims are not combs (TerrainTriangles)
        var hs = new float[n * n];
        for (int i = 0; i < hs.Length; i++) hs[i] = v[i].Y;
        var tris = TerrainTriangles.Indices(hs, n);
        if (TerrainLodMesh.Cratered(craters, x0, z0)) return CraterCells(craters!, x0, z0, (v, nrm, uv, uv2, tris), (sx, sz) => (float)(Raw(sx, sz) * MissionWorld.HeightScale));
        return (v, nrm, uv, uv2, tris);
    }

    /// <summary>The 1997 mesh's cells a crater reaches are each drawn as a finer grid (this many quads a side).</summary>
    private const int CraterSplit = 8;

    /// <summary>
    /// The craters (the Craterizer's) on the 1997 mesh: each 5 m cell they reach is drawn as a <see cref="CraterSplit"/>² grid whose points
    /// lie on the cell's own two triangles (TerrainTriangles.DrawnHeight, so its edges meet the cells beside it) lowered by the craters,
    /// lit by the corners' gradient (UV2, bilinear) and the craters' own slope.
    /// </summary>
    private static (Vector3[] V, Vector3[] N, Vector2[] Uv, Vector2[] Uv2, int[] I) CraterCells(I76.Sim.Terrain.Craters craters, int x0, int z0,
        (Vector3[] V, Vector3[] N, Vector2[] Uv, Vector2[] Uv2, int[] I) a, Func<int, int, float> vertex)
    {
        const int n = Chunk + 1, k = CraterSplit;
        var cut = new bool[Chunk * Chunk];
        int cells = 0;
        foreach (var c in craters.Stamps)
        {
            int i0 = Math.Max(0, (int)Math.Floor((c.X - c.Reach) / SampleSize) - x0), i1 = Math.Min(Chunk - 1, (int)Math.Floor((c.X + c.Reach) / SampleSize) - x0);
            int j0 = Math.Max(0, (int)Math.Floor((c.Z - c.Reach) / SampleSize) - z0), j1 = Math.Min(Chunk - 1, (int)Math.Floor((c.Z + c.Reach) / SampleSize) - z0);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (!cut[j * Chunk + i]) { cut[j * Chunk + i] = true; cells++; }
        }
        if (cells == 0) return a;
        var v = new List<Vector3>(a.V); var nr = new List<Vector3>(a.N); var uv = new List<Vector2>(a.Uv); var uv2 = new List<Vector2>(a.Uv2);
        var idx = new List<int>(a.I.Length + cells * k * k * 6);
        for (int c = 0; c < Chunk * Chunk; c++)
            if (!cut[c]) for (int t = 0; t < 6; t++) idx.Add(a.I[c * 6 + t]);
        for (int j = 0; j < Chunk; j++)
            for (int i = 0; i < Chunk; i++)
            {
                if (!cut[j * Chunk + i]) continue;
                int b = v.Count;
                Vector2 g00 = a.Uv2[j * n + i], g10 = a.Uv2[j * n + i + 1], g01 = a.Uv2[(j + 1) * n + i], g11 = a.Uv2[(j + 1) * n + i + 1];
                for (int q = 0; q <= k; q++)
                    for (int p = 0; p <= k; p++)
                    {
                        float u = (float)p / k, w = (float)q / k;
                        double fx = x0 + i + u, fz = z0 + j + w;
                        float h = TerrainTriangles.DrawnHeight(vertex, fx, fz);
                        var grad = g00.Lerp(g10, u).Lerp(g01.Lerp(g11, u), w);
                        if (craters.Offset(fx * SampleSize, fz * SampleSize, out float dh, out float cx, out float cz)) { h += dh; grad += new Vector2(cx, cz); }
                        v.Add(new Vector3((i + u) * SampleSize, h, -(j + w) * SampleSize));
                        uv.Add(new Vector2((float)fx, (float)fz));
                        uv2.Add(grad);
                        nr.Add(new Vector3(-grad.X, 1, grad.Y).Normalized());
                    }
                for (int q = 0; q < k; q++)
                    for (int p = 0; p < k; p++)
                    {
                        int a0 = b + q * (k + 1) + p, b0 = a0 + 1, c0 = a0 + k + 1, d0 = c0 + 1;
                        idx.Add(a0); idx.Add(c0); idx.Add(d0);
                        idx.Add(a0); idx.Add(d0); idx.Add(b0);
                    }
            }
        return ([.. v], [.. nr], [.. uv], [.. uv2], [.. idx]);
    }

    private void AddChunk(int x0, int z0, (Vector3[] V, Vector3[] N, Vector2[] Uv, Vector2[] Uv2, int[] I) a)
    {
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = a.V;
        arrays[(int)Mesh.ArrayType.Normal] = a.N;
        arrays[(int)Mesh.ArrayType.TexUV] = a.Uv;
        arrays[(int)Mesh.ArrayType.TexUV2] = a.Uv2;
        arrays[(int)Mesh.ArrayType.Index] = a.I;
        var origin = new Vector3(x0 * SampleSize, 0, -z0 * SampleSize);
        var mesh = new ArrayMesh();
        mesh.AddSurfaceArrays(Mesh.PrimitiveType.Triangles, arrays);
        var modern = Deferred ? null : ModernFor!(x0, z0);
        var mi = new MeshInstance3D { Mesh = mesh, Position = origin, MaterialOverride = modern, Name = $"chunk_{x0}_{z0}", Layers = TerrainLayer };
        AddChild(mi);
        _chunks.Add(new ChunkState(mi, modern, FaithfulFor?.Invoke(x0, z0), mesh, x0, z0));
    }

    public void UseModern(bool modern)
    {
        _modern = modern;
        foreach (var c in _chunks) ApplyLook(c, modern);
        if (Levelled) UpdateLevels(force: true);
    }

    /// <summary>
    /// Whether the 1997 look draws the levels of detail, the smoothed ground the cars drive on (Smooth Terrain on, the levels made), rather
    /// than the original's grid.
    /// </summary>
    public bool Smooth1997 => _world?.SmoothTerrain == true && Surface is not null;

    /// <summary>Whether the chunks draw their levels of detail now: the modern look, or the 1997 look with Smooth Terrain on.</summary>
    private bool Levelled => _modern || Smooth1997;

    private static Shader? _faithfulLod;

    /// <summary>The material a chunk draws with in a look: the modern one, or the 1997 one for the grid or for the levels (Smooth Terrain).</summary>
    private Material? LookMaterial(ChunkState c, bool modern)
    {
        if (modern) return c.Modern;
        var faithful = c.Faithful ?? FaithfulMaterial;
        if (!Smooth1997 || faithful is not ShaderMaterial src) return faithful;
        if (c.FaithfulLod is { } made) return made;
        // the 1997 material's parameters (its light, ground texture, road layer) on the levels' shader; one copy per material
        _lodMaterials.TryGetValue(src, out var m);
        if (m is null)
        {
            _faithfulLod ??= GD.Load<Shader>("res://Shaders/terrain_faithful_lod.gdshader");
            m = new ShaderMaterial { Shader = _faithfulLod, RenderPriority = src.RenderPriority };
            foreach (var u in RenderingServer.GetShaderParameterList(src.Shader.GetRid()))
            {
                var n = (StringName)(string)u["name"];
                if (src.GetShaderParameter(n) is { VariantType: not Variant.Type.Nil } v) m.SetShaderParameter(n, v);
            }
            _lodMaterials.AddOrUpdate(src, m);
        }
        return c.FaithfulLod = m;
    }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial, ShaderMaterial> _lodMaterials = new();

    private void ApplyLook(ChunkState c, bool modern)
    {
        bool lod = c.Attached && (modern || Smooth1997);
        c.Mi.MaterialOverride = LookMaterial(c, modern);
        if (c.Caster is not null)
        {
            c.Caster.Visible = c.Casting = modern;
            c.Mi.CastShadow = modern ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On;
        }
        if (!lod) { c.Mi.Mesh = c.FaithfulMesh; c.Level = -1; }
        else if (c.Level < 0) { c.Level = TerrainLodMesh.Levels - 1; c.Mi.Mesh = c.Lod[c.Level]; }
    }

    // (the first use of a static here makes them all, and Drawn1997 uses this one without the engine in the tests: the flags read the
    // environment through .NET, since OS.GetEnvironment with no engine is a null native call)
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MissionWorld, TerrainNode> Nodes = new();

    /// <summary>The terrain node built for the world (what is laid on the 1997 look's ground reads its drawn heights: Drawn1997), or null.</summary>
    public static TerrainNode? Of(MissionWorld world) => Nodes.TryGetValue(world, out var n) ? n : null;

    // ---- the craters (the Craterizer's): chunks redrawn under a new or a lost one ---------------------------------------

    /// <summary>The simulation's craters, drawn on the ground in both looks (the game sets them with the session; null: none).</summary>
    public I76.Sim.Terrain.Craters? Craters { get; set; }

    private readonly HashSet<ChunkState> _cratered = [];
    private static readonly bool CraterLog = System.Environment.GetEnvironmentVariable("I76_CRATER_LOG") == "1";
    private readonly Dictionary<(ChunkState C, int L), (Task<TerrainLodMesh> Job, int Ver)> _craterJobs = [];
    /// <summary>The 1997 meshes and levels made again for craters, and the time the levels took off the main thread (ms).</summary>
    public int CraterRebuilds { get; private set; }
    public double CraterMs => System.Diagnostics.Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _craterTicks)).TotalMilliseconds;
    private long _craterTicks;

    /// <summary>
    /// The ground under the rectangle (game metres) changed with the craters: the chunks that draw it are made again off the main thread,
    /// the 1997 mesh and every level made so far (<see cref="PumpCraters"/>), each kept on show as it was until its new one is made (a
    /// frame or a few). Their boxes take in the deepest a crater goes.
    /// </summary>
    public void RefreshCraters(float gx0, float gz0, float gx1, float gz1)
    {
        if (_world is null) return;
        float size = Chunk * SampleSize;
        foreach (var c in _chunks)
        {
            float cx = c.X0 * SampleSize, cz = c.Z0 * SampleSize;
            if (cx > gx1 + SampleSize || cx + size < gx0 - SampleSize || cz > gz1 + SampleSize || cz + size < gz0 - SampleSize) continue;
            c.Ver++;
            for (int l = 0; l < TerrainLodMesh.Levels; l++) c.Pending[l] = null;   // jobs started before would bring back the old shape
            if (c.Box.Size != Vector3.Zero)
            {
                c.Box = c.Box.Merge(new Aabb(c.Box.Position + new Vector3(0, I76.Sim.Terrain.Craters.Lowest, 0), new Vector3(c.Box.Size.X, 0.01f, c.Box.Size.Z)));
                c.Mi.CustomAabb = c.Box;
                if (c.Caster is not null) c.Caster.CustomAabb = c.Box;
            }
            var world = _world; var craters = Craters; int x0 = c.X0, z0 = c.Z0;
            _craterFaithful[c] = (Task.Run(() => FaithfulArrays(world, x0, z0, craters)), c.Ver);
            CraterRebuilds++;
            _cratered.Add(c);
        }
    }

    private readonly Dictionary<ChunkState, (Task<(Vector3[] V, Vector3[] N, Vector2[] Uv, Vector2[] Uv2, int[] I)> Job, int Ver)> _craterFaithful = [];

    /// <summary>Each frame: the levels of the chunks a crater changed are made again (any made so far), and put on show when done.</summary>
    private void PumpCraters()
    {
        if (_cratered.Count == 0 && _craterJobs.Count == 0 && _craterFaithful.Count == 0) return;
        // the 1997 meshes, made off the main thread, put in as they come
        foreach (var (c, (job, ver)) in _craterFaithful.ToList())
        {
            if (!job.IsCompleted) continue;
            _craterFaithful.Remove(c);
            if (job.IsFaulted) { GD.PrintErr($"terrain crater: chunk {c.X0},{c.Z0}: {job.Exception?.GetBaseException()}"); continue; }
            if (ver != c.Ver) continue;
            var a = job.Result;
            using var ar = new Godot.Collections.Array();
            ar.Resize((int)Mesh.ArrayType.Max);
            ar[(int)Mesh.ArrayType.Vertex] = a.V; ar[(int)Mesh.ArrayType.Normal] = a.N; ar[(int)Mesh.ArrayType.TexUV] = a.Uv;
            ar[(int)Mesh.ArrayType.TexUV2] = a.Uv2; ar[(int)Mesh.ArrayType.Index] = a.I;
            c.FaithfulMesh.ClearSurfaces();
            c.FaithfulMesh.AddSurfaceArrays(Mesh.PrimitiveType.Triangles, ar);
            c.FaithfulStale = false;
        }
        foreach (var ((c, l), (job, ver)) in _craterJobs.ToList())
        {
            if (!job.IsCompleted) continue;
            _craterJobs.Remove((c, l));
            if (job.IsFaulted) { GD.PrintErr($"terrain crater: chunk {c.X0},{c.Z0}: {job.Exception?.GetBaseException()}"); continue; }
            if (ver != c.Ver) continue;
            c.Lod[l] = job.Result.ToMesh();
            c.BuiltVer[l] = ver;
            if (c.Level == l) c.Mi.Mesh = c.Lod[l];   // (the shadow caster takes the new mesh at the next level update)
        }
        if (Surface is not { } surf) { _cratered.Clear(); return; }
        foreach (var c in _cratered.ToList())
        {
            bool done = true;
            for (int l = 0; l < TerrainLodMesh.Levels; l++)
            {
                if (c.Lod[l] is null || c.BuiltVer[l] == c.Ver) continue;
                done = false;
                if (_craterJobs.ContainsKey((c, l))) continue;
                int x0 = c.X0, z0 = c.Z0, lvl = l, ver = c.Ver;
                var craters = Craters;
                _craterJobs[(c, l)] = (Task.Run(() =>
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    var m = TerrainLodMesh.Build(surf, x0, z0, lvl, craters);
                    Interlocked.Add(ref _craterTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                    return m;
                }), ver);
            }
            if (done && !_craterJobs.Keys.Any(k => k.C == c)) _cratered.Remove(c);
        }
        // I76_CRATER_LOG=1: what the craters' chunks cost, once they are all made
        if (CraterLog && _cratered.Count == 0 && _craterJobs.Count == 0 && _craterFaithful.Count == 0)
            GD.Print($"terrain craters: {CraterRebuilds} chunk redraws so far, the levels {CraterMs:0} ms of building off the main thread in all");
    }

    // ---- the map editor: chunks redrawn after their samples changed ------------------------------------------------

    /// <summary>Chunks whose meshes are out of date, for the map editor's throttled redraw (<see cref="PumpEdits"/>).</summary>
    public int StaleChunks { get; private set; }
    private const int MaxRebuildJobs = 6, MaxFaithfulPerFrame = 12;

    /// <summary>Raised on the main thread when the surface has been brought up to date for an edit: the rectangle of samples whose drawn height can have changed.</summary>
    public event Action<(int X0, int Z0, int X1, int Z1)>? Refreshed;
    private (int X0, int Z0, int X1, int Z1)? _toRefresh;
    private Task<(int X0, int Z0, int X1, int Z1)>? _refreshing;
    /// <summary>The surface refreshes made and the time they took (off the main thread), for the editor's frame-time log.</summary>
    public int RefreshCount { get; private set; }
    public double RefreshMs { get; private set; }

    /// <summary>
    /// The samples in the rectangle (global sample coordinates, inclusive) changed in the mission's terrain. Edits are gathered:
    /// one <see cref="IMapSurface.Refresh"/> at a time runs on the thread pool for what has come in since the last, and when it
    /// is done the chunks it reaches are marked (<see cref="Refreshed"/> says where): <see cref="PumpEdits"/> then makes their
    /// meshes anew a few at a time, also off the main thread, and meanwhile they draw as they were.
    /// </summary>
    public void RefreshRegion(int sx0, int sz0, int sx1, int sz1)
    {
        _toRefresh = _toRefresh is { } p ? (Math.Min(p.X0, sx0), Math.Min(p.Z0, sz0), Math.Max(p.X1, sx1), Math.Max(p.Z1, sz1)) : (sx0, sz0, sx1, sz1);
    }

    private void PumpRefresh()
    {
        if (_refreshing is { IsCompleted: true } t)
        {
            _refreshing = null;
            if (t.IsFaulted) GD.PrintErr($"terrain edit: surface refresh: {t.Exception?.GetBaseException()}");
            else MarkChunks(t.Result);
        }
        if (_refreshing is not null || _toRefresh is not { } r || _world is not { } world) return;
        _toRefresh = null;
        // the ground past the tiles is made from the tiles' edges: the next to ask for it (a playtest's simulation, a 1997 chunk made
        // again, the next world built) gets it made from the edited heights; this node's surface keeps the one it was made with
        world.ForgetOutside();
        if (Surface as IMapSurface is { } surf)
        {
            _refreshing = Task.Run(() =>
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var vis = surf.Refresh(world.Terrain, r.X0, r.Z0, r.X1, r.Z1);
                RefreshMs += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds; RefreshCount++;
                return vis;
            });
        }
        else MarkChunks((r.X0 - 3, r.Z0 - 3, r.X1 + 3, r.Z1 + 3));
    }

    /// <summary>The chunks that draw any sample of the rectangle are out of date: their meshes are made again.</summary>
    private void MarkChunks((int X0, int Z0, int X1, int Z1) vis)
    {
        var (vx0, vz0, vx1, vz1) = vis;
        foreach (var c in _chunks)
        {
            // a chunk draws samples X0..X0+Chunk, and the 1997 one reads two beyond for its needle filter
            if (c.X0 > vx1 + 1 || c.X0 + Chunk < vx0 - 1 || c.Z0 > vz1 + 1 || c.Z0 + Chunk < vz0 - 1) continue;
            c.Ver++;
            c.FaithfulStale = true;
            for (int l = 0; l < TerrainLodMesh.Levels; l++)
            {
                if (l != c.Level) c.Lod[l] = null;     // the level on show stays, as it was, until its new mesh is made
                c.Pending[l] = null;                   // jobs started before the edit would bring back the old shape
            }
            if (Surface is { } sf)
            {
                float f = (float)ClassicTerrainSurface.MaxFree, size = Chunk * SampleSize;
                var (lo, hi) = sf.HeightRange(c.X0, c.Z0, Chunk);
                c.Box = new Aabb(new Vector3(-f, lo, -size - f), new Vector3(size + 2 * f, hi - lo, size + 2 * f));
                c.Mi.CustomAabb = c.Box;
                if (c.Caster is not null) c.Caster.CustomAabb = c.Box;
            }
        }
        Refreshed?.Invoke(vis);
    }

    /// <summary>The cavity maps (the hollows the ground materials put gravel in) of the chunks the rectangle of samples reaches, made again from the new heights.</summary>
    public void RefreshCavities(int sx0, int sz0, int sx1, int sz1)
    {
        if (_world is not { } world) return;
        foreach (var c in _chunks)
        {
            if (c.X0 > sx1 + 1 || c.X0 + Chunk < sx0 - 1 || c.Z0 > sz1 + 1 || c.Z0 + Chunk < sz0 - 1) continue;
            if (c.Modern is ShaderMaterial m && m.GetShaderParameter("has_cavity").AsBool())
            {
                // the image held past the call that copies it (an argument's wrapper is the caller's to keep: see MeshArrays)
                var img = TerrainMaterials.Cavity(world, c.X0, c.Z0);
                m.SetShaderParameter("cavity_tex", ImageTexture.CreateFromImage(img));
                GC.KeepAlive(img);
            }
        }
    }

    private bool Current(ChunkState c, int level) => c.Lod[level] is not null && c.BuiltVer[level] == c.Ver;

    /// <summary>
    /// Each frame while the map editor works: starts the nearest stale chunks' new meshes (at the level they draw), puts finished
    /// ones in, and rebuilds the 1997 meshes of stale chunks while that look shows.
    /// </summary>
    private void PumpEdits()
    {
        if (_world is null) return;
        MainThread.Check("terrain edits");
        PumpRefresh();
        int stale = _refreshing is not null || _toRefresh is not null ? 1 : 0;
        if (Levelled && Surface is { } surf)
        {
            int jobs = 0, uploads = 0;
            foreach (var c in _chunks) if (c.Rebuild is not null) jobs++;
            foreach (var c in _chunks)
            {
                if (c.Rebuild is { IsCompleted: true } done)
                {
                    c.Rebuild = null;
                    if (done.IsFaulted) GD.PrintErr($"terrain edit: chunk {c.X0},{c.Z0}: {done.Exception?.GetBaseException()}");
                    if (done.IsCompletedSuccessfully && c.RebuildVer == c.Ver && uploads < MaxUploadsPerFrame)
                    {
                        if (EditDebug) GD.Print("terrain edit: chunk " + c.X0 + "," + c.Z0 + " L" + c.RebuildLevel + " uploaded, max y " + done.Result.Vertices.Max(v => v.Y).ToString("0.0") + ", on show: " + (c.Mi.Mesh == c.Lod[c.RebuildLevel]));
                        c.Lod[c.RebuildLevel] = done.Result.ToMesh();
                        c.BuiltVer[c.RebuildLevel] = c.Ver;
                        if (c.Level == c.RebuildLevel) c.Mi.Mesh = c.Lod[c.Level];
                        uploads++;
                    }
                    jobs--;
                }
            }
            var todo = new List<ChunkState>();
            foreach (var c in _chunks)
            {
                if (c.Level < 0 || Current(c, c.Level)) continue;
                stale++;
                if (c.Rebuild is null) todo.Add(c);
            }
            todo.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            foreach (var c in todo)
            {
                if (jobs >= MaxRebuildJobs) break;
                int x0 = c.X0, z0 = c.Z0, level = c.Level;
                c.RebuildVer = c.Ver; c.RebuildLevel = level;
                c.Rebuild = Task.Run(() => TerrainLodMesh.Build(surf, x0, z0, level, Craters));
                jobs++;
            }
        }
        else if (!Levelled)
        {
            var todo = _chunks.Where(c => c.FaithfulStale).OrderBy(c => c.Distance).Take(MaxFaithfulPerFrame).ToArray();
            var world = _world;
            var arrays = new (Vector3[] V, Vector3[] N, Vector2[] Uv, Vector2[] Uv2, int[] I)[todo.Length];
            Parallel.For(0, todo.Length, i => arrays[i] = FaithfulArrays(world, todo[i].X0, todo[i].Z0, Craters));
            for (int i = 0; i < todo.Length; i++)
            {
                var a = arrays[i];
                using var ar = new Godot.Collections.Array();
                ar.Resize((int)Mesh.ArrayType.Max);
                ar[(int)Mesh.ArrayType.Vertex] = a.V; ar[(int)Mesh.ArrayType.Normal] = a.N; ar[(int)Mesh.ArrayType.TexUV] = a.Uv;
                ar[(int)Mesh.ArrayType.TexUV2] = a.Uv2; ar[(int)Mesh.ArrayType.Index] = a.I;
                todo[i].FaithfulMesh.ClearSurfaces();
                todo[i].FaithfulMesh.AddSurfaceArrays(Mesh.PrimitiveType.Triangles, ar);
                todo[i].FaithfulStale = false;
            }
            stale += _chunks.Count(c => c.FaithfulStale);
        }
        StaleChunks = stale;
        if (EditDebug && ++_editFrames % 20 == 0) GD.Print("terrain edit: " + stale + " stale, " + _chunks.Count(c => c.Rebuild is not null) + " jobs, vers " + string.Join(",", _chunks.Where(c => c.Ver > 0).Take(6).Select(c => c.Ver + "/" + c.BuiltVer[Math.Max(c.Level, 0)] + "/L" + c.Level)));
    }
    private static readonly bool EditDebug = System.Environment.GetEnvironmentVariable("I76_EDITOR_DEBUG") == "1";
    private int _editFrames;

    private static readonly bool Stats = System.Environment.GetEnvironmentVariable("I76_TERRAIN_STATS") == "1";
    private int _frames;

    private Task? _warm;
    private (ChunkState C, int L, int Ver)[] _warmTodo = [];
    private TerrainLodMesh[] _warmBuilt = [];
    private int _warmTick;

    /// <summary>
    /// While the 1997 look shows and the modern terrain is built: keeps the levels the camera would want made (a dozen chunks at a
    /// time, off the main thread) and drops far ones, so that turning the modern look on finds them ready, wherever the camera went.
    /// </summary>
    private void Warm()
    {
        if (Editing) return;
        if (_warm is not null)
        {
            if (!_warm.IsCompleted) return;
            if (!_warm.IsFaulted)
                // (not one a crater made since has made stale: RefreshCraters moved its version on)
                foreach (var ((c, l, ver), i) in _warmTodo.Select((t, i) => (t, i)))
                    if (c.Ver == ver && c.Lod[l] is null) { c.Lod[l] = _warmBuilt[i].ToMesh(); c.BuiltVer[l] = ver; }
            _warm = null; _warmTick = 19;   // go on at once if there was something
            return;
        }
        if (++_warmTick < 20 || GetViewport()?.GetCamera3D() is not { } cam || Surface is null) return;
        _warmTick = 0;
        ComputeWants(cam);
        foreach (var c in _chunks)
            for (int l = 0; l < TerrainLodMesh.Levels - 1; l++)
                if (c.Distance > Range[l] + Evict[l]) c.Lod[l] = null;
        var todo = _chunks.Where(c => c.Lod[c.Want] is null).OrderBy(c => c.Distance).Take(12).Select(c => (c, c.Want, c.Ver)).ToArray();
        if (todo.Length == 0) return;
        var built = new TerrainLodMesh[todo.Length];
        var surf = Surface;
        _warmTodo = todo; _warmBuilt = built;
        _warm = MissionBuilder.Background(() => Parallel.For(0, todo.Length, i => built[i] = TerrainLodMesh.Build(surf, todo[i].c.X0, todo[i].c.Z0, todo[i].Want, Craters)));
    }

    /// <summary>The map editor is open: edited chunks are made anew (<see cref="PumpEdits"/>).</summary>
    public bool Editing { get; set; }

    public override void _Process(double delta)
    {
        Frame++;
        if (_stream) StreamUpdateTimed();
        if (!Levelled) { if (Editing) PumpEdits(); PumpCraters(); if (ModernAttached) Warm(); if (Audit) AuditGround(); return; }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        UpdateLevels(force: false);
        PagesAhead(delta);
        if (Editing) PumpEdits();
        PumpCraters();
        I76.Game.Boot.FrameProfiler.TerrainUpdateMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (Audit) AuditGround();
        // I76_TERRAIN_STATS=1: the levels in use, the vertices they hold and what the frame drew, once a second
        if (Stats && _frames == 0) RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        if (Stats && ++_frames % 30 == 0)
        {
            var per = new int[TerrainLodMesh.Levels];
            foreach (var c in _chunks) per[c.Level]++;
            GD.Print($"terrain: levels {string.Join("/", per)}, {ModernVertices / 1000}k vertices, update {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0.00} ms; gpu {RenderingServer.ViewportGetMeasuredRenderTimeGpu(GetViewport().GetViewportRid()):0.00} ms; " +
                $"frame: {Engine.GetFramesPerSecond()} fps, {Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame) / 1000:0}k primitives, " +
                $"{Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame)} draws, process {Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0} ms");
        }
    }

    private static readonly bool PagesAheadOn = System.Environment.GetEnvironmentVariable("I76_PAGES_AHEAD") != "0";
    private System.Numerics.Vector3? _aheadEye;

    /// <summary>
    /// The smoothed surface's finest pages (DrawnGround) where the camera is heading, made in the background before the plants and the
    /// meshes ask for them (they read the same pages). The simulation used to make them for its cars while they drove on the float pages;
    /// on the ground grid it reads none, and a plant chunk or a finest mesh made its own pages (a cold shrub chunk ~0.1 s of its worker, ~2 ms
    /// on made pages).
    /// I76_PAGES_AHEAD=0 leaves it out (A/B).
    /// </summary>
    private void PagesAhead(double delta)
    {
        if (!PagesAheadOn || Surface is not TerrainSurface s || DrawnGround.Of(s) is not { } pages || delta <= 0) return;
        var e = Eye;
        double vx = 0, vz = 0;
        if (_aheadEye is { } was) { vx = (e.X - was.X) / delta; vz = (e.Z - was.Z) / delta; }
        if (vx * vx + vz * vz > 150.0 * 150.0) vx = vz = 0;   // a camera cut, not a speed
        _aheadEye = e;
        pages.AheadOf(e.X, e.Z, vx, vz);
    }

    private static readonly bool Audit = System.Environment.GetEnvironmentVariable("I76_TERRAIN_AUDIT") == "1";
    private bool _auditBad;

    /// <summary>
    /// I76_TERRAIN_AUDIT=1: every frame, whether every chunk that should stand within 350 m of the camera does (made, in the tree,
    /// visible, a mesh), and the nearest one that does not; a line when that changes. For finding frames with no ground.
    /// </summary>
    private void AuditGround()
    {
        if (_world is null || GetViewport()?.GetCamera3D() is not { } cam) return;
        var l = GlobalTransform.AffineInverse() * cam.GlobalPosition;
        float px = l.X, pz = -l.Z, cm = Chunk * SampleSize, best = float.MaxValue; string why = "";
        int cx0 = (int)MathF.Floor(px / cm), cz0 = (int)MathF.Floor(pz / cm), n = (int)MathF.Ceiling(350f / cm) + 1, cells = MissionFile.ZmapGrid * TerrainTiles.Tile / Chunk;
        for (int cz = Math.Max(0, cz0 - n); cz <= Math.Min(cells - 1, cz0 + n); cz++)
            for (int cx = Math.Max(0, cx0 - n); cx <= Math.Min(cells - 1, cx0 + n); cx++)
            {
                int x0 = cx * Chunk, z0 = cz * Chunk;
                if (_world.Terrain.TileAt(z0 / TerrainTiles.Tile, x0 / TerrainTiles.Tile) == MissionFile.ZmapEmpty) continue;
                float d = StreamPlan.BoxDistance(px, pz, x0, z0);
                if (d > 350f) continue;
                string w = "";
                if (!_byOrigin.TryGetValue((x0, z0), out var c)) w = _jobs.TryGetValue((x0, z0), out var j) ? (j.IsCompleted ? "job done, not added" : "job running") : "no chunk, no job";
                else if (!c.Mi.IsInsideTree()) w = "not in tree";
                else if (!c.Mi.Visible) w = "hidden";
                else if (c.Mi.Mesh is null) w = "no mesh";
                if (w != "" && d < best) { best = d; why = $"{w} at {x0},{z0}"; }
            }
        bool bad = best < float.MaxValue;
        if (bad || _auditBad)
            GD.Print($"audit: frame {Engine.GetFramesDrawn()} {(bad ? $"GAP {best:0} m from the camera ({why})" : "ground whole again")}; camera {px:0},{pz:0}; {_chunks.Count} chunks, {_jobs.Count} jobs");
        _auditBad = bad;
    }

    /// <summary>Each chunk's wanted level from its distance to the camera, neighbours at most one apart.</summary>
    private void ComputeWants(Camera3D cam)
    {
        // every frame, so plain loops and no allocation (it was LINQ, ~0.6 ms a frame): the chunks' boxes from
        // this node's one transform, not each chunk's GlobalPosition (an engine call apiece)
        var eye = cam.GlobalPosition;
        var xf = GlobalTransform;
        int finest = FinestLevel;
        foreach (var c in _chunks)
        {
            var lo = xf * (c.Box.Position + c.Origin);
            var d = (eye.Clamp(lo, lo + c.Box.Size) - eye).Length();
            c.Distance = d;
            int want = 0;
            while (want < Range.Length && d >= Range[want]) want++;
            // a little hysteresis: back to a finer level only well inside its range
            if (c.Level >= 0 && want < c.Level && d > Range[c.Level - 1] - Back) want = c.Level;
            c.Want = Math.Max(want, finest);
        }
        // neighbours at most one level apart
        for (int pass = 0; pass < TerrainLodMesh.Levels - 1; pass++)
            foreach (var c in _chunks)
                foreach (var o in c.Next)
                    if (c.Want > o.Want + 1) c.Want = o.Want + 1;
    }

    /// <summary>
    /// For the first switch to the modern look: builds the levels the camera's view will want, so that
    /// <see cref="UseModern"/> finds them made (the levels near the camera take ~200 ms to build all at once). Steps as
    /// <see cref="MissionBuilder.ModernSteps"/>; the build is off the main thread, the meshes a few a slice.
    /// </summary>
    public IEnumerable<object?> PrewarmSteps()
    {
        if (Surface is null || GetViewport()?.GetCamera3D() is not { } cam) yield break;
        ComputeWants(cam);
        var todo = _chunks.Where(c => c.Lod[c.Want] is null).Select(c => (C: c, L: c.Want, Ver: c.Ver)).ToArray();
        var built = new TerrainLodMesh[todo.Length];
        var surf = Surface;
        var work = MissionBuilder.Background(() => Parallel.For(0, todo.Length, i => built[i] = TerrainLodMesh.Build(surf, todo[i].C.X0, todo[i].C.Z0, todo[i].L, Craters)));
        while (!work.IsCompleted) yield return work;
        if (work.IsFaulted) throw work.Exception!.GetBaseException();
        for (int i = 0; i < todo.Length; i++)
        {
            var (c, l, ver) = todo[i];
            if (c.Ver == ver && c.Lod[l] is null) { c.Lod[l] = built[i].ToMesh(); c.BuiltVer[l] = ver; }   // (not one a crater made since)
            if (i % 3 == 2) yield return null;
        }
    }

    /// <summary>
    /// Picks each chunk's level from its distance, keeps neighbours within one
    /// level of each other (so a finer chunk's edge, fully morphed, meets the
    /// coarser one's), builds finer levels ahead of need and drops far ones.
    /// </summary>
    private void UpdateLevels(bool force)
    {
        if (Surface is null || GetViewport()?.GetCamera3D() is not { } cam) return;
        ComputeWants(cam);
        var eye = GlobalTransform.AffineInverse() * cam.GlobalPosition;
        Eye = new System.Numerics.Vector3(eye.X, eye.Y, -eye.Z);
        // finished builds become meshes: a few a frame, and the wanted ones within a time budget (an upload is an engine call on this
        // thread, ~10 ms for a near chunk: all of a jump's chunks at once was a freeze of a quarter second or more)
        int uploads = 0;
        long tUp = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var c in _chunks)
            for (int l = 0; l < TerrainLodMesh.Levels - 1; l++)
                if (c.Pending[l] is { IsCompleted: true } t
                    && (force || uploads < MaxUploadsPerFrame || (c.Want == l && System.Diagnostics.Stopwatch.GetElapsedTime(tUp).TotalMilliseconds < UploadBudgetMs)))
                {
                    c.Lod[l] = t.Result.ToMesh();
                    c.BuiltVer[l] = c.Ver;
                    c.Pending[l] = null;
                    uploads++;
                }
        // what is needed now and not built: with a camera that jumped, hundreds of chunks. Built here only when forced (the first
        // switch to the modern look); otherwise started in the background, nearest first, and meanwhile a chunk shows the nearest
        // coarser level it has (the coarsest always is), as a chunk the prefetch had not reached always did.
        _now.Clear();
        foreach (var c in _chunks) if (c.Lod[c.Want] is null) _now.Add(c);
        if (_now.Count > 0)
        {
            var surf = Surface;
            if (force)
            {
                var now = _now;
                var built = new TerrainLodMesh[now.Count];
                Parallel.For(0, now.Count, i => built[i] = now[i].Pending[now[i].Want] is { } p ? p.Result : TerrainLodMesh.BuildCached(surf, now[i].X0, now[i].Z0, now[i].Want, Craters));
                for (int i = 0; i < now.Count; i++) { now[i].Lod[now[i].Want] = built[i].ToMesh(); now[i].BuiltVer[now[i].Want] = now[i].Ver; now[i].Pending[now[i].Want] = null; }
            }
            else
            {
                if (_now.Count > 1) _now.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                int inFlight = 0;
                foreach (var c in _chunks) foreach (var p in c.Pending) if (p is { IsCompleted: false }) inFlight++;
                foreach (var c in _now)
                {
                    if (inFlight >= MaxNowJobs) break;
                    if (c.Pending[c.Want] is not null) continue;
                    int x0 = c.X0, z0 = c.Z0, lvl = c.Want;
                    c.Pending[lvl] = Task.Run(() => TerrainLodMesh.Build(surf, x0, z0, lvl, Craters));
                    inFlight++;
                }
            }
        }
        int jobs = 0;
        foreach (var c in _chunks)
            foreach (var p in c.Pending)
                if (p is not null) jobs++;
        long verts = 0;
        int finest = FinestLevel;
        foreach (var c in _chunks)
        {
            int show = c.Want;
            while (c.Lod[show] is null && show < TerrainLodMesh.Levels - 1) show++;   // not made yet: the nearest coarser one
            if (c.Level != show || force)
            {
                c.Level = show;
                c.Mi.Mesh = c.Lod[c.Level];
            }
            if (c.Caster is not null)
            {
                // the shadow map takes the next coarser level, built or not yet (the coarsest always is)
                // (past the 5 m grid the drawn level itself: the sun's shadows end well inside the 800 m level)
                // (Smooth Terrain's surface casts from the level drawn where the coarser one stands off it: its walls are as steep as the
                // original's, and a coarser level's triangles cut across a face stand metres proud of it, so the face was shadowed in blobs;
                // a chunk whose drawn level lies within CasterProud of the next one's surface casts from that, as the classic surface does)
                var drawn = c.Lod[c.Level];
                var m = c.Lod[Math.Min(c.Level + 1, Math.Max(c.Level, CasterCoarsest))] ?? drawn;
                if (Surface is TerrainSurface && !CoarseCasters && drawn is not null && m != drawn && TerrainLodMesh.ProudOfMesh(drawn) > CasterProud) m = drawn;
                if (c.CasterMesh != m) c.Caster.Mesh = c.CasterMesh = m;   // (reading Mesh back is an engine call)
                // none past the shadow map's reach (1.5 km) and the longest shadow that can fall into it: half the Far draw's calls were these
                bool cast = _modern && c.Distance < CasterReach;   // (the 1997 look has no shadow map)
                if (c.Casting != cast) c.Caster.Visible = c.Casting = cast;
            }
            int nv = TerrainLodMesh.Quads(c.Level) + 1;
            verts += nv * nv;
            for (int l = 0; l < TerrainLodMesh.Levels - 1; l++)
            {
                if (l == c.Level) continue;
                // finer than Terrain Detail draws: never shown, so neither made nor kept (Low made the 1.25 m level of every chunk in reach)
                if (c.Distance > Range[l] + Evict[l] || l < finest) { c.Lod[l] = null; continue; }
                if (c.Lod[l] is null && c.Pending[l] is null && jobs < MaxJobs && c.Distance < Range[l] + Prefetch[l] && (l == 0 || c.Distance > Range[l - 1] - Prefetch[l - 1]))
                {
                    var surf = Surface;
                    int x0 = c.X0, z0 = c.Z0, lvl = l;
                    c.Pending[l] = Task.Run(() => TerrainLodMesh.Build(surf, x0, z0, lvl, Craters));
                    jobs++;
                }
            }
        }
        ModernVertices = verts;
    }

    private static readonly (int, int)[] Neighbours = [(1, 0), (-1, 0), (0, 1), (0, -1)];
}
