using System.Numerics;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// The modern look's smoothed terrain shape, drawn with Smooth Terrain on (<see cref="ModernTerrain"/>; off draws
/// <see cref="ClassicTerrainSurface"/>); the cars then drive on it (<see cref="DrawnGround"/>), else the simulation keeps the
/// original's bilinear heightfield. Its I76_TERRAIN_* development switches are its own. A pure function of a point
/// in sample coordinates, so any grid drawn from it (any chunk, any level of
/// detail) meets its neighbours exactly.
///
/// <list type="bullet">
/// <item>What cars touch (every cell under a road's ribbon, however steep, and its level shoulders; drivable cells about the spawns; on a
/// surface given only seeds, drivable cells about every seed)
/// is drawn on a smooth surface through the samples (separable monotone cubic,
/// no overshoot), pulled back to within <see cref="Tolerance"/> of the
/// bilinear surface the cars ride on: the cells it reaches (<see cref="Open"/>: nowhere steeper than
/// <see cref="WallGradient"/>, connected to a car, road or script path over such cells, or over a bridge or a
/// ramp from them), and the gentle cells it comes down onto from those (off a drop, down a step).</item>
/// <item>The rest of the drivable ground is shaped as free ground below, held within <see cref="Gap"/> of the simulation's where it is
/// near-flat (<see cref="FlatGradient"/>) and off a cliff's rim or foot (<see cref="RimMin"/>).</item>
/// <item>Cells under a placed object's ground-standing parts (<see cref="GroundFootprints"/>, the pins) are drawn so
/// too, wherever they lie, so every object stands on the drawn ground as it stands on the simulation's.</item>
/// <item>Points with no such cell about them (cliff faces, plateaus no car
/// reaches, the map's edge walls) follow a softened surface (the samples
/// blurred edge-preservingly, so terraces of a few metres melt into slopes
/// while mesa walls keep their flat tops; walls under ground no car reaches
/// lean back from the reached ground at their foot) and are pushed up along its normal by a fractal relief, strongest
/// on steep ground, with ledge-like bands, and sideways by its bulges and gullies read in plan alone (<see cref="Side"/>: no triangle
/// turns over, however tall the wall). How far they may move grows with
/// their height above (or below) the nearest held ground, so a wall still
/// meets the ground where the cars meet it; the lean too moves a point no further,
/// so a wall of any height keeps its top. A cliff's face and its lean-back run smooth in plan (Soft, Unblur): the samples step a
/// cliff that runs at a slant or a curve a sample at a time, and it was drawn as a row of facets jogging in and out.</item>
/// </list>
/// </summary>
public sealed class TerrainSurface : IMapSurface
{
    /// <summary>The most the drawn ground may stand off the simulation's on open cells, metres.</summary>
    public const double Tolerance = 0.04;

    /// <summary>
    /// I76_TERRAIN_FREE=1 (a dev hook, for A/B): the drawn ground ignores the drivable, pinned and come-down-onto cells, every point
    /// is shaped as free ground (no cell held on the simulation's ground, no lean-back from it, no freedom limit above it). Rendering
    /// only; the simulation's ground and the 1997 look are unchanged.
    /// </summary>
    public static readonly bool FreeAll = Environment.GetEnvironmentVariable("I76_TERRAIN_FREE") == "1";

    /// <summary>
    /// I76_TERRAIN_LEAN=1: walls under ground no car reaches lean back from the held ground at their foot (<see cref="LeanSlope"/>), as
    /// they did before the drivable ground off the cars' ground was freed. Off by default: measured from the held cells, which now end
    /// short of most walls, the lean cut their rims into steps.
    /// </summary>
    public static readonly bool LeanBack = Environment.GetEnvironmentVariable("I76_TERRAIN_LEAN") == "1" && !FreeAll;

    /// <summary>A stretch of road between two of its points: their middles (sample coordinates) and its half width (samples).</summary>
    public readonly record struct RoadSpan(Vector2 A, Vector2 B, float Half);

    /// <summary>Samples beside a road's ribbon within which its drivable cells stay on the simulation's ground with it.</summary>
    public const double RoadMargin = 0;

    /// <summary>
    /// Samples past the cells under a road's ribbon within which its shoulders are held with it: steep cells that are no steeper across
    /// the road than a car climbs (a ridge or a ramp the road runs up, level beside it). Shaped as free ground, a cliff's face shaping
    /// read a ramp's slope as a cliff and raised a berm metres high beside the road; a wall or a drop beside the road stays free.
    /// </summary>
    public const float RoadShoulder = 2;

    /// <summary>
    /// How far near-flat drivable ground (<see cref="FlatGradient"/>) off what cars touch may stand off the simulation's (metres): it is
    /// shaped as free ground (cliffs and rims smooth, the floor at their feet with them), held within this of the simulation's ground.
    /// Road ribbons, spawns (<see cref="StrictReach"/> about them) and placed objects stay within <see cref="Tolerance"/>, and the bound
    /// grows from that over <see cref="GapEase"/> samples. I76_TERRAIN_GAP=m sets it.
    /// </summary>
    public static readonly double Gap = double.TryParse(Environment.GetEnvironmentVariable("I76_TERRAIN_GAP"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out double gapEnv) ? Math.Max(Tolerance, gapEnv) : DefaultGap;
    public const double DefaultGap = 0.35;
    /// <summary>Drivable cells within this many samples of a spawn point (of any seed, on a surface given only seeds) are held on the simulation's ground.</summary>
    public const double StrictReach = 2.5;
    /// <summary>Samples from a held cell over which the drivable ground's bound grows from <see cref="Tolerance"/> to <see cref="Gap"/>.</summary>
    public const double GapEase = 3;
    /// <summary>
    /// A cell steeper than this anywhere (rise per unit run, 36°) is no ground a car
    /// reaches. Measured in the simulation (a Piranha on a plane, full throttle): it
    /// climbs 30° from a standing start and with a run-up, stalls on 33–35°, and from
    /// 40° up the corner sweep throws it back off the slope like a wall, at any speed.
    /// </summary>
    public const double WallGradient = 0.73;
    /// <summary>Off drivable ground: the extra freedom per metre of height away from the nearest drivable level.</summary>
    public const double Give = 0.5;

    /// <summary>
    /// Samples from a held cell (in plan) over which free ground's freedom grows from <see cref="Tolerance"/> to <see cref="MaxFree"/>
    /// (with <see cref="FootRule"/> off, the default).
    /// </summary>
    public const double FootEase = 0.75;

    /// <summary>
    /// I76_TERRAIN_FOOT=1: free ground's freedom grows with its height over the held ground about it (<see cref="Give"/> a metre over
    /// <see cref="Clear"/>), so a wall meets a car where the car hits it, as before. Off by default: it held the first cells of every
    /// wall beside a road to the samples' staircase (M13's start road); the freedom grows over <see cref="FootEase"/> in plan instead.
    /// </summary>
    public static readonly bool FootRule = Environment.GetEnvironmentVariable("I76_TERRAIN_FOOT") == "1";
    /// <summary>
    /// Walls under ground no car reaches lean back to this rise per unit run from the
    /// drivable ground at their foot (76°). Steep enough that a car against the wall's
    /// foot meets the drawn face within half a metre up to 1.5 m: the first row of points
    /// into a wall (1.25 m) stands at least 5 m high.
    /// </summary>
    public const double LeanSlope = 4.0;
    /// <summary>The height band next to drivable ground that stays put, metres (a car's corners sweep about this high).</summary>
    public const double Clear = 1.0;
    /// <summary>The most any point moves, metres.</summary>
    public const double MaxFree = 14.0;
    public const double Spacing = 5.0;
    /// <summary>Height steps much larger than this (metres) survive the softening of free ground; smaller ones melt.</summary>
    public const double StepKeep = 9.0;
    /// <summary>
    /// Gentle ground the fill does not drive to is held on the simulation's ground when a car comes down onto it from ground it reaches,
    /// over steep cells each no more than this many metres above the one before (the cell's mean height): off a drop, down a step.
    /// </summary>
    public const float DropRise = 1f;
    /// <summary>A drive-on structure's end links the gentle ground about it whose mean height is at most this far under the structure's top there (a deck's thickness), metres...</summary>
    public const float LinkDrop = 4f;
    /// <summary>... or this far over it.</summary>
    public const float LinkRise = 2f;
    /// <summary>A cell is pinned when a placed object's outline grown by this much (metres) overlaps it.</summary>
    public const float PinMargin = 1f;

    private readonly int _sx0, _sz0, _w, _h;
    private readonly float[] _ht;    // filtered heights, metres
    private readonly float[] _hb;    // blurred heights, metres
    private readonly bool[] _open;   // per cell (indexed like samples; the last row and column unused)
    private readonly bool[] _pin;    // per cell: under a placed object (drawn as an open cell, but no ground a car reaches)
    private readonly bool[] _rest;   // per cell: gentle ground a car does not drive to but comes down onto (held, but no wall leans from it)
    private readonly bool[] _anchor; // per sample: a corner of an open or pinned cell (the lean-back's feet)
    private readonly bool[] _hold;   // per sample: a corner of a held cell (open, pinned or rest: what keeps a wall's foot in place)
    private readonly float[] _cone;  // per sample: the lowest of (anchor height + LeanSlope × distance to it), metres
    private readonly float[] _coneBase; // the height of the anchor that cone stands on
    private readonly float[] _under; // per sample: 1 where drivable ground stands above within two samples (a rim to keep)
    // per sample, derived from _ht (not cached: made again from it): the heights, the lowest and the highest of each 3×3, each blurred
    // isotropically (FaceKernel), for the cliffs' outlines (Soft)
    private readonly float[] _fg, _flo, _fhi;
    // per sample, derived from _cone and _coneBase: how far (samples) the lean-back cone stands out from the drivable ground at its
    // foot, blurred isotropically like the faces' fields (Lean reads it back as a distance through Unblur, smooth in plan)
    private readonly float[] _lean;
    // per cell: within StrictReach of a road, script path or spawn (the cars' ground: drivable cells there stay on the simulation's)
    private readonly bool[] _near;
    // per cell: under a road's ribbon (held on the simulation's ground however steep: a road is where cars drive)
    private readonly bool[] _road;
    // per cell, derived: held on the simulation's ground (a drivable cell near the cars' ground, a pinned one; every drivable one on a
    // seedless surface); per sample: how far (samples) from such a cell, up to GapEase (the bound eases in over it)
    private readonly bool[] _strict;
    private readonly float[] _sd;
    // per cell, derived from _ht: near-flat (FlatGradient): drivable ground off the cars' ground is bound only there
    private bool[]? _flat;

    /// <summary>
    /// Rise per unit run (22°) under which drivable ground is near-flat, where a car may stand: there it stays within <see cref="Gap"/>
    /// of the simulation's; steeper (cliff rims and faces, wall feet) it is shaped as free ground however reachable.
    /// </summary>
    public const double FlatGradient = 0.4;

    /// <summary>
    /// Near-flat drivable ground whose blurred 3×3 extremes are this far apart (metres) is a cliff's rim or foot: it goes free with the
    /// wall from <see cref="RimMin"/> to <see cref="RimFull"/>, its bound released.
    /// </summary>
    public const double RimMin = 3, RimFull = 6;
    private int _openCount;

    public int OpenCells => _openCount;

    /// <summary>
    /// Names this surface's arrays (<see cref="CacheKey"/>) while they are as built, so what is made from it can be kept for the same surface made
    /// again; cleared when the surface is edited (<see cref="Refresh"/>).
    /// </summary>
    public string? Key { get; set; }

    /// <summary>Changes with anything that changes the surface's arrays: cached surfaces (<see cref="CacheKey"/>) are keyed by it.</summary>
    public const int Version = 8;

    /// <summary>Samples of the outside ground the surface holds round the map's bounds (<see cref="OutsideGround"/>): the cubic and the filters reach this far.</summary>
    public const int OutsidePad = 8;

    /// <summary>The bake cache's key for the surface of these tiles from these seeds (and the ground outside them, the objects pinning it and the drive-on links): everything the arrays are made from.</summary>
    public static string CacheKey(TerrainTiles tiles, IReadOnlyList<Vector2> seeds, OutsideGround? outside = null, IReadOnlyList<GroundBox>? pins = null,
        IReadOnlyList<(Vector3 A, Vector3 B)>? links = null, IReadOnlyList<RoadSpan>? roads = null, IReadOnlyList<Vector2>? spawns = null)
    {
        using var k = new BakeCache.Key("terrain-surface");
        k.Add(Version).Add(tiles.TileCount).Add<byte>(tiles.Grid);
        for (int t = 0; t < tiles.TileCount; t++) k.Add(tiles.TileSamples(t));
        k.Add<Vector2>(seeds.ToArray());
        k.Add(outside?.Key ?? "-");
        if (FreeAll) k.Add("free");
        k.Add<GroundBox>((pins ?? []).ToArray());
        k.Add<Vector3>((links ?? []).SelectMany(l => new[] { l.A, l.B }).ToArray());
        k.Add<RoadSpan>((roads ?? []).ToArray());
        if (spawns is not null) k.Add("spawns").Add<Vector2>(spawns.ToArray());
        return k.Finish();
    }

    /// <summary>The surface's arrays, as blobs for the bake cache (<see cref="FromBlobs"/> makes the same surface back).</summary>
    public List<BakeCache.Blob> ToBlobs()
    {
        static byte[] B<T>(T[] a) where T : unmanaged => System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()).ToArray();
        var head = new int[] { _sx0, _sz0, _w, _h, _openCount };
        return [new(0, 0, B(head)), new(1, 0, B(_ht)), new(2, 0, B(_hb)), new(3, 0, B(_open)), new(4, 0, B(_anchor)),
            new(5, 0, B(_cone)), new(6, 0, B(_coneBase)), new(7, 0, B(_under)), new(8, 0, B(_pin)), new(9, 0, B(_rest)), new(10, 0, B(_hold)),
            new(11, 0, B(_near)), new(12, 0, B(_road))];
    }

    /// <summary>A surface from <see cref="ToBlobs"/>' blobs, or null if they do not fit together.</summary>
    public static TerrainSurface? FromBlobs(IReadOnlyList<BakeCache.Blob> b)
    {
        if (b.Count != 13 || b[0].Data.Length != 20) return null;
        static T[] A<T>(byte[] d) where T : unmanaged => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, T>(d).ToArray();
        var head = A<int>(b[0].Data);
        long n = (long)head[2] * head[3];
        if (head[2] <= 0 || head[3] <= 0 || b[1].Data.Length != n * 4 || b[2].Data.Length != n * 4 || b[3].Data.Length != n || b[4].Data.Length != n
            || b[5].Data.Length != n * 4 || b[6].Data.Length != n * 4 || b[7].Data.Length != n * 4 || b[8].Data.Length != n
            || b[9].Data.Length != n || b[10].Data.Length != n || b[11].Data.Length != n || b[12].Data.Length != n) return null;
        return new TerrainSurface(head, A<float>(b[1].Data), A<float>(b[2].Data), A<bool>(b[3].Data), A<bool>(b[4].Data),
            A<float>(b[5].Data), A<float>(b[6].Data), A<float>(b[7].Data), A<bool>(b[8].Data), A<bool>(b[9].Data), A<bool>(b[10].Data),
            A<bool>(b[11].Data), A<bool>(b[12].Data));
    }

    private TerrainSurface(int[] head, float[] ht, float[] hb, bool[] open, bool[] anchor, float[] cone, float[] coneBase, float[] under, bool[] pin,
        bool[] rest, bool[] hold, bool[] near, bool[] road)
    {
        (_sx0, _sz0, _w, _h, _openCount) = (head[0], head[1], head[2], head[3], head[4]);
        (_ht, _hb, _open, _anchor, _cone, _coneBase, _under, _pin, _rest, _hold, _near, _road) = (ht, hb, open, anchor, cone, coneBase, under, pin, rest, hold, near, road);
        int n = _w * _h;
        (_strict, _sd) = (new bool[n], new float[n]);
        Strictness();
        (_fg, _flo, _fhi, _lean) = (new float[n], new float[n], new float[n], new float[n]);
        Faces(0, 0, _w - 1, _h - 1);
        LeanField(0, 0, _w - 1, _h - 1);
    }

    /// <param name="seeds">Points known to be reachable, in sample coordinates (placements, roads); none: every gentle cell is open.</param>
    /// <param name="outside">
    /// The ground past the map's tiles: the surface then holds <see cref="OutsidePad"/> of its samples round the bounds (and in the empty
    /// cells), so the map's last cells are drawn running into it as the simulation has them, and every gentle cell there is open (a car can
    /// come in from outside); every cell touching it is drawn on the simulation's ground, so a high edge falls as the cars meet it. Null:
    /// samples off the tiles take the nearest one's height, the map's edge is level.
    /// </param>
    /// <param name="pins">The placed objects' outlines on the ground (<see cref="GroundFootprints.Of"/>): the cells under them are drawn on the simulation's ground.</param>
    /// <param name="links">The ends of the drive-on structures (<see cref="Links"/>): X and Z in sample coordinates, Y the structure's height there in
    /// metres; a car that reaches the ground at one end (within <see cref="LinkDrop"/> under that height or <see cref="LinkRise"/> over it) reaches the other's.</param>
    public TerrainSurface(TerrainTiles tiles, IEnumerable<Vector2>? seeds = null, OutsideGround? outside = null, IReadOnlyList<GroundBox>? pins = null,
        IReadOnlyList<(Vector3 A, Vector3 B)>? links = null, IReadOnlyList<RoadSpan>? roads = null, IReadOnlyList<Vector2>? spawns = null)
        : this(tiles, seeds, tiles.Bounds() is var (r0, r1, c0, c1)
            ? outside is null ? (c0 * TerrainTiles.Tile, r0 * TerrainTiles.Tile, (c1 - c0 + 1) * TerrainTiles.Tile, (r1 - r0 + 1) * TerrainTiles.Tile)
                : (c0 * TerrainTiles.Tile - OutsidePad, r0 * TerrainTiles.Tile - OutsidePad, (c1 - c0 + 1) * TerrainTiles.Tile + 2 * OutsidePad, (r1 - r0 + 1) * TerrainTiles.Tile + 2 * OutsidePad)
            : default, outside, pins, links, roads, spawns)
    {
    }

    /// <summary>
    /// The surface over a window of samples (a block of <see cref="BlockedSurface"/>): <paramref name="rect"/> is its corner and size in
    /// sample coordinates; seedless, so every gentle cell is open. <paramref name="pins"/> as for the whole map's.
    /// </summary>
    public TerrainSurface(TerrainTiles tiles, (int X0, int Z0, int W, int H) rect, IReadOnlyList<GroundBox>? pins = null) : this(tiles, null, rect, null, pins, null, null, null) { }

    private TerrainSurface(TerrainTiles tiles, IEnumerable<Vector2>? seeds, (int X0, int Z0, int W, int H) rect, OutsideGround? outside, IReadOnlyList<GroundBox>? pins,
        IReadOnlyList<(Vector3 A, Vector3 B)>? links, IReadOnlyList<RoadSpan>? roads, IReadOnlyList<Vector2>? spawns)
    {
        (_sx0, _sz0, _w, _h) = rect;
        int n = _w * _h;
        var raw = new int[n];
        var have = new bool[n];
        var queue = new Queue<int>();
        for (int z = 0; z < _h; z++)
            for (int x = 0; x < _w; x++)
                if (tiles.Sample(_sx0 + x, _sz0 + z) is { } v)
                {
                    int i = z * _w + x;
                    raw[i] = v & MissionFile.HeightMask; have[i] = true; queue.Enqueue(i);
                }
                else if (outside is not null)
                {
                    int i = z * _w + x;
                    raw[i] = outside.Raw(_sx0 + x, _sz0 + z); have[i] = true;
                }
        // samples in empty grid cells inside the bounds take the nearest one's height, so every point has one neighbourhood
        while (queue.Count > 0)
        {
            int i = queue.Dequeue(), x = i % _w, z = i / _w;
            void Visit(int j) { if (!have[j]) { have[j] = true; raw[j] = raw[i]; queue.Enqueue(j); } }
            if (x > 0) Visit(i - 1);
            if (x < _w - 1) Visit(i + 1);
            if (z > 0) Visit(i - _w);
            if (z < _h - 1) Visit(i + _w);
        }
        int w = _w, hh = _h;
        int R(int x, int z) => raw[Math.Clamp(z, 0, hh - 1) * w + Math.Clamp(x, 0, w - 1)];
        // each sample's own, row by row on every core (the passes below likewise): the same values in any order
        var ht = _ht = new float[n];
        Parallel.For(0, _h, z =>
        {
            for (int x = 0; x < w; x++)
            {
                // a lone needle is drawn level with its neighbours, as TerrainNode does (docs/deviations.md)
                int hv = R(x, z), mx = int.MinValue, mn = int.MaxValue;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (dx != 0 || dz != 0) { int q = R(x + dx, z + dz); mx = Math.Max(mx, q); mn = Math.Min(mn, q); }
                int f = hv - mx > 150 ? mx : mn - hv > 150 ? mn : hv;
                ht[z * w + x] = (float)(f * MissionWorld.HeightScale);
            }
        });
        (_fg, _flo, _fhi, _lean) = (new float[n], new float[n], new float[n], new float[n]);
        var faces = Task.Run(() => Faces(0, 0, w - 1, hh - 1));
        // edge-preserving (bilateral) blur, two passes over 5×5: binomial in distance, and a neighbour counts
        // less the more its height differs (σ = StepKeep), so terraces of a few metres melt into slopes while
        // the 20-40 m walls of mesas and buttes keep their flat tops and sharp rims. The weights are DetMath's exponential, so
        // every machine draws (and caches) the same ground: the platform's MathF.Exp rounds differently on Windows
        var hb = _hb = (float[])_ht.Clone();
        var blur = Task.Run(() =>
        {
            var tmp = new float[n];
            float inv2s2 = (float)(1 / (2 * StepKeep * StepKeep));
            for (int pass = 0; pass < 2; pass++)
            {
                var src = pass == 0 ? hb : tmp;
                var dst = pass == 0 ? tmp : hb;
                Parallel.For(0, hh, z =>
                {
                    ReadOnlySpan<float> bin = [1, 4, 6, 4, 1];
                    for (int x = 0; x < w; x++)
                    {
                        float c = src[z * w + x], sum = 0, wsum = 0;
                        for (int dz = -2; dz <= 2; dz++)
                        {
                            int zz = Math.Clamp(z + dz, 0, hh - 1);
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                float v = src[zz * w + Math.Clamp(x + dx, 0, w - 1)], d = v - c;
                                float wgt = bin[dx + 2] * bin[dz + 2] * DetMath.ExpF(-d * d * inv2s2);
                                sum += wgt * v; wsum += wgt;
                            }
                        }
                        dst[z * w + x] = sum / wsum;
                    }
                });
            }
        });
        // cells: gentle (no edge steeper than the wall gradient, on the raw samples), then those reachable
        var gentle = new bool[n];
        double rise = WallGradient * Spacing / MissionWorld.HeightScale;
        Parallel.For(0, _h - 1, z =>
        {
            for (int x = 0; x < w - 1; x++)
            {
                int a = R(x, z), b = R(x + 1, z), c = R(x, z + 1), d = R(x + 1, z + 1);
                // the bilinear surface is steepest at a corner: there its gradient is the two edges meeting there
                static double G(int e1, int e2) => Math.Sqrt((double)e1 * e1 + (double)e2 * e2);
                double g = Math.Max(Math.Max(G(b - a, c - a), G(b - a, d - b)), Math.Max(G(d - c, c - a), G(d - c, d - b)));
                gentle[z * w + x] = g <= rise;
            }
        });
        _open = new bool[n];
        _rest = new bool[n];
        var seedList = seeds?.ToList();
        if (seedList is null || seedList.Count == 0)
            Array.Copy(gentle, _open, n);
        else
        {
            var open = _open;
            // a seed on a steep cell (a placement against a wall) starts the fill from the gentle cells about it; a link's end only from those
            // at about its height
            void Start(Vector2 s, float lo = float.NegativeInfinity, float hi = float.PositiveInfinity)
            {
                int cx = (int)Math.Floor(s.X) - _sx0, cz = (int)Math.Floor(s.Y) - _sz0;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = cx + dx, z = cz + dz;
                        if (x < 0 || z < 0 || x >= w - 1 || z >= hh - 1) continue;
                        int i = z * w + x;
                        if (gentle[i] && !open[i] && Near(i, lo, hi)) { open[i] = true; queue.Enqueue(i); }
                    }
            }
            bool Near(int i, float lo, float hi)
            {
                if (float.IsNegativeInfinity(lo)) return true;
                float m = (ht[i] + ht[i + 1] + ht[i + w] + ht[i + w + 1]) * 0.25f;
                return m >= lo && m <= hi;
            }
            bool Reached(Vector2 s, float lo, float hi)
            {
                int cx = (int)Math.Floor(s.X) - _sx0, cz = (int)Math.Floor(s.Y) - _sz0;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = cx + dx, z = cz + dz;
                        if (x >= 0 && z >= 0 && x < w - 1 && z < hh - 1 && open[z * w + x] && Near(z * w + x, lo, hi)) return true;
                    }
                return false;
            }
            void Fill()
            {
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue(), x = i % w, z = i / w;
                    // eight-connected: a car can slip through a corner between two walls
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, zz = z + dz;
                            if (xx < 0 || zz < 0 || xx >= w - 1 || zz >= hh - 1) continue;
                            int j = zz * w + xx;
                            if (gentle[j] && !open[j]) { open[j] = true; queue.Enqueue(j); }
                        }
                }
            }
            // with the outside ground, every gentle cell with a corner off the tiles is reachable: a car can drive in from there
            if (outside is not null)
                for (int z = 0; z < _h - 1; z++)
                    for (int x = 0; x < w - 1; x++)
                    {
                        int i = z * _w + x;
                        if (!gentle[i] || _open[i]) continue;
                        if (tiles.Sample(_sx0 + x, _sz0 + z) is null || tiles.Sample(_sx0 + x + 1, _sz0 + z) is null
                            || tiles.Sample(_sx0 + x, _sz0 + z + 1) is null || tiles.Sample(_sx0 + x + 1, _sz0 + z + 1) is null)
                        { _open[i] = true; queue.Enqueue(i); }
                    }
            foreach (var s in seedList) Start(s);
            Fill();
            // over a bridge or a ramp: a car that reaches the ground at one end reaches the ground at the other (a pillar's top that
            // only a bridge leads to), and so on from there
            if (links is { Count: > 0 })
            {
                var crossed = new bool[links.Count];
                for (bool more = true; more;)
                {
                    more = false;
                    for (int k = 0; k < links.Count; k++)
                    {
                        var (a, b) = links[k];
                        if (crossed[k] || !Reached(new(a.X, a.Z), a.Y - LinkDrop, a.Y + LinkRise) && !Reached(new(b.X, b.Z), b.Y - LinkDrop, b.Y + LinkRise)) continue;
                        crossed[k] = more = true;
                        Start(new(a.X, a.Z), a.Y - LinkDrop, a.Y + LinkRise); Start(new(b.X, b.Z), b.Y - LinkDrop, b.Y + LinkRise);
                    }
                    Fill();
                }
            }
            // gentle ground a car comes down onto: over steep cells that never rise more than DropRise from one to the next (off a drop, down a
            // step; not over a wall), and the gentle ground on from there. Held on the simulation's ground (softened, it stood over the cars
            // on it) and keeping the walls' feet beside it in place, but no wall leans back from it: a moat a car could only fall into
            // would cut the walls over it down to nothing
            var mean = new float[n];
            for (int z = 0; z < hh - 1; z++)
                for (int x = 0; x < w - 1; x++)
                    mean[z * w + x] = (float)((R(x, z) + R(x + 1, z) + R(x, z + 1) + R(x + 1, z + 1)) * 0.25 * MissionWorld.HeightScale);
            var rest = _rest;
            var fall = new bool[n];   // steep cells a car slides down
            var down = new Queue<int>();
            for (int i = 0; i < n; i++) if (open[i]) down.Enqueue(i);
            while (down.Count > 0)
            {
                int i = down.Dequeue(), x = i % w, z = i / w;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx, zz = z + dz;
                        if (xx < 0 || zz < 0 || xx >= w - 1 || zz >= hh - 1) continue;
                        int j = zz * w + xx;
                        if (open[j] || rest[j] || fall[j]) continue;
                        // gentle ground on from gentle ground at any height (driven on); otherwise only down
                        if (gentle[j] && rest[i]) { rest[j] = true; down.Enqueue(j); }
                        else if (mean[j] <= mean[i] + DropRise) { (gentle[j] ? rest : fall)[j] = true; down.Enqueue(j); }
                    }
            }
        }
        _pin = new bool[n];
        if (pins is not null) Pin(pins, gentle);
        // with the outside ground, a cell with a corner off the tiles is drawn on the simulation's ground, as a pinned one is: the map's
        // last cell falls to the outside ground's height there (the original's 0 round the map) as the cars meet it, however steep
        if (outside is not null)
            for (int z = 0; z < _h - 1; z++)
                for (int x = 0; x < w - 1; x++)
                    if (tiles.Sample(_sx0 + x, _sz0 + z) is null || tiles.Sample(_sx0 + x + 1, _sz0 + z) is null
                        || tiles.Sample(_sx0 + x, _sz0 + z + 1) is null || tiles.Sample(_sx0 + x + 1, _sz0 + z + 1) is null)
                        _pin[z * _w + x] = true;
        // the cars' ground: cells about the roads, the script's paths, the spawns and the drive-on structures' ends; with no seeds,
        // every drivable cell (a seedless surface cannot tell the roads)
        _near = new bool[n];
        _road = new bool[n];
        if (seedList is null || seedList.Count == 0) Array.Fill(_near, true);
        else
        {
            void Mark(Vector2 q)
            {
                int r = (int)Math.Ceiling(StrictReach);
                for (int z = (int)Math.Floor(q.Y - r) - _sz0; z <= (int)Math.Floor(q.Y + r) - _sz0; z++)
                    for (int x = (int)Math.Floor(q.X - r) - _sx0; x <= (int)Math.Floor(q.X + r) - _sx0; x++)
                    {
                        if (x < 0 || z < 0 || x >= _w - 1 || z >= _h - 1) continue;
                        // the cell's nearest point to q
                        float dx = Math.Clamp(q.X, _sx0 + x, _sx0 + x + 1) - q.X, dz = Math.Clamp(q.Y, _sz0 + z, _sz0 + z + 1) - q.Y;
                        if (dx * dx + dz * dz <= StrictReach * StrictReach) _near[z * _w + x] = true;
                    }
            }
            // given the roads and the spawns (the game's surface), only they and the placed objects (pins) are held: the script's paths
            // and the drive-on structures' ends are left to the free shaping (the structures' decks are pinned); else every seed, as
            // the cars' ground
            if (roads is null && spawns is null)
            {
                foreach (var q in seedList) Mark(q);
                if (links is not null) foreach (var (a, c) in links) { Mark(new(a.X, a.Z)); Mark(new(c.X, c.Z)); }
            }
            else if (spawns is not null) foreach (var q in spawns) Mark(q);
            // the roads: every cell the ribbon or RoadMargin beside it overlaps, held however steep (a road over a cell steeper than a car
            // climbs, down a ramp or along a ridge, is still where the cars drive: shaped as free ground, it stood metres off the
            // simulation's); and its shoulders (RoadShoulder)
            if (roads is not null)
                foreach (var rs in roads)
                {
                    float r = rs.Half + (float)RoadMargin;
                    var lo = DetMath.Min(rs.A, rs.B) - new Vector2(r + 1 + RoadShoulder);
                    var hi = DetMath.Max(rs.A, rs.B) + new Vector2(r + 1 + RoadShoulder);
                    var dir = rs.B - rs.A;
                    float dl = MathF.Sqrt(DetMath.Dot(dir, dir));
                    var across = dl > 0 ? new Vector2(-dir.Y / dl, dir.X / dl) : Vector2.Zero;
                    for (int z = Math.Max(0, (int)MathF.Floor(lo.Y) - _sz0); z <= Math.Min(_h - 2, (int)MathF.Floor(hi.Y) - _sz0); z++)
                        for (int x = Math.Max(0, (int)MathF.Floor(lo.X) - _sx0); x <= Math.Min(_w - 2, (int)MathF.Floor(hi.X) - _sx0); x++)
                        {
                            // the cell (a unit square) against the segment: its middle's distance less the square's half-diagonal
                            var c = new Vector2(_sx0 + x + 0.5f, _sz0 + z + 0.5f);
                            var ab = rs.B - rs.A;
                            float ab2 = DetMath.Dot(ab, ab);
                            float tu = ab2 > 0 ? DetMath.Dot(c - rs.A, ab) / ab2 : 0, t = Math.Clamp(tu, 0, 1);
                            var off = c - (rs.A + ab * t);
                            float dist = MathF.Sqrt(DetMath.Dot(off, off));
                            if (dist <= r + 0.7072f) _near[z * _w + x] = _road[z * _w + x] = true;
                            // a shoulder beside the span, not past its ends (a cliff the road ends at)
                            else if (dist <= r + 0.7072f + RoadShoulder && dl > 0 && tu * dl >= -0.7072f && tu * dl <= dl + 0.7072f
                                && !gentle[z * _w + x] && Level(x, z, across)) _road[z * _w + x] = true;
                        }
                }
        }
        _strict = new bool[n];
        _sd = new float[n];
        Strictness();
        // a steep cell no steeper across the road than a car climbs anywhere (the bilinear's gradient at each corner, on the raw
        // samples, along the road's normal)
        bool Level(int x, int z, Vector2 nrm)
        {
            int a = R(x, z), b = R(x + 1, z), c = R(x, z + 1), d = R(x + 1, z + 1);
            double nx = nrm.X, nz = nrm.Y;
            double A(int gx, int gz) => Math.Abs(gx * nx + gz * nz);
            return Math.Max(Math.Max(A(b - a, c - a), A(b - a, d - b)), Math.Max(A(d - c, c - a), A(d - c, d - b))) <= rise;
        }
        _anchor = new bool[n];
        _hold = new bool[n];
        for (int z = 0; z < _h - 1; z++)
            for (int x = 0; x < _w - 1; x++)
            {
                int i = z * _w + x;
                if (_open[i]) _openCount++;
                if (!_strict[i]) continue;
                _anchor[i] = _anchor[i + 1] = _anchor[i + _w] = _anchor[i + _w + 1] = true;
                _hold[i] = _hold[i + 1] = _hold[i + _w] = _hold[i + _w + 1] = true;
            }
        // the lean-back cone over the drivable ground: Dijkstra from every anchor, 16 neighbours
        _cone = new float[n];
        _coneBase = new float[n];
        Array.Fill(_cone, float.MaxValue);
        var pq = new PriorityQueue<int, float>();
        for (int i = 0; i < n; i++)
            if (_anchor[i]) { _cone[i] = _coneBase[i] = _ht[i]; pq.Enqueue(i, _ht[i]); }
        ReadOnlySpan<(int dx, int dz)> steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1),
            (2, 1), (2, -1), (-2, 1), (-2, -1), (1, 2), (1, -2), (-1, 2), (-1, -2)];
        var cost = new float[steps.Length];
        for (int k = 0; k < steps.Length; k++) cost[k] = (float)(LeanSlope * Spacing * Math.Sqrt(steps[k].dx * steps[k].dx + steps[k].dz * steps[k].dz));
        while (pq.TryDequeue(out int i, out float c))
        {
            if (c > _cone[i]) continue;
            int x = i % _w, z = i / _w;
            for (int k = 0; k < steps.Length; k++)
            {
                int xx = x + steps[k].dx, zz = z + steps[k].dz;
                if (xx < 0 || zz < 0 || xx >= _w || zz >= _h) continue;
                int j = zz * _w + xx;
                float nc = c + cost[k];
                if (nc < _cone[j]) { _cone[j] = nc; _coneBase[j] = _coneBase[i]; pq.Enqueue(j, nc); }
            }
        }
        var under = _under = new float[n];
        var anchor = _anchor;
        Parallel.For(0, _h, z =>
        {
            for (int x = 0; x < w; x++)
            {
                float hv = ht[z * w + x];
                for (int dz = -2; dz <= 2 && under[z * w + x] == 0; dz++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int xx = x + dx, zz = z + dz;
                        if (xx < 0 || zz < 0 || xx >= w || zz >= hh) continue;
                        int j = zz * w + xx;
                        if (anchor[j] && ht[j] > hv + Clear) { under[z * w + x] = 1; break; }
                    }
            }
        });
        LeanField(0, 0, w - 1, hh - 1);
        blur.Wait();
        faces.Wait();
    }

    // the isotropic blur's weights at 0..3 samples (a Gaussian, σ = 1.2 samples), fixed so every machine draws the same
    private static readonly float[] FaceKernel = [1f, 0.70664f, 0.24935f, 0.04394f];

    /// <summary>
    /// Makes <see cref="_fg"/>, <see cref="_flo"/> and <see cref="_fhi"/> over the samples x0..x1, z0..z1 (array coordinates, inclusive)
    /// from <see cref="_ht"/>.
    /// </summary>
    private void Faces(int x0, int z0, int x1, int z1)
    {
        int w = _w, hh = _h;
        // each 3×3's lowest and highest over the window the blur reads (three about it), along the rows then down the columns
        int ax0 = x0 - 3, az0 = z0 - 3, aw = x1 - x0 + 7, ah = z1 - z0 + 7;
        float Ht(int x, int z) => _ht[Math.Clamp(z, 0, hh - 1) * w + Math.Clamp(x, 0, w - 1)];
        var rlo = new float[aw * (ah + 2)];
        var rhi = new float[aw * (ah + 2)];
        Parallel.For(0, ah + 2, z =>
        {
            for (int x = 0; x < aw; x++)
            {
                float a = Ht(ax0 + x - 1, az0 + z - 1), b = Ht(ax0 + x, az0 + z - 1), c = Ht(ax0 + x + 1, az0 + z - 1);
                rlo[z * aw + x] = Math.Min(a, Math.Min(b, c));
                rhi[z * aw + x] = Math.Max(a, Math.Max(b, c));
            }
        });
        // a sample (array coordinates) of the window
        int W(int x, int z) => (Math.Clamp(z, az0, az0 + ah - 1) - az0 + 1) * aw + Math.Clamp(x, ax0, ax0 + aw - 1) - ax0;
        float Lo(int x, int z) { int i = W(x, z); return Math.Min(rlo[i - aw], Math.Min(rlo[i], rlo[i + aw])); }
        float Hi(int x, int z) { int i = W(x, z); return Math.Max(rhi[i - aw], Math.Max(rhi[i], rhi[i + aw])); }
        IsoBlur(Ht, _fg, x0, z0, x1, z1);
        IsoBlur(Lo, _flo, x0, z0, x1, z1);
        IsoBlur(Hi, _fhi, x0, z0, x1, z1);
    }

    /// <summary>Makes <see cref="_lean"/> over the samples x0..x1, z0..z1 (array coordinates, inclusive) from the cone.</summary>
    private void LeanField(int x0, int z0, int x1, int z1)
    {
        int w = _w, hh = _h;
        float k = (float)(LeanSlope * Spacing);
        float D(int x, int z)
        {
            int i = Math.Clamp(z, 0, hh - 1) * w + Math.Clamp(x, 0, w - 1);
            return _cone[i] == float.MaxValue ? 1e4f : Math.Min(1e4f, (_cone[i] - _coneBase[i]) / k);
        }
        // blurred twice (σ = 1.2 √2 samples): a stair a sample deep has to be smoothed out where the cone reaches a rim two or three
        // samples from the drivable ground's edge; the window first blurred over the three samples about it the second blur reads
        int bx0 = Math.Max(0, x0 - 3), bz0 = Math.Max(0, z0 - 3), bx1 = Math.Min(w - 1, x1 + 3), bz1 = Math.Min(hh - 1, z1 + 3);
        var once = new float[w * hh];
        IsoBlur(D, once, bx0, bz0, bx1, bz1);
        float Once(int x, int z) => once[Math.Clamp(z, bz0, bz1) * w + Math.Clamp(x, bx0, bx1)];
        IsoBlur(Once, _lean, x0, z0, x1, z1);
    }

    /// <summary>
    /// Writes the isotropic blur (<see cref="FaceKernel"/>, three samples each way, separable) of <paramref name="src"/> (read at any
    /// array coordinates: clamp it) into <paramref name="dst"/> over x0..x1, z0..z1.
    /// </summary>
    private void IsoBlur(Func<int, int, float> src, float[] dst, int x0, int z0, int x1, int z1)
    {
        const int R = 3;
        int w = _w;
        int ax0 = x0 - R, az0 = z0 - R, aw = x1 - x0 + 1 + 2 * R, ah = z1 - z0 + 1 + 2 * R;
        var a = new float[aw * ah];
        Parallel.For(0, ah, z => { for (int x = 0; x < aw; x++) a[z * aw + x] = src(ax0 + x, az0 + z); });
        float norm = FaceKernel[0] + 2 * (FaceKernel[1] + FaceKernel[2] + FaceKernel[3]);
        // along the rows, then down the columns
        var tmp = new float[(x1 - x0 + 1) * ah];
        int tw = x1 - x0 + 1;
        Parallel.For(0, ah, z =>
        {
            for (int x = 0; x < tw; x++)
            {
                int c = z * aw + x + R;
                float sum = a[c] * FaceKernel[0];
                for (int k = 1; k <= R; k++) sum += (a[c - k] + a[c + k]) * FaceKernel[k];
                tmp[z * tw + x] = sum / norm;
            }
        });
        Parallel.For(z0, z1 + 1, z =>
        {
            int zz = z - az0;
            for (int x = x0; x <= x1; x++)
            {
                int xx = x - x0;
                float sum = tmp[zz * tw + xx] * FaceKernel[0];
                for (int k = 1; k <= R; k++) sum += (tmp[(zz - k) * tw + xx] + tmp[(zz + k) * tw + xx]) * FaceKernel[k];
                dst[z * w + x] = sum / norm;
            }
        });
    }

    /// <summary>
    /// The blurred distance <paramref name="v"/> (samples) back as a distance: the blur of the distance from a straight edge,
    /// σφ(x/σ) + xΦ(x/σ), inverted (so a straight wall leans back as before, and a stepped one as the straight line through its steps).
    /// </summary>
    private static double Unblur(double v)
    {
        if (v >= UnblurMax) return v;   // the blur's correction has vanished
        double f = Math.Max(0, v) / UnblurMax * (UnblurTable.Length - 1);
        int i = Math.Min((int)f, UnblurTable.Length - 2);
        return UnblurTable[i] + (UnblurTable[i + 1] - UnblurTable[i]) * (f - i);
    }

    private const double LeanSigma = 1.2 * 1.4142135623730951;
    private const double UnblurMax = 6 * LeanSigma;
    private static readonly double[] UnblurTable = Enumerable.Range(0, 2049).Select(i => UnblurSolve(i * UnblurMax / 2048)).ToArray();

    private static double UnblurSolve(double v)
    {
        const double sigma = LeanSigma;
        double x = v - 0.4 * sigma;
        for (int it = 0; it < 8; it++)
        {
            double u = x / sigma, cdf = Phi(u);
            double f = sigma * DetMath.Exp(-0.5 * u * u) * 0.3989422804014327 + x * cdf - v;
            x = Math.Max(-4 * sigma, x - f / Math.Max(cdf, 1e-4));
        }
        return x;
    }

    /// <summary>The normal distribution's cumulative (Abramowitz-Stegun 7.1.26 erf, |error| &lt; 1.5e-7).</summary>
    private static double Phi(double u)
    {
        double z = Math.Abs(u) / Math.Sqrt(2), t = 1 / (1 + 0.3275911 * z);
        double erf = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * DetMath.Exp(-z * z);
        return u >= 0 ? 0.5 * (1 + erf) : 0.5 * (1 - erf);
    }

    /// <summary>
    /// Marks the cells each outline (grown by <see cref="PinMargin"/>) overlaps; an outline that stands on the ground only in places
    /// (<see cref="GroundBox.Bottom"/>: a bridge's deck) only the gentle ones whose highest corner is within <see cref="GroundFootprints.Reach"/>
    /// of its bottom (a deck's end on a pillar's top; not the cliff it passes, which still leans back).
    /// </summary>
    private void Pin(IReadOnlyList<GroundBox> pins, bool[] gentle)
    {
        float s = (float)Spacing;
        foreach (var b in pins)
        {
            float r = MathF.Sqrt(b.HalfU * b.HalfU + b.HalfV * b.HalfV) + PinMargin;
            int x0 = Math.Max(0, (int)MathF.Floor((b.Centre.X - r) / s) - _sx0), x1 = Math.Min(_w - 2, (int)MathF.Floor((b.Centre.X + r) / s) - _sx0);
            int z0 = Math.Max(0, (int)MathF.Floor((b.Centre.Y - r) / s) - _sz0), z1 = Math.Min(_h - 2, (int)MathF.Floor((b.Centre.Y + r) / s) - _sz0);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    int i = z * _w + x;
                    if (!float.IsNegativeInfinity(b.Bottom) && (!gentle[i]
                        || b.Bottom > Math.Max(Math.Max(_ht[i], _ht[i + 1]), Math.Max(_ht[i + _w], _ht[i + _w + 1])) + GroundFootprints.Reach)) continue;
                    var min = new Vector2((_sx0 + x) * s, (_sz0 + z) * s);
                    if (b.Overlaps(min, min + new Vector2(s), PinMargin)) _pin[i] = true;
                }
        }
    }

    /// <summary>
    /// The map editor's edit: the samples in the rectangle (global sample coordinates, inclusive) changed in <paramref name="tiles"/>;
    /// brings every array the drawn surface reads up to date for them and what they reach (the needle filter, the blur, the
    /// cells, the lean-back cone, the rims), in place. Reachability is not re-run (no seeds here): inside the edit a gentle cell
    /// is open (reached), so ground made level is drawn as drivable ground, a cliff raised as a cliff. Returns the rectangle of samples
    /// whose drawn points can have changed (the edit and eight samples about it).
    /// </summary>
    public (int X0, int Z0, int X1, int Z1) Refresh(TerrainTiles tiles, int sx0, int sz0, int sx1, int sz1)
    {
        Key = null;
        int w = _w, hh = _h;
        // the rectangle in array coordinates, clipped
        (int, int, int, int) Box(int pad) => (Math.Max(0, sx0 - _sx0 - pad), Math.Max(0, sz0 - _sz0 - pad), Math.Min(w - 1, sx1 - _sx0 + pad), Math.Min(hh - 1, sz1 - _sz0 + pad));
        var (ex0, ez0, ex1, ez1) = Box(0);
        if (ex1 < ex0 || ez1 < ez0) return (sx0 - 8, sz0 - 8, sx1 + 8, sz1 + 8);
        int Raw(int x, int z)
        {
            x = Math.Clamp(x, 0, w - 1); z = Math.Clamp(z, 0, hh - 1);
            if (tiles.Sample(_sx0 + x, _sz0 + z) is { } v) return v & MissionFile.HeightMask;
            return (int)Math.Round(_ht[z * w + x] / MissionWorld.HeightScale);   // an empty cell: the height it was drawn at
        }
        // the filtered heights: the needle filter reads one sample about
        var (a0, b0, a1, b1) = Box(1);
        for (int z = b0; z <= b1; z++)
            for (int x = a0; x <= a1; x++)
            {
                int hv = Raw(x, z), mx = int.MinValue, mn = int.MaxValue;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (dx != 0 || dz != 0) { int q = Raw(x + dx, z + dz); mx = Math.Max(mx, q); mn = Math.Min(mn, q); }
                int f = hv - mx > 150 ? mx : mn - hv > 150 ? mn : hv;
                _ht[z * w + x] = (float)(f * MissionWorld.HeightScale);
            }
        // the blur: two 5x5 passes, so the first over six samples about the filtered ones and the second over four
        var (c0, d0, c1, d1) = Box(5);
        var (t0, u0, t1, u1) = Box(7);
        int tw = t1 - t0 + 1;
        var tmp = new float[tw * (u1 - u0 + 1)];
        float inv2s2 = (float)(1 / (2 * StepKeep * StepKeep));
        float[] bin = [1, 4, 6, 4, 1];
        float Blur(Func<int, int, float> src, int x, int z)
        {
            float c = src(x, z), sum = 0, wsum = 0;
            for (int dz = -2; dz <= 2; dz++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    float v = src(x + dx, z + dz), d = v - c;
                    float wgt = bin[dx + 2] * bin[dz + 2] * DetMath.ExpF(-d * d * inv2s2);
                    sum += wgt * v; wsum += wgt;
                }
            return sum / wsum;
        }
        float Ht(int x, int z) => _ht[Math.Clamp(z, 0, hh - 1) * w + Math.Clamp(x, 0, w - 1)];
        Parallel.For(u0, u1 + 1, z => { for (int x = t0; x <= t1; x++) tmp[(z - u0) * tw + x - t0] = Blur(Ht, x, z); });
        float Tmp(int x, int z) => tmp[(Math.Clamp(z, u0, u1) - u0) * tw + Math.Clamp(x, t0, t1) - t0];
        Parallel.For(d0, d1 + 1, z => { for (int x = c0; x <= c1; x++) _hb[z * w + x] = Blur(Tmp, x, z); });
        // the cliff faces' fields: the 3×3 extremes reach one sample past the filtered heights, the blur three more
        var (f0, g0f, f1, g1f) = Box(5);
        Faces(f0, g0f, f1, g1f);
        // the cells: open where gentle (as in Surface's ctor, on the raw samples); a cell holds the four samples from its corner
        double rise = WallGradient * Spacing / MissionWorld.HeightScale;
        var (g0, h0, g1, h1) = Box(1);
        for (int z = Math.Max(0, h0 - 1); z <= Math.Min(hh - 2, h1); z++)
            for (int x = Math.Max(0, g0 - 1); x <= Math.Min(w - 2, g1); x++)
            {
                int a = Raw(x, z), b = Raw(x + 1, z), c = Raw(x, z + 1), d = Raw(x + 1, z + 1);
                static double G(int e1, int e2) => Math.Sqrt((double)e1 * e1 + (double)e2 * e2);
                double g = Math.Max(Math.Max(G(b - a, c - a), G(b - a, d - b)), Math.Max(G(d - c, c - a), G(d - c, d - b)));
                bool open = g <= rise, was = _open[z * w + x];
                if (open != was) { _open[z * w + x] = open; _openCount += open ? 1 : -1; }
                _rest[z * w + x] = false;
            }
        // the cells held on the simulation's ground and the bound's ease about them (the whole map's: two passes), then their corners
        Strictness();
        var (n0, m0, n1, m1) = Box(3);
        for (int z = m0; z <= m1; z++)
            for (int x = n0; x <= n1; x++)
            {
                bool an = false, ho = false;
                for (int dz = -1; dz <= 0; dz++)
                    for (int dx = -1; dx <= 0; dx++)
                    {
                        int cx = x + dx, cz = z + dz;
                        if (cx < 0 || cz < 0 || cx >= w - 1 || cz >= hh - 1) continue;
                        int c = cz * w + cx;
                        if (_strict[c]) an = ho = true;
                    }
                _anchor[z * w + x] = an && !FreeAll;
                _hold[z * w + x] = ho && !FreeAll;
            }
        // the lean-back cone, again over the edit and sixteen samples about it, from its anchors and the cone about it as it was
        var (k0, l0, k1, l1) = Box(16);
        var pq = new PriorityQueue<int, float>();
        for (int z = l0; z <= l1; z++)
            for (int x = k0; x <= k1; x++)
            {
                int i = z * w + x;
                bool rim = x == k0 && k0 > 0 || x == k1 && k1 < w - 1 || z == l0 && l0 > 0 || z == l1 && l1 < hh - 1;
                if (_anchor[i]) { _cone[i] = _coneBase[i] = _ht[i]; pq.Enqueue(i, _ht[i]); }
                else if (rim) pq.Enqueue(i, _cone[i]);
                else _cone[i] = float.MaxValue;
            }
        ReadOnlySpan<(int dx, int dz)> steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1),
            (2, 1), (2, -1), (-2, 1), (-2, -1), (1, 2), (1, -2), (-1, 2), (-1, -2)];
        var cost = new float[steps.Length];
        for (int k = 0; k < steps.Length; k++) cost[k] = (float)(LeanSlope * Spacing * Math.Sqrt(steps[k].dx * steps[k].dx + steps[k].dz * steps[k].dz));
        while (pq.TryDequeue(out int i, out float cv))
        {
            if (cv > _cone[i]) continue;
            int x = i % w, z = i / w;
            for (int k = 0; k < steps.Length; k++)
            {
                int xx = x + steps[k].dx, zz = z + steps[k].dz;
                if (xx < k0 || zz < l0 || xx > k1 || zz > l1) continue;
                int j = zz * w + xx;
                float nc = cv + cost[k];
                if (nc < _cone[j]) { _cone[j] = nc; _coneBase[j] = _coneBase[i]; pq.Enqueue(j, nc); }
            }
        }
        LeanField(k0, l0, k1, l1);
        // the rims kept: where drivable ground stands above within two samples
        var (r0, s0, r1, s1) = Box(5);
        for (int z = s0; z <= s1; z++)
            for (int x = r0; x <= r1; x++)
            {
                float hv = _ht[z * w + x];
                float u = 0;
                for (int dz = -2; dz <= 2 && u == 0; dz++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int xx = x + dx, zz = z + dz;
                        if (xx < 0 || zz < 0 || xx >= w || zz >= hh) continue;
                        int j = zz * w + xx;
                        if (_anchor[j] && _ht[j] > hv + Clear) { u = 1; break; }
                    }
                _under[z * w + x] = u;
            }
        return (sx0 - 8, sz0 - 8, sx1 + 8, sz1 + 8);
    }

    /// <summary>The lowest and highest the drawn surface can be over a square of samples (the sample heights, widened by the freedom).</summary>
    public (float Min, float Max) HeightRange(int sx, int sz, int size)
    {
        float mn = float.MaxValue, mx = float.MinValue;
        // the cliffs' faces (Soft) reach the samples four about
        for (int z = sz - 4; z <= sz + size + 4; z++)
            for (int x = sx - 4; x <= sx + size + 4; x++) { float v = H(x, z); mn = Math.Min(mn, v); mx = Math.Max(mx, v); }
        return (mn - 2 * (float)MaxFree, mx + 2 * (float)MaxFree);
    }

    private double Bilerp(float[] f, double fx, double fz)
    {
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        double tx = fx - ix, tz = fz - iz;
        double a = f[Idx(ix, iz)] + (f[Idx(ix + 1, iz)] - f[Idx(ix, iz)]) * tx;
        double b = f[Idx(ix, iz + 1)] + (f[Idx(ix + 1, iz + 1)] - f[Idx(ix, iz + 1)]) * tx;
        return a + (b - a) * tz;
    }

    /// <summary>
    /// Seeds for the reachability fill, in sample coordinates: where cars start (vehicle
    /// placements, spawn points), every road point and every point of the script's paths.
    /// Scenery is not a seed: cactus and rocks stand on mesa tops no car reaches.
    /// </summary>
    public static IEnumerable<Vector2> Seeds(MissionWorld w)
    {
        var k = (float)MissionWorld.SampleScale;
        foreach (var p in w.Placements)
            if (p.Object.ObjectType == 1) yield return new Vector2(p.Object.Position.X, p.Object.Position.Z) * k;
        foreach (var seg in w.Mission.RoadSegments())
            foreach (var r in seg.Points) yield return new Vector2(r.X, r.Z) * k;
        if (w.Mission.GetFsmTables()?.Paths is { } paths)
            foreach (var path in paths)
                foreach (var q in path.Points) yield return new Vector2(q.X, q.Z) * k;
    }

    /// <summary>
    /// The modern look's surface for a mission, made here (no bake cache): what the drawing makes of the same world (TerrainNode), a
    /// <see cref="BlockedSurface"/> for a map too big to hold at once. The simulation's smooth ground (<see cref="DrawnGround"/>) is
    /// built on it when the game gives none of its own.
    /// </summary>
    public static ITerrainSurface ForWorld(MissionWorld world) => ModernTerrain.Of(world, smooth: true).Surface();

    /// <summary>Where cars start (vehicle placements, spawn points), in sample coordinates.</summary>
    public static List<Vector2> Spawns(MissionWorld w)
    {
        var k = (float)MissionWorld.SampleScale;
        return w.Placements.Where(p => p.Object.ObjectType == 1).Select(p => new Vector2(p.Object.Position.X, p.Object.Position.Z) * k).ToList();
    }

    /// <summary>Every road of the mission as <see cref="RoadSpan"/>s (its points' edges from the file, metres to sample coordinates).</summary>
    public static List<RoadSpan> Roads(MissionWorld w)
    {
        var k = (float)MissionWorld.SampleScale;
        var o = new List<RoadSpan>();
        foreach (var seg in w.Mission.RoadSegments())
        {
            (Vector2 C, float Half) P(RoadPoint p)
            {
                var l = new Vector2(Bin.F32(p.Raw, 0), Bin.F32(p.Raw, 8)) * k;
                var r = new Vector2(Bin.F32(p.Raw, 12), Bin.F32(p.Raw, 20)) * k;
                var lr = l - r;
                float half = MathF.Sqrt(DetMath.Dot(lr, lr)) * 0.5f;
                return half is > 0.05f and < 40 ? ((l + r) * 0.5f, half) : (new Vector2(p.X, p.Z) * k, 2f);
            }
            for (int j = 0; j + 1 < seg.Points.Count; j++)
            {
                var (a, ha) = P(seg.Points[j]);
                var (b, hb) = P(seg.Points[j + 1]);
                o.Add(new RoadSpan(a, b, Math.Max(ha, hb)));
            }
            if (seg.Points.Count == 1) { var (a, ha) = P(seg.Points[0]); o.Add(new RoadSpan(a, a, ha)); }
        }
        return o;
    }

    /// <summary>
    /// <see cref="_strict"/> and <see cref="_sd"/> from the cells: held on the simulation's ground are the pinned cells, the cells under a
    /// road's ribbon, and the drivable (or come-down-onto) ones about the cars' ground; none with <see cref="FreeAll"/>.
    /// </summary>
    private void Strictness()
    {
        int w = _w, hh = _h, n = w * hh;
        for (int i = 0; i < n; i++) _strict[i] = !FreeAll && (_pin[i] || _road[i] || _near[i] && (_open[i] || _rest[i]));
        // near-flat cells (every edge's rise under FlatGradient): only those of the drivable ground are bound to the simulation's
        _flat ??= new bool[n];
        double rise = FlatGradient * Spacing;
        for (int z = 0; z < hh - 1; z++)
            for (int x = 0; x < w - 1; x++)
            {
                int i = z * w + x;
                float a = _ht[i], b = _ht[i + 1], c = _ht[i + w], d = _ht[i + w + 1];
                _flat[i] = Math.Abs(b - a) <= rise && Math.Abs(c - a) <= rise && Math.Abs(d - b) <= rise && Math.Abs(d - c) <= rise;
            }
        // the distance from a held cell's corners, samples (two chamfer passes), capped at GapEase
        const float Big = 1e4f;
        for (int i = 0; i < n; i++) _sd[i] = Big;
        for (int z = 0; z < hh - 1; z++)
            for (int x = 0; x < w - 1; x++)
                if (_strict[z * w + x]) _sd[z * w + x] = _sd[z * w + x + 1] = _sd[(z + 1) * w + x] = _sd[(z + 1) * w + x + 1] = 0;
        for (int z = 0; z < hh; z++)
            for (int x = 0; x < w; x++)
            {
                int i = z * w + x;
                float d = _sd[i];
                if (x > 0) d = Math.Min(d, _sd[i - 1] + 1);
                if (z > 0) d = Math.Min(d, _sd[i - w] + 1);
                if (x > 0 && z > 0) d = Math.Min(d, _sd[i - w - 1] + 1.4142f);
                if (x < w - 1 && z > 0) d = Math.Min(d, _sd[i - w + 1] + 1.4142f);
                _sd[i] = d;
            }
        for (int z = hh - 1; z >= 0; z--)
            for (int x = w - 1; x >= 0; x--)
            {
                int i = z * w + x;
                float d = _sd[i];
                if (x < w - 1) d = Math.Min(d, _sd[i + 1] + 1);
                if (z < hh - 1) d = Math.Min(d, _sd[i + w] + 1);
                if (x < w - 1 && z < hh - 1) d = Math.Min(d, _sd[i + w + 1] + 1.4142f);
                if (x > 0 && z < hh - 1) d = Math.Min(d, _sd[i + w - 1] + 1.4142f);
                _sd[i] = Math.Min(d, (float)GapEase);
            }
    }

    /// <summary>
    /// The drive-on links for the reachability fill (<see cref="MissionWorld.DriveOnLinks"/>: the two ends of every bridge and ramp), X and Z
    /// in sample coordinates, Y in metres.
    /// </summary>
    public static List<(Vector3 A, Vector3 B)> Links(MissionWorld w)
    {
        var k = (float)MissionWorld.SampleScale;
        static Vector3 S(Vector3 v, float k) => new(v.X * k, v.Y, v.Z * k);
        return w.DriveOnLinks().Select(l => (S(l.A, k), S(l.B, k))).ToList();
    }

    private int Idx(int sx, int sz) => Math.Clamp(sz - _sz0, 0, _h - 1) * _w + Math.Clamp(sx - _sx0, 0, _w - 1);
    private float H(int sx, int sz) => _ht[Idx(sx, sz)];

    /// <summary>Whether the cell with corner (sx, sz) is drivable ground a car can reach.</summary>
    public bool Open(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        if (x < 0 || z < 0 || x >= _w - 1 || z >= _h - 1) return false;
        return _open[z * _w + x];
    }

    /// <summary>Whether the cell with corner (sx, sz) is under a placed object's ground-standing part (or touches the ground outside the map).</summary>
    public bool Pinned(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && _pin[z * _w + x];
    }

    /// <summary>
    /// Whether the cell with corner (sx, sz) is drawn on the simulation's ground: open, under a placed object or a road's ribbon, or gentle
    /// ground a car comes down onto (which a wall leaning back from reached ground beside it may still cut, as it cut the wall: <see cref="Firm"/> is never cut).
    /// </summary>
    public bool Held(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        if (x < 0 || z < 0 || x >= _w - 1 || z >= _h - 1) return false;
        int i = z * _w + x;
        return _open[i] || _pin[i] || _rest[i] || _road[i];
    }

    /// <summary>
    /// Whether the cell with corner (sx, sz) is drawn on the simulation's ground whatever stands about it: open, under a placed object, or
    /// under a road's ribbon.
    /// </summary>
    public bool Firm(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        if (x < 0 || z < 0 || x >= _w - 1 || z >= _h - 1) return false;
        int i = z * _w + x;
        return _open[i] || _pin[i] || _road[i];
    }

    /// <summary>Whether the cell with corner (sx, sz) is under a road's ribbon (held on the simulation's ground however steep).</summary>
    public bool Road(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && _road[z * _w + x];
    }

    /// <summary>A needle-filtered sample's height, metres.</summary>
    public double Sample(int sx, int sz) => H(sx, sz);

    /// <summary>The bilinear surface on the (needle-filtered) samples, metres: the simulation's own on open cells.</summary>
    public double Bilinear(double fx, double fz)
    {
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        double tx = fx - ix, tz = fz - iz;
        double a = H(ix, iz) + (H(ix + 1, iz) - H(ix, iz)) * tx;
        double b = H(ix, iz + 1) + (H(ix + 1, iz + 1) - H(ix, iz + 1)) * tx;
        return a + (b - a) * tz;
    }

    private static double Slope(double a, double b) => a * b <= 0 ? 0 : 2 * a * b / (a + b);

    /// <summary>Monotone cubic Hermite (Fritsch–Butland slopes) through p0 at t = 0 and p1 at t = 1.</summary>
    private static double Pchip(double pm, double p0, double p1, double p2, double t)
    {
        double m0 = Slope(p0 - pm, p1 - p0), m1 = Slope(p1 - p0, p2 - p1);
        double t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * m0 + (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * m1;
    }

    private double Smooth(float[] f, double fx, double fz)
    {
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        double tx = fx - ix, tz = fz - iz;
        Span<double> row = stackalloc double[4];
        for (int k = 0; k < 4; k++)
        {
            int z = iz - 1 + k;
            row[k] = Pchip(f[Idx(ix - 1, z)], f[Idx(ix, z)], f[Idx(ix + 1, z)], f[Idx(ix + 2, z)], tx);
        }
        return Pchip(row[0], row[1], row[2], row[3], tz);
    }

    /// <summary>The smooth surface through the samples, metres (no tolerance applied).</summary>
    public double SmoothHeight(double fx, double fz) => Smooth(_ht, fx, fz);

    /// <summary>
    /// The smooth surface's normal over a broad span (game frame): its slope averaged over 20 m along each axis and 10 m
    /// across, for paved road, which the samples' own lumps (a few metres each) would otherwise shade as a bumpy track.
    /// </summary>
    public Vector3 BroadNormal(double fx, double fz)
    {
        const double d = 2;   // samples either side
        double gx = 0, gz = 0;
        for (int k = -1; k <= 1; k++)
        {
            gx += Smooth(_ht, fx + d, fz + k) - Smooth(_ht, fx - d, fz + k);
            gz += Smooth(_ht, fx + k, fz + d) - Smooth(_ht, fx + k, fz - d);
        }
        double scale = 1 / (3 * 2 * d * Spacing);
        return Vector3.Normalize(new Vector3((float)(-gx * scale), 1, (float)(-gz * scale)));
    }

    /// <summary>
    /// The drawn point for sample coordinates (fx, fz): the game-frame position in
    /// metres (X = 5 fx and Z = 5 fz but where relief moves it), and the height the
    /// shading normal is taken from (the smooth surface on drivable ground, where the
    /// drawn one is held to the simulation's creases; elsewhere the drawn one).
    /// </summary>
    public Vector3 Point(double fx, double fz, out double shadeY)
    {
        double b = Bilinear(fx, fz);
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        bool onX = fx == ix, onZ = fz == iz;
        double px = fx * Spacing, pz = fz * Spacing;
        // held: a cell on the cars' ground or a pinned one touches the point (firm: drivable or pinned, else ground a car only comes down
        // onto); drive: other drivable ground touches it, shaped as free ground within Gap of the simulation's
        bool firm = false, held = false, drive = false;
        for (int cz = onZ ? iz - 1 : iz; cz <= iz && !firm; cz++)
            for (int cx = onX ? ix - 1 : ix; cx <= ix && !firm; cx++)
            {
                bool strict = Strict(cx, cz);
                if (strict && Firm(cx, cz)) firm = held = true;
                else if (strict) held = true;
                else if (Held(cx, cz) && _flat![(cz - _sz0) * _w + cx - _sx0]) drive = true;
            }
        if (held)
        {
            double s = Smooth(_ht, fx, fz);
            double y0 = b + Tolerance * DetMath.Tanh((s - b) / Tolerance);
            // ground a car only comes down onto is cut where a wall leaning back from reached ground passes over it (a ledge in the
            // wall), as the wall's own points are; not where it meets drivable ground
            double yh = firm || drive ? y0 : Lean(y0, fx, fz, px, pz);
            shadeY = s + (yh - y0);
            return new Vector3((float)px, (float)yh, (float)pz);
        }
        // how far this point may move: grows with its height away from the gentle levels about it
        double near = double.MaxValue;
        for (int sz = iz - 1; sz <= iz + 2; sz++)
            for (int sx = ix - 1; sx <= ix + 2; sx++)
                if (_hold[Idx(sx, sz)] && Open2(sx, sz)) near = Math.Min(near, Math.Abs(b - H(sx, sz)));
        double allow = near == double.MaxValue ? MaxFree
            : FootRule ? Math.Min(MaxFree, Tolerance + Give * Math.Max(0, near - Clear))
            : Tolerance + (MaxFree - Tolerance) * SmoothStep(0, FootEase, Bilerp(_sd, fx, fz));
        // the softened surface, its cliffs' outlines made smooth in plan (Soft)
        double face = FaceWeight(fx, fz);
        double sb = Soft(fx, fz, face);
        // no further than the freedom, MaxFree at most: a wall or a tower thinner than the blur keeps its height (TallTerrainTests)
        double y = Lean(b + allow * DetMath.Tanh((sb - b) / allow), fx, fz, px, pz, b - allow);
        // the softened surface's normal (game frame), and how steep it is
        const double e = 0.25;
        double gx, gz;
        if (face > 0)
        {
            gx = (Soft(fx + e, fz, face) - sb) / (e * Spacing);
            gz = (Soft(fx, fz + e, face) - sb) / (e * Spacing);
        }
        else
        {
            gx = (Smooth(_hb, fx + e, fz) - Smooth(_hb, fx - e, fz)) / (2 * e * Spacing);
            gz = (Smooth(_hb, fx, fz + e) - Smooth(_hb, fx, fz - e)) / (2 * e * Spacing);
        }
        // normalised in scalars, the same on every processor (the simulation's smooth ground is built from these points)
        float nx = (float)-gx, nz = (float)-gz, nl = MathF.Sqrt(nx * nx + 1f + nz * nz);
        var nrm = new Vector3(nx / nl, 1 / nl, nz / nl);
        double grad = Math.Sqrt(gx * gx + gz * gz);
        double steep = SmoothStep(0.5, 2.0, grad);
        double r = steep * (1.6 * Noise.Fbm(px / 14, y / 10, pz / 14, 3)   // bulges and gullies
                          + 0.7 * Noise.Fbm(px / 9, y / 2.2, pz / 9, 2))    // ledges: flattened along the height
                 + (1 - steep) * 0.5 * Noise.Fbm(px / 11, y / 11, pz / 11, 2);
        r = allow * DetMath.Tanh(r / allow);
        // up along the normal as before; sideways by Side, smooth in plan
        var (hx, hz) = Side(fx, fz, px, pz, allow);
        var p = new Vector3((float)(px + hx), (float)(y + nrm.Y * r), (float)(pz + hz));
        if (drive && !FreeAll)
        {
            // drivable ground off the cars' ground: no further from the simulation's than the bound, which eases in from the held cells
            double g = Tolerance + (Gap - Tolerance) * SmoothStep(0, GapEase, Bilerp(_sd, fx, fz));
            double dy = p.Y - b, yb = b + g * DetMath.Tanh(dy / g);
            // but not a cliff's rim or foot: flat cells along a wall (the blurred 3x3 extremes RimMin and more apart) step with the
            // samples' outline, so they go free with the wall, as far as its freedom allows
            double rim = Rim(fx, fz);
            yb += (p.Y - yb) * rim;
            float k = Math.Abs(dy) > 1e-9 ? (float)((yb - b) / dy) : 1;
            p = new Vector3((float)px + (p.X - (float)px) * k, (float)yb, (float)pz + (p.Z - (float)pz) * k);
        }
        if (!FreeAll) p = NoTrough(p, b, fx, fz);
        shadeY = p.Y;
        return p;
    }

    /// <summary>The share of the relief free ground is moved sideways by (<see cref="Side"/>): no more, and no fold anywhere on the finest level.</summary>
    public const double SideShare = 0.7;
    /// <summary>
    /// The height of a wall (metres) from which free ground is moved sideways less (<see cref="Side"/>), by the square of this over it: a 40 m
    /// cliff keeps it all, a 120 m wall a seventh, a 300 m one a forty-fourth. A wall's height is read as its blurred 3×3 extremes apart
    /// (FaceSpan, high over the whole of a thin ridge's top too), or the blurred heights' slope over <see cref="SideRun"/>, whichever is more.
    /// </summary>
    public const double SideSpan = 45;
    /// <summary>The run (metres) the blurred heights (σ 6 m) rise a wall's height over at its steepest: their slope times this is the wall's height.</summary>
    public const double SideRun = 15;
    /// <summary>Beside held ground (which does not move) free ground moves sideways no more than this a metre from it (<see cref="Side"/>).</summary>
    public const double SideHeld = 0.4;

    /// <summary>
    /// How far free ground is moved sideways (game frame, metres): the relief's bulges and gullies read in plan alone, along the slope of the
    /// heights blurred isotropically (<see cref="_fg"/>), within the freedom. The relief was read at the point's height and pushed along the
    /// drawn face's own normal: on a face steeper than the 1.25 m grid resolves the heights a row apart differ by tens of metres, the
    /// noise read at them jumped from point to point, and the points zigzagged sideways across one another (folded triangles: 17 000 on a
    /// community map's 100-300 m walls, 4 000 on A01's cliffs), the 1997 look's light (all or nothing by the slope's sign on a
    /// face) a comb of stripes down every tall wall; the face's own normal also turns from up to out within a metre at a rim. Read in plan
    /// the move is smooth along a wall and across it: a share (<see cref="SideShare"/>) of the relief, less on walls far taller than a
    /// cliff (<see cref="SideSpan"/>, so a tall face's light does not swing with every gully) and next to held ground (<see cref="SideHeld"/>).
    /// </summary>
    private (double X, double Z) Side(double fx, double fz, double px, double pz, double allow)
    {
        const double e = 0.5;
        double bx = (Smooth(_fg, fx + e, fz) - Smooth(_fg, fx - e, fz)) / (2 * e * Spacing);
        double bz = (Smooth(_fg, fx, fz + e) - Smooth(_fg, fx, fz - e)) / (2 * e * Spacing);
        double g2 = bx * bx + bz * bz, g = Math.Sqrt(g2);
        double steep = SmoothStep(0.5, 2.0, g);
        double r = steep * (1.6 * Noise.Fbm(px / 14, 0.37, pz / 14, 3) + 0.7 * Noise.Fbm(px / 9, 0.61, pz / 9, 2))
                 + (1 - steep) * 0.5 * Noise.Fbm(px / 11, 0.83, pz / 11, 2);
        r = allow * DetMath.Tanh(r / allow) * SideShare;
        double span = FaceSpan(fx, fz);
        double h = Math.Max(span, g * SideRun);
        if (h > SideSpan) r *= SideSpan * SideSpan / (h * h);
        // and beside held ground (which does not move) no more than SideHeld a metre from it
        double cap = SideHeld * Bilerp(_sd, fx, fz) * Spacing;
        if (cap < 1e-6) return (0, 0);
        r = cap * DetMath.Tanh(r / cap);
        // along the blurred surface's normal, its horizontal part
        double k = -r / Math.Sqrt(1 + g2);
        return (bx * k, bz * k);
    }

    /// <summary>
    /// How deep free ground beside the held ground may sink below the simulation's, metres per metre from the held cells' edge
    /// (<see cref="NoTrough"/>): 0.75 m at the edge of the ease (<see cref="GapEase"/>), where the free ground takes over.
    /// </summary>
    public const double DigSlope = 0.05;

    /// <summary>
    /// Beside the held ground (a road's ribbon, an object, a spawn) free ground in the low part of its surroundings (a gully's floor, a
    /// wall's foot) may sink below the simulation's ground only by <see cref="DigSlope"/> a metre from the held cells' edge: the softened
    /// wall foot and the relief deepened the gullies beside M13's canyon roads by up to 7 m a few metres from the road's edge, a ditch
    /// the simulation does not have. A rim beside a road (its upper part) still rounds off freely.
    /// </summary>
    private Vector3 NoTrough(Vector3 p, double b, double fx, double fz)
    {
        double sd = Bilerp(_sd, fx, fz);
        if (sd >= GapEase) return p;
        double floor = b - Tolerance - DigSlope * sd * Spacing;
        if (p.Y >= floor + 0.5) return p;
        // only in the low part of the ground about it (a gully's floor, a wall's foot): a rim beside the road still rounds off down
        double lo = Smooth(_flo, fx, fz), hi = Smooth(_fhi, fx, fz);
        double w = hi - lo < 1e-3 ? 1 : 1 - SmoothStep(0.3, 0.6, (b - lo) / (hi - lo));
        if (w <= 0) return p;
        float y = (float)-SoftMin(-p.Y, -floor, 0.5);
        return new Vector3(p.X, p.Y + (y - p.Y) * (float)w, p.Z);
    }

    /// <summary>How much the point is on a cliff's rim or foot (0..1, <see cref="RimMin"/>): drivable ground's bound released so much there.</summary>
    public double Rim(double fx, double fz)
    {
        double lo = Smooth(_flo, fx, fz), hi = Smooth(_fhi, fx, fz);
        if (hi - lo <= RimMin) return 0;
        return SmoothStep(RimMin, RimFull, hi - lo);
    }

    /// <summary>Whether the cell with corner (sx, sz) is near-flat (<see cref="FlatGradient"/>).</summary>
    public bool Flat(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && _flat![z * _w + x];
    }

    /// <summary>Whether the cell with corner (sx, sz) is held on the simulation's ground (on the cars' ground or pinned).</summary>
    public bool Strict(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && _strict[z * _w + x];
    }

    /// <summary>A cliff's height range about a point (the blurred 3×3 extremes), metres, from which on it counts as one (FaceWeight).</summary>
    public const double FaceMin = 4, FaceFull = 12;
    /// <summary>How much steeper than the blurred heights a cliff's face is drawn (its middle half of the rise over this share of the blur's).</summary>
    public const double FaceSharp = 3;

    private double FaceSpan(double fx, double fz) => Smooth(_fhi, fx, fz) - Smooth(_flo, fx, fz);

    /// <summary>How much of a cliff stands about the point: 0 on ground whose blurred 3×3 extremes are within FaceMin, 1 from FaceFull.</summary>
    private double FaceWeight(double fx, double fz)
    {
        // the cubic stays within its 4×4 samples' range: none of them a cliff, nothing to read
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        bool any = false;
        for (int z = iz - 1; z <= iz + 2 && !any; z++)
            for (int x = ix - 1; x <= ix + 2; x++)
            {
                int i = Idx(x, z);
                if (_fhi[i] - _flo[i] > FaceMin) { any = true; break; }
            }
        return any ? SmoothStep(FaceMin, FaceFull, FaceSpan(fx, fz)) : 0;
    }

    /// <summary>
    /// The softened surface free ground is drawn toward: the edge-preserving blur's, but on a cliff (<paramref name="face"/> &gt; 0) one
    /// whose outline is smooth in plan. The bilateral blur keeps a cliff's face where the samples put it, stepping a sample at a time
    /// along a wall that runs at a slant or a curve (one sample a row, or two), and the face drawn from it was a row of facets, each
    /// pushed out along its own step by the relief. Here the face stands where the heights blurred isotropically (σ 1.2 samples) cross
    /// the middle of their blurred 3×3 extremes, a line with no steps, and rises over about a sample there.
    /// </summary>
    private double Soft(double fx, double fz, double face)
    {
        double sb = Smooth(_hb, fx, fz);
        if (face <= 0) return sb;
        double lo = Smooth(_flo, fx, fz), hi = Smooth(_fhi, fx, fz), g = Smooth(_fg, fx, fz);
        double range = Math.Max(hi - lo, 1e-3);
        double f;
        switch (Cliff)
        {
            case CliffMethod.Aniso:
            {
                // the heights averaged along the cliff (across the blurred heights' gradient), never across it: the steps melt along the
                // outline, the drop keeps its width
                const double e = 0.5;
                double gx = Smooth(_fg, fx + e, fz) - Smooth(_fg, fx - e, fz), gz = Smooth(_fg, fx, fz + e) - Smooth(_fg, fx, fz - e);
                double len = Math.Sqrt(gx * gx + gz * gz);
                if (len < 1e-9) { f = Smooth(_ht, fx, fz); break; }
                double tx = -gz / len, tz = gx / len, sum = 0, wsum = 0;
                for (int k = -AnisoTaps; k <= AnisoTaps; k++)
                {
                    double d = k * AnisoReach / AnisoTaps, w = DetMath.Exp(-0.5 * d * d / (AnisoSigma * AnisoSigma));
                    sum += w * Smooth(_ht, fx + tx * d, fz + tz * d); wsum += w;
                }
                f = sum / wsum;
                break;
            }
            case CliffMethod.Profile:
            {
                // the signed distance (samples) to the outline, where the blurred heights cross the middle of their blurred extremes, to
                // first order; the drop rebuilt over ProfileWidth either side of it
                const double e = 0.25;
                double gx = (Smooth(_fg, fx + e, fz) - Smooth(_fg, fx - e, fz)) / (2 * e), gz = (Smooth(_fg, fx, fz + e) - Smooth(_fg, fx, fz - e)) / (2 * e);
                double sd = (g - (lo + hi) * 0.5) / Math.Max(Math.Sqrt(gx * gx + gz * gz), 1e-3);
                f = lo + range * SmoothStep(-ProfileWidth, ProfileWidth, sd);
                break;
            }
            default:
            {
                // the drop over the middle third of the blurred heights' range: rounded over at the rim as a smoothstep, but leaving the
                // floor at a crease (slope 1 at u = 0 where the smoothstep has 0), so the wall's foot is sharp and the floor at it stays
                // level; half way at the middle, as the smoothstep, so the face's line in plan is the same
                double u = Math.Clamp(((g - lo) / range - (0.5 - 0.5 / FaceSharp)) * FaceSharp, 0, 1);
                f = lo + range * (u * (1 + u * (-1 + u * (3 - 2 * u))));
                break;
            }
        }
        return sb + face * (f - sb);
    }

    /// <summary>How a free cliff's face is drawn toward a line with no steps (I76_TERRAIN_CLIFF=current|aniso|profile).</summary>
    public enum CliffMethod { Current, Aniso, Profile }

    /// <summary>The method a surface draws its free cliffs with: I76_TERRAIN_CLIFF, else <see cref="CliffMethod.Current"/>.</summary>
    public static readonly CliffMethod DefaultCliff = Environment.GetEnvironmentVariable("I76_TERRAIN_CLIFF")?.ToLowerInvariant() switch
    {
        "aniso" => CliffMethod.Aniso,
        "profile" => CliffMethod.Profile,
        _ => CliffMethod.Current,
    };

    /// <summary>This surface's cliff method (tests set it).</summary>
    public CliffMethod Cliff { get; init; } = DefaultCliff;

    /// <summary>Aniso: the samples either side (along the cliff) its average reads, how far they reach and their Gaussian's σ, samples.</summary>
    private const int AnisoTaps = 4;
    private const double AnisoReach = 2.0, AnisoSigma = 1.0;
    /// <summary>Profile: the drop's half width, samples (1.25 m: the finest level's spacing).</summary>
    public const double ProfileWidth = 0.25;

    /// <summary>
    /// Leans a point back under ground no car reaches: no higher than the cone over the drivable ground at the foot, wandering by a few
    /// metres once well above it; unchanged where drivable ground stands above it (a rim a car drives up to).
    /// </summary>
    private double Lean(double y, double fx, double fz, double px, double pz, double least = double.NegativeInfinity)
    {
        if (!LeanBack) return y;
        double lean = 1 - Bilerp(_under, fx, fz);
        if (lean > 0)
        {
            // the cone's distance from the drivable ground read smooth in plan: the samples' own (16 neighbours, interpolated between
            // them) stepped with the ground's outline, a wall a sample at a time along its length
            double bse = Bilerp(_coneBase, fx, fz);
            double cone = bse + LeanSlope * Spacing * Math.Max(0, Unblur(Smooth(_lean, fx, fz)));
            if (cone < y + 10)
            {
                cone += 4 * SmoothStep(2, 12, cone - bse) * (0.6 + Noise.Fbm(px / 26, 0.5, pz / 26, 3));
                y += (SoftMin(y, cone, 1.5) - y) * lean;
                // but no lower than its freedom (least): the cone rises 20 m a sample, so a wall taller than that over too little
                // ground behind it (a custom map's 100-400 m wall, a narrow tower, a map's boundary wall seen from outside) lost its
                // top; it now stands as tall as the simulation's, its rim rounded by at most the freedom
                if (y < least + 1.5) y = -SoftMin(-y, -least, 1.5);
            }
        }
        return y;
    }

    // an anchor sample still in range (not a clamped edge repeat)
    private bool Open2(int sx, int sz) => sx >= _sx0 && sz >= _sz0 && sx < _sx0 + _w && sz < _sz0 + _h;

    /// <summary>min(a, b), rounded over a band k wide.</summary>
    private static double SoftMin(double a, double b, double k)
    {
        double h = Math.Clamp(0.5 + 0.5 * (b - a) / k, 0, 1);
        return b + (a - b) * h - k * h * (1 - h);
    }

    private static double SmoothStep(double a, double b, double x)
    {
        double t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Gradient noise in 3D (Perlin's improved noise on a hashed lattice), about −1..1.</summary>
    public static class Noise
    {
        private static int Hash(int x, int y, int z)
        {
            unchecked
            {
                uint h = (uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ (uint)z * 0xcb1ab31fu;
                h ^= h >> 15; h *= 0x2c1b3c6du; h ^= h >> 12; h *= 0x297a2d39u; h ^= h >> 15;
                return (int)(h & 15);
            }
        }

        private static double Grad(int h, double x, double y, double z) => (h & 15) switch
        {
            0 => x + y, 1 => -x + y, 2 => x - y, 3 => -x - y,
            4 => x + z, 5 => -x + z, 6 => x - z, 7 => -x - z,
            8 => y + z, 9 => -y + z, 10 => y - z, 11 => -y - z,
            12 => x + y, 13 => -x + y, 14 => -y + z, _ => -y - z,
        };

        private static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);

        public static double Perlin(double x, double y, double z)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            double fx = x - ix, fy = y - iy, fz = z - iz;
            double u = Fade(fx), v = Fade(fy), w = Fade(fz);
            double L(double a, double b, double t) => a + (b - a) * t;
            double G(int dx, int dy, int dz) => Grad(Hash(ix + dx, iy + dy, iz + dz), fx - dx, fy - dy, fz - dz);
            return L(L(L(G(0, 0, 0), G(1, 0, 0), u), L(G(0, 1, 0), G(1, 1, 0), u), v),
                     L(L(G(0, 0, 1), G(1, 0, 1), u), L(G(0, 1, 1), G(1, 1, 1), u), v), w);
        }

        public static double Fbm(double x, double y, double z, int octaves)
        {
            double s = 0, a = 1, norm = 0;
            for (int i = 0; i < octaves; i++)
            {
                s += a * Perlin(x + i * 17.3, y + i * 5.1, z + i * 31.7);
                norm += a; a *= 0.5; x *= 2; y *= 2; z *= 2;
            }
            return s / norm * 1.6;
        }
    }
}
