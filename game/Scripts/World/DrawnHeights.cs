using I76.Formats.Assembly;

namespace I76.Game.World;

/// <summary>
/// The modern look's ground as it is drawn this frame, for what is laid on it (the drop shadows, the skid marks, the slicks): the level
/// of detail the chunk draws (TerrainNode), slid toward the next coarser level's shape with the distance from the main camera as
/// terrain_modern.gdshader slides it, read from the drawn ground's pages (<see cref="DrawnGround.TryHeight"/>). The simulation's
/// ground (the original's heightfield, unless Smooth Terrain is on) lies up to metres off it at a cliff's foot or rim, and up
/// to a few decimetres on near-flat ground, enough to sink a shadow laid on it under the drawn ground or float it over. The craters
/// (TerrainNode.Craters) are added on top, as the meshes add them.
/// Rendering only, main thread.
/// </summary>
public sealed class DrawnHeights(TerrainNode node, DrawnGround pages)
{
    private const double ChunkMetres = TerrainNode.Chunk * TerrainNode.SampleSize;

    public DrawnGround Pages => pages;

    /// <summary>Queries that found a page not made yet (it is then made on the pool): the caller took its own ground.</summary>
    public int Misses { get; private set; }

    private int _cx = int.MinValue, _cz, _level;
    private int _frame = -1;

    /// <summary>
    /// The drawn ground's height (game frame, metres) at game (x, z), or null where the modern look does not draw it now (the 1997 look,
    /// off the map's chunks, past the paged levels) or its page is not made yet.
    /// </summary>
    public float? Height(double x, double z) => OnPages(x, z) is { } h ? h + (node.Craters?.Height(x, z) ?? 0) : null;

    /// <summary>The drawn ground's pages' height (the meshes' points before the craters, which <see cref="Height"/> adds).</summary>
    private float? OnPages(double x, double z)
    {
        int cx = (int)Math.Floor(x / ChunkMetres), cz = (int)Math.Floor(z / ChunkMetres);
        // the chunk's level, read once a frame per chunk (the queries of one caster fall in one or two)
        int frame = node.Frame;
        if (cx != _cx || cz != _cz || frame != _frame) { _cx = cx; _cz = cz; _frame = frame; _level = node.DrawnLevel(cx, cz); }
        int level = _level;
        if (level < 0 || level >= DrawnGround.Levels) return null;
        if (!pages.TryHeight(x, z, level, out float h)) { Misses++; return null; }
        if (level + 1 >= TerrainLodMesh.Levels) return h;
        // the morph: by the vertex's distance from the main camera, over the last stretch of the level's range
        var eye = node.Eye;
        double dx = x - eye.X, dy = h - eye.Y, dz = z - eye.Z, d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        float s0 = TerrainLodMesh.MorphStart[level], s1 = TerrainLodMesh.MorphEnd(level);
        double k = Math.Clamp((d - s0) / (s1 - s0), 0, 1);
        if (k <= 0) return h;
        // the next level's page (the shadow map's caster level, made with the drawn one as a rule); past the paged levels the drawn level's
        if (level + 1 >= DrawnGround.Levels || !pages.TryHeight(x, z, level + 1, out float h1)) return h;
        return (float)(h + (h1 - h) * k);
    }
}
