using System.Numerics;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// What the modern look draws terrain from: a pure function of a point in sample coordinates (<see cref="TerrainSurface"/>, Smooth
/// Terrain's, or <see cref="ClassicTerrainSurface"/> over the whole map, as <see cref="ModernTerrain"/> picks; <see cref="BlockedSurface"/>
/// in blocks of either for a map too big to hold at once).
/// </summary>
public interface ITerrainSurface
{
    /// <summary>The drawn point for sample coordinates: game-frame metres, and the height the shading normal is taken from.</summary>
    Vector3 Point(double fx, double fz, out double shadeY);
    /// <summary>The bilinear surface on the (needle-filtered) samples, metres.</summary>
    double Bilinear(double fx, double fz);
    /// <summary>A (needle-filtered) sample's height, metres: <see cref="Bilinear"/> there.</summary>
    double Sample(int sx, int sz) => Bilinear(sx, sz);
    /// <summary>The smooth surface's normal over a broad span (game frame).</summary>
    Vector3 BroadNormal(double fx, double fz);
    /// <summary>
    /// <see cref="BroadNormal"/> at the n × n points (x0 + i stride, z0 + j stride), row by row: the same values (a surface reads the
    /// smooth heights they share once).
    /// </summary>
    Vector3[] BroadNormals(int x0, int z0, double stride, int n)
    {
        var o = new Vector3[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++) o[j * n + i] = BroadNormal(x0 + i * stride, z0 + j * stride);
        return o;
    }
    /// <summary>Whether the cell with corner (sx, sz) is drivable ground.</summary>
    bool Open(int sx, int sz);
    /// <summary>Done once what a query near sample (sx, sz) reads is ready (a <see cref="BlockedSurface"/> makes its block meanwhile, off the caller's thread); a whole surface is always ready.</summary>
    Task Ready(int sx, int sz) => Task.CompletedTask;
    /// <summary>The lowest and highest the drawn surface can be over a square of samples.</summary>
    (float Min, float Max) HeightRange(int sx, int sz, int size);
    /// <summary>
    /// Whether each quad folds along the diagonal <see cref="TerrainSplit"/> picks for it (the smoothed surface's); false: every quad along
    /// (i+1, j)–(i, j+1), as the classic surface's meshes always did.
    /// </summary>
    bool Folds => true;
}

/// <summary>
/// A surface over a whole map (not one of <see cref="BlockedSurface"/>'s blocks): the bake cache keeps it (<see cref="Key"/>,
/// <see cref="ToBlobs"/>) and the map editor edits it in place (<see cref="Refresh"/>).
/// </summary>
public interface IMapSurface : ITerrainSurface
{
    /// <summary>Names the surface's arrays while they are as built (the bake cache's key); null once edited.</summary>
    string? Key { get; set; }
    /// <summary>The surface's arrays as blobs for the bake cache.</summary>
    List<BakeCache.Blob> ToBlobs();
    /// <summary>The map editor's edit of the samples in the rectangle (inclusive): the arrays brought up to date in place; returns the samples whose drawn points can have changed.</summary>
    (int X0, int Z0, int X1, int Z1) Refresh(TerrainTiles tiles, int sx0, int sz0, int sx1, int sz1);
}

/// <summary>
/// Marks made in the ground while a mission runs (the Craterizer's craters, I76.Sim.Terrain.Craters), for what the drawing lays on the
/// ground on other threads (the plants): their height added to the ground's, and where nothing grows any more.
/// </summary>
public interface IGroundStamps
{
    /// <summary>The marks' height at game (x, z), metres; 0 off them.</summary>
    float Height(double x, double z);
    /// <summary>Whether (x, z) lies in a bowl (blown bare).</summary>
    bool Bare(double x, double z);
}
