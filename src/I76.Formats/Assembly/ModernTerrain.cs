using System.Numerics;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// The surface the modern look draws a mission's terrain from, by the Smooth Terrain rule (<see cref="MissionWorld.SmoothTerrain"/>):
/// on, <see cref="TerrainSurface"/> (each quad folded along its own diagonal, a cliff one smooth face, shaped freely but where the cars
/// touch), which the cars then drive on; off, <see cref="ClassicTerrainSurface"/> (every quad folded along one diagonal, hugging the
/// grid the cars drive on on every cell they reach). What either is made from, its bake cache key, and the surface made or read back.
/// </summary>
public sealed class ModernTerrain
{
    private readonly TerrainTiles _tiles;
    private readonly IReadOnlyList<GroundBox> _pins;
    private readonly List<Vector2> _seeds = [];
    private readonly OutsideGround? _outside;
    private readonly List<(Vector3 A, Vector3 B)> _links = [];
    private readonly List<TerrainSurface.RoadSpan>? _roads;
    private readonly List<Vector2>? _spawns;

    /// <summary>Smooth Terrain's surface (true) or the classic one.</summary>
    public bool Smooth { get; }

    /// <summary>The inputs of the world's surface by its own rule (<see cref="MissionWorld.SmoothTerrain"/>).</summary>
    public static ModernTerrain Of(MissionWorld world) => new(world, world.SmoothTerrain);

    /// <summary>The inputs of the world's surface of either kind.</summary>
    public static ModernTerrain Of(MissionWorld world, bool smooth) => new(world, smooth);

    private ModernTerrain(MissionWorld world, bool smooth)
    {
        Smooth = smooth;
        _tiles = world.Terrain;
        _pins = world.Footprints();
        if (_tiles.Huge) return;   // in blocks, seedless (BlockedSurface)
        _seeds = TerrainSurface.Seeds(world).ToList();
        _outside = world.Outside;
        _links = TerrainSurface.Links(world);
        if (!smooth) return;
        _roads = TerrainSurface.Roads(world);
        _spawns = TerrainSurface.Spawns(world);
    }

    /// <summary>The bake cache's key for the whole-map surface (none for a map too big to hold at once).</summary>
    public string? CacheKey() => _tiles.Huge ? null : Smooth
        ? TerrainSurface.CacheKey(_tiles, _seeds, _outside, _pins, _links, _roads, _spawns)
        : ClassicTerrainSurface.CacheKey(_tiles, _seeds, _outside, _pins, _links);

    /// <summary>The surface, made here: a <see cref="BlockedSurface"/> of the kind for a map too big to hold at once.</summary>
    public ITerrainSurface Surface() => _tiles.Huge ? new BlockedSurface(_tiles, pins: _pins, smooth: Smooth) : Make();

    /// <summary>The whole-map surface, made here (not for a map too big to hold at once).</summary>
    public IMapSurface Make() => Smooth
        ? new TerrainSurface(_tiles, _seeds, _outside, _pins, _links, _roads, _spawns)
        : new ClassicTerrainSurface(_tiles, _seeds, _outside, _pins, _links);

    /// <summary>The whole-map surface back from the bake cache's blobs (<see cref="IMapSurface.ToBlobs"/>), or null if they do not fit.</summary>
    public IMapSurface? FromBlobs(IReadOnlyList<BakeCache.Blob> blobs) => Smooth ? TerrainSurface.FromBlobs(blobs) : ClassicTerrainSurface.FromBlobs(blobs);
}
