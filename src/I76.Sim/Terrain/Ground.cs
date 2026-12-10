using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission;

namespace I76.Sim.Terrain;

/// <summary>One entry of the surface table: eight of them, stride 20 bytes.</summary>
/// <summary>A surface record (stride 0x14): grip, rolling, bump, ?, and the rough-terrain damage per second (an int).</summary>
public readonly record struct Surface(float Grip, float Rolling, float Bump, float Unk_0x0c, int Damage);

/// <summary>What the vehicle code asks of the world.</summary>
public interface IGround
{
    /// <summary>Height and normal under (x, z). y is the query height (structure surfaces within ±3 of it).</summary>
    (float Height, Vector3 Normal) Query(double x, double y, double z);

    /// <summary>The surface id at (x, z), sample >> 13.</summary>
    int SurfaceId(double x, double z);

    Surface Surface(int id);

    /// <summary>The height cell's flag 0x1000 at (x, z), which the AI's planner and probes treat as impassable.</summary>
    bool Impassable(double x, double z) => false;

    /// <summary>The bare heightfield: no structure surfaces. The wall sweep uses it.</summary>
    float BareHeight(double x, double z) => Query(x, 0, z).Height;
    Vector3 BareNormal(double x, double z) => Query(x, 0, z).Normal;
}

/// <summary>
/// The heightfield ground (no structure surfaces yet: the engine first checks
/// the polygons of objects in the world, ramps and bridges).
///
/// Off the map's tiles the original reads every sample as 0 (and 0 anywhere outside the 80x80 grid, the normal straight up): the
/// map's last cell falls to 0 and a plain at 0 runs on. With <paramref name="outside"/> the samples off the tiles are the outside
/// ground's (<see cref="OutsideGround.Raw"/>: the original's 0 round the map but where a low edge carries on, rising far out into the
/// modern look's distant terrain), read the same way everywhere (bilinear, the same normal rule), but for the original's 0 outside the
/// grid's sample range wherever the cell's samples off the tiles read 0 (a high edge on the grid's own border keeps its half-cell step).
/// The surface off the tiles is the original's everywhere: 0, and 5 outside the grid's sample range.
/// </summary>
public sealed class TerrainGround(TerrainTiles tiles, Surface[] surfaces, OutsideGround? outside = null) : IGround
{
    /// <summary>The ground past the map's tiles, or null for the original's (0 everywhere off the map).</summary>
    public OutsideGround? Outside => outside;

    public const float Scale = 0.2f;        // world -> sample
    public const double Bias = 0.5;         // the add-magic rounding in the range check

    /// <summary>The heightfield's tiles (read only: the Developer panel's landmarks scan them).</summary>
    public TerrainTiles Tiles => tiles;

    /// <summary>
    /// Where the modern look's drawn ground comes from for <see cref="Smooth"/> (the mission build's: the same surface the drawing
    /// makes), asked for the first time the ground turns smooth; null: it cannot.
    /// </summary>
    public Func<DrawnGround>? DrawnSource { get; set; }
    private DrawnGround? _drawnMade;

    /// <summary>
    /// Where Smooth Terrain's integer ground comes from (<see cref="GroundGrid"/>: the host's for a network client, else this machine's own,
    /// built from the same surface once a map and kept), asked for the first time the ground turns smooth; null, or null from it (a map too
    /// big to hold at once): the cars drive on <see cref="DrawnSource"/>'s float triangles instead.
    /// </summary>
    public Func<byte[]?, GroundGrid?>? GridSource { get; set; }

    /// <summary>
    /// The grid wanted, by hash (a network client's: the host's, from its join accept), handed to <see cref="GridSource"/>; set before the
    /// ground first turns smooth. Null: this machine's own.
    /// </summary>
    public byte[]? GridHash { get; set; }
    private GroundGrid? _gridMade;
    private bool _gridAsked;

    /// <summary>The integer ground the cars stand on while <see cref="Smooth"/>; null: the original's heightfield, or <see cref="Drawn"/>.</summary>
    public GroundGrid? Grid { get; private set; }

    /// <summary>The drawn ground the cars stand on while <see cref="Smooth"/> and there is no <see cref="Grid"/> (a map too big for one); null otherwise.</summary>
    public DrawnGround? Drawn { get; private set; }

    /// <summary>
    /// Smooth Terrain (docs/deviations.md): height and normal are the modern look's drawn triangles, from the integer grid of them
    /// (<see cref="Grid"/>; <see cref="Drawn"/>'s floats only where there is none) wherever the drawing has a chunk; elsewhere, and while off
    /// (the default), the original's heightfield and normal rule below. The surface ids and the impassable flags stay the samples' either way.
    /// </summary>
    public bool Smooth
    {
        get => Grid is not null || Drawn is not null;
        set
        {
            if (!value) { Grid = null; Drawn = null; return; }
            if (!_gridAsked) { _gridAsked = true; _gridMade = GridSource?.Invoke(GridHash); }
            Grid = _gridMade;
            Drawn = Grid is null ? _drawnMade ??= DrawnSource?.Invoke() : null;
        }
    }

    /// <summary>The smoothed ground's height and normal at (x, z): the grid's, else the drawn ground's; false off them (or with Smooth Terrain off).</summary>
    private bool SmoothAt(double x, double z, out float height, out Vector3 normal)
    {
        if (Grid is { } g) return g.TryQuery(x, z, out height, out normal);
        if (Drawn is { } d) return d.TryQuery(x, z, out height, out normal);
        height = 0; normal = Vector3.UnitY;
        return false;
    }

    public static Surface[] ReadSurfaces(WorldSettings w)
    {
        var s = new Surface[8];
        for (int i = 0; i < 8; i++)
        {
            float F(int k) => BitConverter.ToSingle(w.Unk_0x97, i * 20 + k * 4);
            s[i] = new Surface(F(0), F(1), F(2), F(3), BitConverter.ToInt32(w.Unk_0x97, i * 20 + 16));
        }
        return s;
    }

    private int Raw(int sx, int sz) => tiles.Sample(sx, sz) is { } v ? v & MissionFile.HeightMask : outside?.Raw(sx, sz) ?? 0;

    /// <summary>
    /// Where the original's out-of-range rule (height 0, normal straight up) holds: outside the grid's sample range, with no outside
    /// ground or where the samples off the tiles of the cell the height reads are the plain's 0 (not a low edge's carried height, nor the
    /// distant terrain).
    /// </summary>
    private bool Flat(double x, double z)
    {
        if (InRange(x, z)) return false;
        if (outside is null) return true;
        int sx = (int)MathF.Floor(Scale * (float)x), sz = (int)MathF.Floor(Scale * (float)z);
        for (int dz = 0; dz <= 1; dz++)
            for (int dx = 0; dx <= 1; dx++)
                if (tiles.Sample(sx + dx, sz + dz) is null && outside.Raw(sx + dx, sz + dz) != 0) return false;
        return true;
    }

    private static bool InRange(double x, double z)
    {
        double fx = Scale * (float)x + Bias, fz = Scale * (float)z + Bias;
        return fx >= 0 && fz >= 0 && fx <= 0x2800 && fz <= 0x2800;
    }

    /// <summary>
    /// The craters made in the ground this mission (the Craterizer's), added on top of the finished surface by <see cref="Height"/>,
    /// <see cref="Normal"/> and <see cref="Query"/>; <see cref="OriginalHeight"/> leaves them out.
    /// </summary>
    public Craters Craters { get; } = new();

    /// <summary>Bilinear, floor of the sample coordinate, times 0.1 (or the drawn ground's, <see cref="Smooth"/>), and the craters.</summary>
    public float Height(double x, double z)
    {
        float h = SmoothAt(x, z, out float dh, out _) ? dh : OriginalHeight(x, z);
        return Craters.Count == 0 ? h : h + Craters.Height(x, z);
    }

    /// <summary>
    /// The original's heightfield whatever <see cref="Smooth"/> says: for what only reads the roads' heights, which the drawn ground
    /// holds within 4 cm of it (the AI's road network), so a mission's build need not make the drawn ground along every road.
    /// </summary>
    public float OriginalHeight(double x, double z)
    {
        if (Flat(x, z)) return 0;
        float fx = Scale * (float)x, fz = Scale * (float)z;
        int sx = (int)MathF.Floor(fx), sz = (int)MathF.Floor(fz);
        float tx = fx - sx, tz = fz - sz;
        float a = Raw(sx, sz) + (Raw(sx + 1, sz) - Raw(sx, sz)) * tx;
        float b = Raw(sx, sz + 1) + (Raw(sx + 1, sz + 1) - Raw(sx, sz + 1)) * tx;
        return (a + (b - a) * tz) * 0.1f;
    }

    /// <summary>
    /// As the original has it. The
    /// sample cell is (ftol(0.2x), ftol(0.2z)), and one of its two triangles
    /// gives the normal. Which one is decided by comparing z − iz with
    /// x − ix — the *world* coordinates (FSUBR from the unscaled arguments)
    /// against the *sample* indices, an engine bug: the half is
    /// fixed by roughly z ≤ x, not by where in the cell the point lies.
    /// <list type="bullet">
    /// <item>z − iz ≤ x − ix: the half through (ix, iz), (ix+1, iz), (ix+1, iz+1);
    /// the normal is (+dh/dx, 1, +dh/dz) normalised — its horizontal part
    /// points into the slope.</item>
    /// <item>otherwise: the half through (ix, iz), (ix, iz+1), (ix+1, iz+1),
    /// with the true normal (−dh/dx, 1, −dh/dz).</item>
    /// </list>
    /// Checked against a trace of the original game on a01 (z ≫ x, so always the second
    /// half): driving into a cliff the engine reflects off the face on the
    /// frame the corner sweep reaches it, which the in-cell choice missed
    /// (the flat half's normal gave a weak reflection and the car climbed
    /// the face).
    /// </summary>
    public Vector3 Normal(double x, double z)
    {
        var n = BaseNormal(x, z);
        return Craters.Count > 0 && Craters.Offset(x, z, out _, out float gx, out float gz) ? Craters.Tilt(n, gx, gz) : n;
    }

    private Vector3 BaseNormal(double x, double z)
    {
        if (SmoothAt(x, z, out _, out var dn)) return dn;
        bool inRange = InRange(x, z);
        if (!inRange && Flat(x, z)) return Vector3.UnitY;
        double fx = Scale * x, fz = Scale * z;
        int ix = (int)fx, iz = (int)fz;       // ftol: truncation
        if (!inRange && fx < 0) ix = (int)System.Math.Floor(fx);   // (only the outside ground reaches here: the cell is the one the height reads)
        if (!inRange && fz < 0) iz = (int)System.Math.Floor(fz);
        float a, b, c;
        if (z - iz <= x - ix)
        {
            a = Raw(ix + 1, iz); b = Raw(ix, iz); c = Raw(ix + 1, iz + 1);
        }
        else
        {
            a = Raw(ix, iz + 1); b = Raw(ix + 1, iz + 1); c = Raw(ix, iz);
        }
        float gx = Scale * 0.1f * (a - b), gz = Scale * 0.1f * (c - a);
        float inv = 1f / MathF.Sqrt(gx * gx + gz * gz + 1);
        return new Vector3(gx * inv, inv, gz * inv);
    }

    public (float Height, Vector3 Normal) Query(double x, double y, double z)
    {
        if (!SmoothAt(x, z, out float h, out var n)) return (Height(x, z), Normal(x, z));
        if (Craters.Count > 0 && Craters.Offset(x, z, out float ch, out float gx, out float gz)) { h += ch; n = Craters.Tilt(n, gx, gz); }
        return (h, n);
    }
    public float BareHeight(double x, double z) => Height(x, z);
    public Vector3 BareNormal(double x, double z) => Normal(x, z);

    public int SurfaceId(double x, double z) => SurfaceAt(tiles, x, z);

    /// <summary>
    /// The original's surface id at (x, z): the nearest sample's top bits, 0 on an empty cell and 5 outside the grid's sample range
    /// (0..0x2800, the same rounding).
    /// </summary>
    public static int SurfaceAt(TerrainTiles tiles, double x, double z)
    {
        int sx = (int)MathF.Floor(Scale * (float)x + 0.5f), sz = (int)MathF.Floor(Scale * (float)z + 0.5f);
        if (sx < 0 || sz < 0 || sx > 0x2800 || sz > 0x2800) return 5;
        return ((tiles.Sample(sx, sz) ?? 0) >> 13) & 7;
    }

    public Surface Surface(int id) => surfaces[id & 7];

    public bool Impassable(double x, double z)
    {
        int sx = (int)MathF.Floor(Scale * (float)x + 0.5f), sz = (int)MathF.Floor(Scale * (float)z + 0.5f);
        return ((tiles.Sample(sx, sz) ?? 0) & 0x1000) != 0;
    }
}
