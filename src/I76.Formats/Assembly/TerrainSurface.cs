using System.Numerics;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// The modern look's smoothed terrain shape, drawn with Smooth Terrain on (<see cref="ModernTerrain"/>; off draws
/// <see cref="ClassicTerrainSurface"/>); the cars then drive on it (<see cref="DrawnGround"/>), else the simulation keeps the
/// original's bilinear heightfield. Its I76_TERRAIN_* development switches are its own. A pure function of a point
/// in sample coordinates, so any grid drawn from it (any chunk, any level of
/// detail) meets its neighbours exactly. No point moves in plan.
///
/// <list type="bullet">
/// <item>Walls, banks and steps are the original's ground with its contour lines straightened (<see cref="Flow"/>): each point takes
/// the weighted median of the original's heights along the line through it that follows the way the ground's steep bands run, read
/// over a couple of samples about it (<see cref="Lie"/>), so a cliff or a bank the samples step a sample at a time at a slant or round
/// a curve runs straight or round, not as a sawtooth. A median only reorders heights: a wall keeps its two levels and its face its
/// steepness, a plateau its height; a straight wall, a lane, a tower or a pit keeps its shape, and a corner where two walls meet (no one
/// way to follow) its own.</item>
/// <item>Smooth flanks (ground that bends little, <see cref="KinkLo"/>) are the samples' B-spline within <see cref="SmoothGap"/> of
/// their bilinear surface; gentle ground (cells nowhere steeper than <see cref="WallGradient"/>) is pulled toward the monotone cubic
/// through the samples with a fractal relief, within <see cref="Gap"/> and on ground nearly as steep as a car climbs no further off
/// than keeps it climbable (<see cref="GradeRoom"/>); where a car drives (<see cref="Held"/>) with no relief, and where it bends
/// little left the B-spline (a car rode the relief's bumps and the cubic's terraces on the samples' 10 cm steps).</item>
/// <item>What cars touch (the road ribbons, however steep, gentle ground about the spawns, the cells under a placed object's
/// ground-standing parts, <see cref="GroundFootprints"/>) is the cubic within <see cref="Tolerance"/> of the original's bilinear,
/// eased into the rest over <see cref="HoldEase"/> in plan.</item>
/// <item>Where the straightening would still let a car reach ground it cannot on the original's, or keep it from ground it can
/// (<see cref="GroundReach"/>: a path along a rim only the samples' steps make wide enough, a bank only their steps make too steep to
/// climb at a slant), the ground about that way in is the original's (<see cref="Repair"/>).</item>
/// </list>
/// </summary>
public sealed class TerrainSurface : IMapSurface
{
    /// <summary>The most the drawn ground may stand off the simulation's on held ground, metres.</summary>
    public const double Tolerance = 0.04;

    /// <summary>
    /// I76_TERRAIN_FREE=1 (a dev hook, for A/B): nothing is held on the simulation's ground (the roads, spawns and placed objects too are
    /// shaped as the rest of the ground). Rendering only; the simulation's ground and the 1997 look are unchanged.
    /// </summary>
    public static readonly bool FreeAll = Environment.GetEnvironmentVariable("I76_TERRAIN_FREE") == "1";

    /// <summary>A stretch of road between two of its points: their middles (sample coordinates) and its half width (samples).</summary>
    public readonly record struct RoadSpan(Vector2 A, Vector2 B, float Half);

    /// <summary>Samples beyond a road's ribbon within which the ground is held with it (a finest-level quad and a bit: the triangles under the ribbon's edge).</summary>
    public const float RoadMargin = 0.3f;

    /// <summary>
    /// How far gentle ground may stand off the simulation's (metres): the smooth surface and its relief, held within this. The held
    /// ground (roads, spawns, placed objects) stays within <see cref="Tolerance"/>. I76_TERRAIN_GAP=m sets it.
    /// </summary>
    public static readonly double Gap = double.TryParse(Environment.GetEnvironmentVariable("I76_TERRAIN_GAP"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out double gapEnv) ? Math.Max(Tolerance, gapEnv) : DefaultGap;
    public const double DefaultGap = 0.35;
    /// <summary>Gentle ground within this many samples of a spawn point (of any seed, on a surface given only seeds) is held on the simulation's ground.</summary>
    public const double StrictReach = 2.5;
    /// <summary>Samples in plan over which held ground eases into the rest.</summary>
    public const double HoldEase = 1.5;
    /// <summary>
    /// A cell steeper than this anywhere (rise per unit run, 36°) is no ground a car
    /// reaches. Measured in the simulation (a Piranha on a plane, full throttle): it
    /// climbs 30° from a standing start and with a run-up, stalls on 33–35°, and from
    /// 40° up the corner sweep throws it back off the slope like a wall, at any speed.
    /// </summary>
    public const double WallGradient = 0.73;
    public const double Spacing = 5.0;
    /// <summary>
    /// Gentle ground the fill does not drive to is reached when a car comes down onto it from ground it reaches,
    /// over steep cells each no more than this many metres above the one before (the cell's mean height): off a drop, down a step.
    /// </summary>
    public const float DropRise = 1f;
    /// <summary>A drive-on structure's end links the gentle ground about it whose mean height is at most this far under the structure's top there (a deck's thickness), metres...</summary>
    public const float LinkDrop = 4f;
    /// <summary>... or this far over it.</summary>
    public const float LinkRise = 2f;
    /// <summary>A cell is pinned when a placed object's outline grown by this much (metres) overlaps it.</summary>
    public const float PinMargin = 1f;

    /// <summary>
    /// Gentle ground may stand off the simulation's by no more than this times how much gentler than <see cref="WallGradient"/> its
    /// steepest cell about the point is (metres per unit of rise per run): two points 1.25 m apart, each off by that much the other
    /// way, make a quad of the finest level as steep as a car climbs at worst. The cubic is steeper than the samples' bilinear surface
    /// at a ramp's middle (half as steep again where it runs between level ground), and a ramp a car just climbs on the samples (a
    /// map's 3.6 m step between two tiles, M13's) stood as a wall.
    /// </summary>
    public const double GradeRoom = 1.25 / (2 * 1.4142135623730951);

    /// <summary>
    /// The scale (samples, a Gaussian's σ) over which the ground's lie is read (<see cref="Flow"/>): a slanted wall's steps (a sample
    /// across every one, two or three along) average out to its own way.
    /// </summary>
    public const double FlowScale = 2;
    /// <summary>How far (samples) the line a point's median is taken along runs either way, where the ground's lie is one way (<see cref="Flow"/>).</summary>
    public const double FlowReach = 6;
    /// <summary>Points read along each half of the line.</summary>
    public const int FlowSteps = 24;
    /// <summary>The scale (samples, a Gaussian's σ) the cells' steepness is blurred over before its slope is read (<see cref="Lie"/>): a staircase's steps blur into its line.</summary>
    public const double BandScale = 1;
    /// <summary>
    /// How sharply the ground bends (metres: a sample's largest second difference, blurred over <see cref="KinkScale"/> samples) from
    /// which it is a wall, a bank or a step and straightened (<see cref="Flow"/>), fully from the second; under the first a smooth flank,
    /// drawn as the B-spline on the samples (<see cref="SmoothGap"/>), whose slope runs smooth across the cells where a car's climb ends.
    /// A wall's rim and foot bend by its height; a mountain's flank by a few tenths of a metre a sample.
    /// </summary>
    public const double KinkLo = 0.8, KinkHi = 1.6, KinkScale = 1;
    /// <summary>The most a smooth flank stands off the samples' bilinear surface, metres.</summary>
    public const double SmoothGap = 0.5;
    /// <summary>
    /// The bend (as <see cref="KinkLo"/>) over which the line's heights are read on the triangles (<see cref="Triangles"/>) rather than
    /// the bilinear surface: from the first to the second in, from the third to the fourth out again (a wall tens of metres high is
    /// too steep to climb either way).
    /// </summary>
    public const double TriLo = 0.6, TriHi = 1.2, TriTop = 6, TriOff = 9;
    /// <summary>
    /// A cell's slope (rise per run, at its middle) from which it counts as part of a steep band (<see cref="Lie"/>), fully from the
    /// second: a wall reads as one band whatever its height, and a step across a slope as the step.
    /// </summary>
    public const double BandLo = 0.35, BandHi = 0.75;
    /// <summary>
    /// Samples about a cell steeper than a car climbs within which straightening moves gentle ground as it puts a wall's rim and foot
    /// (filling the samples' steps there); further out gentle ground stays within <see cref="Gap"/> of the simulation's.
    /// </summary>
    public const int NearWall = 2;

    /// <summary>
    /// A ramp's lip (<see cref="Lips"/>): a sample where the ground's slope along one of the grid's eight ways turns down by this many
    /// degrees or more from the cell before it to the cell after it (the smooth surfaces round it: a car took off lower and flatter, or
    /// rolled over it): a 20° ramp ending in a metre's drop over the next sample turns 31°, and half the stock maps' natural crests that
    /// turn 20° or more turn under 33° (`i76 terrainjumps`), so a gentle hill's crest stays smooth ...
    /// </summary>
    public const double LipKink = 30;
    /// <summary>... the ground rising to it by this many degrees or more over the cell before it (a ramp's, not a plateau's rim, which
    /// straightening moves to its line) ...</summary>
    public const double LipRise = 5;
    /// <summary>... and falling this many metres or more to the next sample on (a car at speed flies off it, as <see cref="TerrainJumps"/> reads a lip),
    /// but no more than <see cref="TerrainJumps.RampDrop"/> unless the ground rises to it over the sample before too (a ramp to a cliff, not a sample's
    /// bump on a cliff's rim: the samples' teeth along a slanted cliff, which straightening puts on the cliff's line).</summary>
    public const double LipDrop = 1;
    private static readonly double LipRiseSlope = DetMath.Tan(LipRise * Math.PI / 180);

    private readonly int _sx0, _sz0, _w, _h;
    private readonly float[] _ht;    // filtered heights, metres
    private readonly bool[] _open;   // per cell (indexed like samples; the last row and column unused)
    private readonly bool[] _pin;    // per cell: under a placed object (or touching the ground outside the map)
    private readonly bool[] _rest;   // per cell: gentle ground a car does not drive to but comes down onto
    // per sample: how much the ground is the original's (the bilinear surface) about where straightening it would change what a car
    // reaches (Repair)
    private readonly float[] _keep;
    // per sample: how much the ground is held on the simulation's as a ramp's lip (Lips, and JumpRepair where a jump still changed)
    private readonly float[] _lip;
    // derived (Lips): per sample, a lip on slanted ground Lips holds (a kicker's, or a straight run's): the jump repair holds the jumps about it too (Along)
    private readonly bool[] _kick;
    private readonly float[] _holds; // capsules held on the simulation's ground: A.x, A.z, B.x, B.z, radius, gentle-only (1) per capsule (samples)
    // derived from _ht (not cached: made again from it): per cell, gentle (no steeper than WallGradient anywhere) and its steepest
    // gradient (rise per run); per sample, how far gentle ground may stand off the simulation's (GradeRoom, Gap)
    private readonly bool[] _gentle;
    private readonly float[] _grade;
    private readonly float[] _room;
    // derived: per sample, 1 where none of its cells is ground a car drives on or comes down onto, or pinned (Held), else 0: the relief's
    // weight (the cars meet the smooth surface and the surface table's bump, not a geometric relief)
    private readonly float[] _wild;
    // derived: per sample, 1 where a cell steeper than WallGradient lies within NearWall samples (its cells x - NearWall .. x + NearWall - 1), else 0
    private readonly float[] _near;
    // derived: per cell, the ground's lie: the structure tensor's xx, xz and zz blurred over FlowScale, then over SmallScale (Flow), six
    // floats a cell side by side (Way reads all six of four cells)
    private readonly float[] _lie;
    private const int LieStride = 6;
    /// <summary>
    /// Where the lie read over <see cref="FlowScale"/> runs several ways (a mesa, a tower or a pit a few samples across: coherence
    /// under 0.8, fully under 0.4), the way is read over this many samples instead, and the line runs <see cref="SmallReach"/> each way:
    /// a small round mesa's outline follows its curve rather than the samples' octagon.
    /// </summary>
    public const double SmallScale = 1, SmallReach = 3;
    // derived from _ht: per sample, how sharply the ground bends about it (Kinks)
    private readonly float[] _kink;
    // derived from _pin: per sample, how far (samples) from a pinned cell's corner, up to HoldEase + 1
    private readonly float[] _pd;
    // derived from _holds: the capsules about each bucket of HoldBucket × HoldBucket samples
    private const int HoldBucket = 8;
    private readonly int _bw, _bh;
    private readonly int[][] _bucket;
    private int _openCount;

    public int OpenCells => _openCount;

    /// <summary>
    /// Names this surface's arrays (<see cref="CacheKey"/>) while they are as built, so what is made from it can be kept for the same surface made
    /// again; cleared when the surface is edited (<see cref="Refresh"/>).
    /// </summary>
    public string? Key { get; set; }

    /// <summary>Changes with anything that changes the surface's arrays: cached surfaces (<see cref="CacheKey"/>) are keyed by it.</summary>
    public const int Version = 15;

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
        if (!RepairOn) k.Add("norepair");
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
        return [new(0, 0, B(head)), new(1, 0, B(_ht)), new(2, 0, B(_open)), new(3, 0, B(_pin)), new(4, 0, B(_rest)), new(5, 0, B(_holds)), new(6, 0, B(_keep)), new(7, 0, B(_lip))];
    }

    /// <summary>A surface from <see cref="ToBlobs"/>' blobs, or null if they do not fit together.</summary>
    public static TerrainSurface? FromBlobs(IReadOnlyList<BakeCache.Blob> b)
    {
        if (b.Count != 8 || b[0].Data.Length != 20) return null;
        static T[] A<T>(byte[] d) where T : unmanaged => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, T>(d).ToArray();
        var head = A<int>(b[0].Data);
        long n = (long)head[2] * head[3];
        if (head[2] <= 0 || head[3] <= 0 || b[1].Data.Length != n * 4 || b[2].Data.Length != n || b[3].Data.Length != n || b[4].Data.Length != n
            || b[5].Data.Length % (HoldStride * 4) != 0 || b[6].Data.Length != n * 4 || b[7].Data.Length != n * 4) return null;
        return new TerrainSurface(head, A<float>(b[1].Data), A<bool>(b[2].Data), A<bool>(b[3].Data), A<bool>(b[4].Data), A<float>(b[5].Data), A<float>(b[6].Data), A<float>(b[7].Data));
    }

    private const int HoldStride = 6;

    private TerrainSurface(int[] head, float[] ht, bool[] open, bool[] pin, bool[] rest, float[] holds, float[] keep, float[] lip)
    {
        (_sx0, _sz0, _w, _h, _openCount) = (head[0], head[1], head[2], head[3], head[4]);
        (_ht, _open, _pin, _rest, _holds, _keep, _lip) = (ht, open, pin, rest, holds, keep, lip);
        int n = _w * _h;
        // the kickers are the build's (the jump repair read them); an edit reads them again about it (Refresh)
        _kick = new bool[n];
        (_gentle, _grade, _room, _pd, _near, _wild) = (new bool[n], new float[n], new float[n], new float[n], new float[n], new float[n]);
        (_lie, _kink) = (new float[n * LieStride], new float[n]);
        (_bw, _bh) = ((_w + HoldBucket - 1) / HoldBucket, (_h + HoldBucket - 1) / HoldBucket);
        _bucket = new int[_bw * _bh][];
        Derived();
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
    /// sample coordinates; seedless, so every gentle cell is open and nothing but the placed objects is held. <paramref name="pins"/> as
    /// for the whole map's.
    /// </summary>
    public TerrainSurface(TerrainTiles tiles, (int X0, int Z0, int W, int H) rect, IReadOnlyList<GroundBox>? pins = null) : this(tiles, null, rect, null, pins, null, null, null) { }

    private TerrainSurface(TerrainTiles tiles, IEnumerable<Vector2>? seeds, (int X0, int Z0, int W, int H) rect, OutsideGround? outside, IReadOnlyList<GroundBox>? pins,
        IReadOnlyList<(Vector3 A, Vector3 B)>? links, IReadOnlyList<RoadSpan>? roads, IReadOnlyList<Vector2>? spawns)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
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
                // a lone needle is drawn level with its neighbours, as TerrainNode does (docs/deviations.md); but not beside ground a car
                // drives (Needles, after the fill)
                int hv = R(x, z), mx = int.MinValue, mn = int.MaxValue;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (dx != 0 || dz != 0) { int q = R(x + dx, z + dz); mx = Math.Max(mx, q); mn = Math.Min(mn, q); }
                int f = hv - mx > 150 ? mx : mn - hv > 150 ? mn : hv;
                ht[z * w + x] = (float)(f * MissionWorld.HeightScale);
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
            // step; not over a wall), and the gentle ground on from there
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
        Needles(0, 0, _w - 1, _h - 1, R);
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
        // the cars' ground, held: the road ribbons (however steep: a road is where the cars drive) and the gentle ground about the spawns;
        // with only seeds (no roads or spawns given), the gentle ground about every seed and every drive-on structure's end; with none,
        // nothing (a seedless surface cannot tell the roads)
        var holds = new List<float>();
        void Capsule(Vector2 a, Vector2 b, float r, bool gentleOnly)
        {
            holds.Add(a.X); holds.Add(a.Y); holds.Add(b.X); holds.Add(b.Y); holds.Add(r); holds.Add(gentleOnly ? 1 : 0);
        }
        if (seedList is { Count: > 0 })
        {
            if (roads is null && spawns is null)
            {
                foreach (var q in seedList) Capsule(q, q, (float)StrictReach, true);
                if (links is not null) foreach (var (a, c) in links) { Capsule(new(a.X, a.Z), new(a.X, a.Z), (float)StrictReach, true); Capsule(new(c.X, c.Z), new(c.X, c.Z), (float)StrictReach, true); }
            }
            else if (spawns is not null) foreach (var q in spawns) Capsule(q, q, (float)StrictReach, true);
            if (roads is not null) foreach (var rs in roads) Capsule(rs.A, rs.B, rs.Half + RoadMargin, false);
        }
        _holds = holds.ToArray();
        for (int i = 0; i < n; i++) if (_open[i]) _openCount++;
        (_gentle, _grade, _room, _pd, _near, _wild) = (new bool[n], new float[n], new float[n], new float[n], new float[n], new float[n]);
        (_lie, _kink) = (new float[n * LieStride], new float[n]);
        (_bw, _bh) = ((_w + HoldBucket - 1) / HoldBucket, (_h + HoldBucket - 1) / HoldBucket);
        _bucket = new int[_bw * _bh][];
        _keep = new float[n];
        _lip = new float[n];
        _kick = new bool[n];
        double tFill = clock.Elapsed.TotalMilliseconds;
        Derived();
        // the lips read the lie (Slanted)
        Lips(0, 0, _w - 1, _h - 1);
        double tDerived = clock.Elapsed.TotalMilliseconds;
        if (seedList is { Count: > 0 } && !FreeAll && RepairOn) Repair(tiles, seedList, links);
        BuildReport = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{_w}x{_h} samples in {clock.Elapsed.TotalMilliseconds:0} ms: reach and holds {tFill:0}, derived {tDerived - tFill:0}, repair {clock.Elapsed.TotalMilliseconds - tDerived:0} ({RepairReport})");
    }

    /// <summary>Where the build's time went (I76_BUILD_TRACE): null for a surface read back from the bake cache.</summary>
    public string? BuildReport { get; private set; }
    private string RepairReport = "none";

    private static readonly bool RepairOn = Environment.GetEnvironmentVariable("I76_TERRAIN_NOREPAIR") != "1";

    /// <summary>The switches that reshape the drawn points of the same arrays (for what keeps those points: DrawnPageStore).</summary>
    public static string ShapeKey => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"gap {Gap:R} free {FreeAll} repair {RepairOn}");
    /// <summary>A patch of ground one surface reaches and the other does not (beyond <see cref="GroundReach.Tolerance"/>) from which it is repaired, square metres.</summary>
    public const double RepairArea = 100;
    /// <summary>Samples about a way in that opens or closes within which the ground is the original's, and over which that eases out; wider each pass after.</summary>
    public const double RepairReach = 2, RepairEase = 1.5;
    private const int RepairPasses = 4;
    /// <summary>
    /// A ramp's lip whose jump the drawn ground still changes by more than this (take-off angle, degrees; height, metres;
    /// <see cref="TerrainJumps"/>) has the ground about it held (<see cref="Repair"/>): within <see cref="JumpReach"/> samples of the lip
    /// and its run-up, easing out over one more, a sample wider each pass.
    /// </summary>
    public const double JumpAngle = 1, JumpHeight = 0.05, JumpReach = 0.5;
    private const int JumpPasses = 3;
    /// <summary>What <see cref="Repair"/> did at the build: per pass, the patches it found and where it drew the original's ground (a diagnostic, not cached).</summary>
    public List<string> RepairNotes { get; } = [];

    /// <summary>
    /// Where straightening opens a way a car could not drive on the original's ground, or closes one it could (<see cref="GroundReach"/>:
    /// a patch of <see cref="RepairArea"/> or more reached on one and not the other, from the seeds and over the links), the ground about
    /// each place the way opens or closes (the patch's edge beside ground both reach) is the original's (<see cref="_keep"/>):
    /// within <see cref="RepairReach"/>, easing out over <see cref="RepairEase"/>, wider each pass while a patch is left. A path along a
    /// cliff's rim that only its steps make wide enough for a car, or a bank whose steps only a car cannot climb at a slant.
    /// </summary>
    private void Repair(TerrainTiles tiles, List<Vector2> seeds, IReadOnlyList<(Vector3 A, Vector3 B)>? links)
    {
        var rect = GroundReach.Bounds(tiles);
        if (rect.W <= 0 || rect.H <= 0) return;
        var original = GroundReach.Original(tiles, rect);
        int gw = original.W, gh = original.H;
        var y = new float[original.Y.Length];
        void Draw(int j0, int j1)
        {
            Parallel.For(Math.Max(0, j0), Math.Min(gh - 1, j1) + 1, j =>
            {
                for (int i = 0; i < gw; i++)
                {
                    int k = j * gw + i;
                    y[k] = float.IsNaN(original.Y[k]) ? float.NaN
                        : Point(rect.X0 + (double)i / GroundReach.PerSample, rect.Z0 + (double)j / GroundReach.PerSample, out _).Y;
                }
            });
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Draw(0, gh - 1);
        double tDraw = clock.Elapsed.TotalMilliseconds, tCompare = 0;
        int passes = 0, redrawn = 0;
        var starts = new List<Vector2>(seeds);
        if (links is not null) foreach (var (la, lb) in links) { starts.Add(new(la.X, la.Z)); starts.Add(new(lb.X, lb.Z)); }
        // the original's reach is the same every pass
        var originalReach = GroundReach.Reach(original, seeds, links);
        double reach = RepairReach;
        for (int pass = 0; pass < RepairPasses; pass++, reach *= 1.5)
        {
            double c0 = clock.Elapsed.TotalMilliseconds;
            var res = GroundReach.Compare(original, new GroundReach.Grid(original.X0, original.Z0, gw, gh, y), seeds, links, originalReach);
            tCompare += clock.Elapsed.TotalMilliseconds - c0; passes++;
            // the samples whose keep grew (a box per gate): only the points whose cells read them are drawn again
            var boxes = new List<(int X0, int Z0, int X1, int Z1)>();
            bool any = false;
            foreach (var (patches, mine, other, beyond) in new[] { (res.GainedPatches, res.ReachDrawn, res.ReachOriginal, res.GainedMask), (res.LostPatches, res.ReachOriginal, res.ReachDrawn, res.LostMask) })
                foreach (var p in patches)
                {
                    if (p.Area < RepairArea || p.First < 0) continue;
                    var gates = GroundReach.Gates(mine, other, beyond, p.First, gw, gh);
                    // none: one surface starts a car there and the other cannot (a seed, or a drive-on structure's end, on ground standable on
                    // one only): the seeds' own squares reached by one only
                    if (gates.Count == 0)
                        foreach (var q in starts)
                        {
                            int qi = (int)Math.Floor((q.X - rect.X0) * GroundReach.PerSample), qj = (int)Math.Floor((q.Y - rect.Z0) * GroundReach.PerSample);
                            for (int dj = -2; dj <= 2; dj++)
                                for (int di = -2; di <= 2; di++)
                                {
                                    int ii = qi + di, jj = qj + dj;
                                    if (ii < 0 || jj < 0 || ii >= gw || jj >= gh) continue;
                                    int k = jj * gw + ii;
                                    if (mine[k] != other[k] && !gates.Contains(k)) gates.Add(k);
                                }
                        }
                    double g0x = gates.Count > 0 ? original.WorldX(gates[0] % gw) : 0, g0z = gates.Count > 0 ? original.WorldZ(gates[0] / gw) : 0;
                    RepairNotes.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"pass {pass}: {(mine == res.ReachDrawn ? "gained" : "lost")} {p.Area:0} m² at {p.X:0},{p.Z:0}; {gates.Count} gates from {g0x:0},{g0z:0}"));
                    foreach (int g in gates)
                    {
                        // the gate's quad's middle, in sample coordinates
                        double gx = rect.X0 + (g % gw + 0.5) / GroundReach.PerSample, gz = rect.Z0 + (g / gw + 0.5) / GroundReach.PerSample;
                        double r = reach + RepairEase;
                        int bx0 = int.MaxValue, bz0 = int.MaxValue, bx1 = int.MinValue, bz1 = int.MinValue;
                        for (int sz = (int)Math.Floor(gz - r); sz <= (int)Math.Ceiling(gz + r); sz++)
                            for (int sx = (int)Math.Floor(gx - r); sx <= (int)Math.Ceiling(gx + r); sx++)
                            {
                                int x = sx - _sx0, z = sz - _sz0;
                                if (x < 0 || z < 0 || x >= _w || z >= _h) continue;
                                double d = Math.Sqrt((sx - gx) * (sx - gx) + (sz - gz) * (sz - gz));
                                float k = (float)(1 - SmoothStep(reach, reach + RepairEase, d));
                                if (k > _keep[z * _w + x])
                                {
                                    _keep[z * _w + x] = k; any = true;
                                    bx0 = Math.Min(bx0, sx); bx1 = Math.Max(bx1, sx); bz0 = Math.Min(bz0, sz); bz1 = Math.Max(bz1, sz);
                                }
                            }
                        if (bx1 >= bx0) boxes.Add((bx0, bz0, bx1, bz1));
                    }
                }
            if (!any) break;
            redrawn += Redraw(boxes);
        }
        // the jumps: where a ramp's lip still takes off differently from the original's (TerrainJumps: a lip Lips did not read at the
        // samples, a lip of a 1.25 m quad's), on ground along the grid or by a lip Lips holds on slanted ground (Along), the ground about
        // it is held as a lip's, wider each pass
        double j0 = clock.Elapsed.TotalMilliseconds;
        int jumps = 0, jumpPasses = 0;
        double jr = JumpReach;
        for (int pass = 0; pass < JumpPasses; pass++, jr += 1)
        {
            var bad = TerrainJumps.Compare(original, new GroundReach.Grid(original.X0, original.Z0, gw, gh, y), originalReach.Mask)
                .Where(v => v.Ramp && v.Original is { } o && o.Kink >= LipKink && v.Plane && !v.Within(JumpAngle, JumpHeight)
                    && Along(rect.X0 + (double)(v.K % gw) / GroundReach.PerSample, rect.Z0 + (double)(v.K / gw) / GroundReach.PerSample)).ToList();
            jumpPasses++;
            if (bad.Count == 0) break;
            var boxes = new List<(int X0, int Z0, int X1, int Z1)>();
            bool any = false;
            foreach (var v in bad)
            {
                // the lip vertex and its run-up (TerrainJumps.RunSteps quads before it), in sample coordinates
                var (dx, dz) = v.Step;
                double lx = rect.X0 + (double)(v.K % gw) / GroundReach.PerSample, lz = rect.Z0 + (double)(v.K / gw) / GroundReach.PerSample;
                double ux = (double)dx * TerrainJumps.RunSteps / GroundReach.PerSample, uz = (double)dz * TerrainJumps.RunSteps / GroundReach.PerSample;
                if (pass == 0) jumps++;
                int bx0 = int.MaxValue, bz0 = int.MaxValue, bx1 = int.MinValue, bz1 = int.MinValue;
                double r = jr + 1;
                for (int sz = (int)Math.Floor(Math.Min(lz, lz - uz) - r); sz <= (int)Math.Ceiling(Math.Max(lz, lz - uz) + r); sz++)
                    for (int sx = (int)Math.Floor(Math.Min(lx, lx - ux) - r); sx <= (int)Math.Ceiling(Math.Max(lx, lx - ux) + r); sx++)
                    {
                        int x = sx - _sx0, z = sz - _sz0;
                        if (x < 0 || z < 0 || x >= _w || z >= _h) continue;
                        // the distance from the run-up's segment
                        double ex = sx - lx, ez = sz - lz, l2 = ux * ux + uz * uz;
                        double t = l2 > 0 ? Math.Clamp(-(ex * ux + ez * uz) / l2, 0, 1) : 0;
                        double qx = ex + ux * t, qz = ez + uz * t;
                        float k = (float)(1 - SmoothStep(jr, jr + 1, Math.Sqrt(qx * qx + qz * qz)));
                        if (k > _lip[z * _w + x])
                        {
                            _lip[z * _w + x] = k; any = true;
                            bx0 = Math.Min(bx0, sx); bx1 = Math.Max(bx1, sx); bz0 = Math.Min(bz0, sz); bz1 = Math.Max(bz1, sz);
                        }
                    }
                if (bx1 >= bx0) boxes.Add((bx0, bz0, bx1, bz1));
            }
            if (!any) break;
            redrawn += Redraw(boxes);
        }
        RepairReport = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{gw}x{gh} points drawn in {tDraw:0} ms, {passes} compares {tCompare:0} ms, {redrawn} points drawn again, {RepairNotes.Count} patches; {jumps} lip points held in {jumpPasses} jump passes {clock.Elapsed.TotalMilliseconds - j0:0} ms");

        // the points whose cells read a sample of the boxes (sample coordinates, inclusive; two samples about them for the arrays' clamped
        // edge), each once
        int Redraw(List<(int X0, int Z0, int X1, int Z1)> boxes)
        {
            int count = 0;
            const int pad = 2, ps = GroundReach.PerSample;
            var rows = new List<(int I0, int I1)>?[gh];
            foreach (var (bx0, bz0, bx1, bz1) in boxes)
            {
                int i0 = Math.Max(0, (bx0 - pad - rect.X0) * ps), i1 = Math.Min(gw - 1, (bx1 + pad + 1 - rect.X0) * ps);
                int j0 = Math.Max(0, (bz0 - pad - rect.Z0) * ps), j1 = Math.Min(gh - 1, (bz1 + pad + 1 - rect.Z0) * ps);
                if (i1 < i0) continue;
                for (int j = j0; j <= j1; j++) (rows[j] ??= []).Add((i0, i1));
            }
            Parallel.For(0, gh, j =>
            {
                if (rows[j] is not { } spans) return;
                spans.Sort();
                int done = -1;
                foreach (var (a0, a1) in spans)
                    for (int i = Math.Max(a0, done + 1); i <= a1; i++)
                    {
                        int k = j * gw + i;
                        y[k] = float.IsNaN(original.Y[k]) ? float.NaN
                            : Point(rect.X0 + (double)i / GroundReach.PerSample, rect.Z0 + (double)j / GroundReach.PerSample, out _).Y;
                        done = i;
                        Interlocked.Increment(ref count);
                    }
            });
            return count;
        }
    }

    /// <summary>Everything made again from the cached arrays: the cells' steepness, the lie, the pins' distance, the capsules' buckets.</summary>
    private void Derived()
    {
        Derive(0, 0, _w - 1, _h - 1);
        Lie(0, 0, _w - 2, _h - 2);
        Kinks(0, 0, _w - 1, _h - 1);
        PinDistance();
        // the capsules about each bucket (grown by the ease)
        var lists = new List<int>?[_bw * _bh];
        int nh = FreeAll ? 0 : _holds.Length / HoldStride;
        for (int k = 0; k < nh; k++)
        {
            int o = k * HoldStride;
            float r = _holds[o + 4] + (float)HoldEase + 1;
            float lx = Math.Min(_holds[o], _holds[o + 2]) - r - _sx0, hx = Math.Max(_holds[o], _holds[o + 2]) + r - _sx0;
            float lz = Math.Min(_holds[o + 1], _holds[o + 3]) - r - _sz0, hz = Math.Max(_holds[o + 1], _holds[o + 3]) + r - _sz0;
            for (int bz = Math.Max(0, (int)MathF.Floor(lz / HoldBucket)); bz <= Math.Min(_bh - 1, (int)MathF.Floor(hz / HoldBucket)); bz++)
                for (int bx = Math.Max(0, (int)MathF.Floor(lx / HoldBucket)); bx <= Math.Min(_bw - 1, (int)MathF.Floor(hx / HoldBucket)); bx++)
                    (lists[bz * _bw + bx] ??= []).Add(k);
        }
        for (int i = 0; i < lists.Length; i++) _bucket[i] = lists[i]?.ToArray() ?? [];
    }

    /// <summary>
    /// Makes the derived fields over the cells x0..x1, z0..z1 (array coordinates, inclusive) from <see cref="_ht"/>: which are gentle,
    /// how steep, and (one sample about) how far gentle ground may stand off the simulation's.
    /// </summary>
    private void Derive(int x0, int z0, int x1, int z1)
    {
        int w = _w, hh = _h;
        double rise = WallGradient * Spacing;
        Parallel.For(Math.Max(0, z0), Math.Min(hh - 2, z1) + 1, z =>
        {
            for (int x = Math.Max(0, x0); x <= Math.Min(w - 2, x1); x++)
            {
                // the bilinear surface is steepest at a corner: there its gradient is the two edges meeting there
                int i = z * w + x;
                double a = _ht[i], b = _ht[i + 1], c = _ht[i + w], d = _ht[i + w + 1];
                static double G(double e1, double e2) => Math.Sqrt(e1 * e1 + e2 * e2);
                double g = Math.Max(Math.Max(G(b - a, c - a), G(b - a, d - b)), Math.Max(G(d - c, c - a), G(d - c, d - b)));
                _gentle[i] = g <= rise;
                _grade[i] = (float)(g / Spacing);
            }
        });
        // a sample's room: the least of its cells'
        Parallel.For(Math.Max(0, z0), Math.Min(hh - 1, z1 + 1) + 1, z =>
        {
            for (int x = Math.Max(0, x0); x <= Math.Min(w - 1, x1 + 1); x++)
            {
                double room = Gap;
                bool held = false;
                for (int cz = z - 1; cz <= z; cz++)
                    for (int cx = x - 1; cx <= x; cx++)
                        if (cx >= 0 && cz >= 0 && cx < w - 1 && cz < hh - 1)
                        {
                            int c = cz * w + cx;
                            room = Math.Min(room, GradeRoom * Math.Max(0, WallGradient - _grade[c]));
                            held |= _open[c] || _pin[c] || _rest[c];
                        }
                _room[z * w + x] = (float)room;
                _wild[z * w + x] = held ? 0 : 1;
            }
        });
        // a sample's nearness to a wall: any cell within NearWall of it steeper than a car climbs
        Parallel.For(Math.Max(0, z0 - NearWall), Math.Min(hh - 1, z1 + NearWall + 1) + 1, z =>
        {
            for (int x = Math.Max(0, x0 - NearWall); x <= Math.Min(w - 1, x1 + NearWall + 1); x++)
            {
                bool near = false;
                for (int cz = Math.Max(0, z - NearWall); cz <= Math.Min(hh - 2, z + NearWall - 1) && !near; cz++)
                    for (int cx = Math.Max(0, x - NearWall); cx <= Math.Min(w - 2, x + NearWall - 1); cx++)
                        if (!_gentle[cz * w + cx]) { near = true; break; }
                _near[z * w + x] = near ? 1 : 0;
            }
        });
    }

    /// <summary>
    /// The ground's lie over the cells x0..x1, z0..z1 (array coordinates, inclusive): which way its steep bands run, a cliff's face or a
    /// bank's (not its contours: a step across a slope runs along the step, its contours slant across it). Each cell is steep or not
    /// (its bilinear surface's slope at its middle, <see cref="BandLo"/> to <see cref="BandHi"/>: a wall of any height counts alike),
    /// blurred over <see cref="BandScale"/>; that field's slope as the outer product with itself, blurred by a Gaussian of
    /// <see cref="FlowScale"/> (the edge's cells carried on).
    /// </summary>
    private void Lie(int x0, int z0, int x1, int z1)
    {
        Lie(x0, z0, x1, z1, [FlowScale, SmallScale]);
    }

    /// <summary>The lie over each scale (the band and the tensor read once for both), into <see cref="_lie"/>: scale s's three at 3 s.</summary>
    private void Lie(int x0, int z0, int x1, int z1, double[] scales)
    {
        int w = _w, cw = _w - 1, ch = _h - 1;
        if (cw <= 0 || ch <= 0) return;
        static double[] Kernel(double sigma)
        {
            int r = (int)Math.Ceiling(3 * sigma);
            var k = new double[2 * r + 1];
            double ks = 0;
            for (int t = -r; t <= r; t++) ks += k[t + r] = DetMath.Exp(-t * t / (2 * sigma * sigma));
            for (int t = 0; t < k.Length; t++) k[t] /= ks;
            return k;
        }
        var kb = Kernel(BandScale);
        var kfs = scales.Select(Kernel).ToArray();
        int rb = kb.Length / 2, rf = kfs.Max(k => k.Length) / 2;
        x0 = Math.Max(0, x0); z0 = Math.Max(0, z0); x1 = Math.Min(cw - 1, x1); z1 = Math.Min(ch - 1, z1);
        if (x1 < x0 || z1 < z0) return;
        // the region each pass reads: the output, the flow blur about it, the slope's one cell, the band blur
        int p1 = rf, p2 = rf + 1, p3 = rf + 1 + rb;
        int ax0 = Math.Max(0, x0 - p3), ax1 = Math.Min(cw - 1, x1 + p3), az0 = Math.Max(0, z0 - p3), az1 = Math.Min(ch - 1, z1 + p3);
        int aw = ax1 - ax0 + 1, ah = az1 - az0 + 1;
        int Ax(int x) => Math.Clamp(x, ax0, ax1) - ax0;
        int Az(int z) => Math.Clamp(z, az0, az1) - az0;
        // the cells' steepness over the region (clamped to the map's)
        var m = new double[aw * ah];
        Parallel.For(0, ah, j =>
        {
            for (int i = 0; i < aw; i++)
            {
                int q = (az0 + j) * w + ax0 + i;
                double a = _ht[q], b = _ht[q + 1], c = _ht[q + w], d = _ht[q + w + 1];
                double gx = ((b - a) + (d - c)) * 0.5, gz = ((c - a) + (d - b)) * 0.5;
                m[j * aw + i] = SmoothStep(BandLo, BandHi, Math.Sqrt(gx * gx + gz * gz) / Spacing);
            }
        });
        // blurred over BandScale: along x, then z (the region less the band blur's reach still reads clamped cells at the map's edge)
        var t1 = new double[aw * ah];
        var mb = new double[aw * ah];
        Parallel.For(0, ah, j =>
        {
            for (int i = 0; i < aw; i++)
            {
                double s = 0;
                for (int t = -rb; t <= rb; t++) s += kb[t + rb] * m[j * aw + Ax(ax0 + i + t)];
                t1[j * aw + i] = s;
            }
        });
        Parallel.For(0, ah, j =>
        {
            for (int i = 0; i < aw; i++)
            {
                double s = 0;
                for (int t = -rb; t <= rb; t++) s += kb[t + rb] * t1[Az(az0 + j + t) * aw + i];
                mb[j * aw + i] = s;
            }
        });
        // its slope (central differences, the map's edge cells carried on) as a tensor
        const int C = 3;
        var raw = new double[C][];
        for (int c = 0; c < C; c++) raw[c] = new double[aw * ah];
        Parallel.For(0, ah, j =>
        {
            int z = az0 + j;
            for (int i = 0; i < aw; i++)
            {
                int x = ax0 + i;
                double gx = (mb[j * aw + Ax(Math.Min(cw - 1, x + 1))] - mb[j * aw + Ax(Math.Max(0, x - 1))]) * 0.5;
                double gz = (mb[Az(Math.Min(ch - 1, z + 1)) * aw + i] - mb[Az(Math.Max(0, z - 1)) * aw + i]) * 0.5;
                raw[0][j * aw + i] = gx * gx; raw[1][j * aw + i] = gx * gz; raw[2][j * aw + i] = gz * gz;
            }
        });
        // blurred over each scale into the output
        int bw = x1 - x0 + 1;
        var mid = new double[C][];
        for (int c = 0; c < C; c++) mid[c] = new double[bw * ah];
        var lie = _lie;
        for (int si = 0; si < scales.Length; si++)
        {
            var kf = kfs[si];
            int rs = kf.Length / 2, off = si * 3;
            Parallel.For(0, ah, j =>
            {
                for (int i = 0; i < bw; i++)
                    for (int c = 0; c < C; c++)
                    {
                        double s = 0;
                        for (int t = -rs; t <= rs; t++) s += kf[t + rs] * raw[c][j * aw + Ax(x0 + i + t)];
                        mid[c][j * bw + i] = s;
                    }
            });
            Parallel.For(z0, z1 + 1, z =>
            {
                Span<double> o = stackalloc double[C];
                for (int i = 0; i < bw; i++)
                {
                    for (int c = 0; c < C; c++)
                    {
                        double s = 0;
                        for (int t = -rs; t <= rs; t++) s += kf[t + rs] * mid[c][Az(z + t) * bw + i];
                        o[c] = s;
                    }
                    int q = (z * w + x0 + i) * LieStride + off;
                    for (int c = 0; c < 3; c++) lie[q + c] = (float)o[c];
                }
            });
        }
    }

    /// <summary>
    /// How sharply the ground bends at each sample of x0..x1, z0..z1 (array coordinates, inclusive): its largest second difference along
    /// the grid and the diagonals (metres; a wall's rim and foot bend by its height, a mountain's flank by a fraction of a metre),
    /// blurred by a Gaussian of <see cref="KinkScale"/>.
    /// </summary>
    private void Kinks(int x0, int z0, int x1, int z1)
    {
        int w = _w, hh = _h;
        x0 = Math.Max(0, x0); z0 = Math.Max(0, z0); x1 = Math.Min(w - 1, x1); z1 = Math.Min(hh - 1, z1);
        if (x1 < x0 || z1 < z0) return;
        int r = (int)Math.Ceiling(3 * KinkScale);
        var k = new double[2 * r + 1];
        double ks = 0;
        for (int t = -r; t <= r; t++) ks += k[t + r] = DetMath.Exp(-t * t / (2 * KinkScale * KinkScale));
        for (int t = 0; t < k.Length; t++) k[t] /= ks;
        int ax0 = Math.Max(0, x0 - r), ax1 = Math.Min(w - 1, x1 + r), az0 = Math.Max(0, z0 - r), az1 = Math.Min(hh - 1, z1 + r);
        int aw = ax1 - ax0 + 1, ah = az1 - az0 + 1;
        var raw = new double[aw * ah];
        Parallel.For(0, ah, j =>
        {
            int z = az0 + j;
            for (int i = 0; i < aw; i++)
            {
                int x = ax0 + i;
                double c = _ht[z * w + x];
                double F(int dx, int dz) => _ht[Math.Clamp(z + dz, 0, hh - 1) * w + Math.Clamp(x + dx, 0, w - 1)];
                double kx = Math.Abs(F(1, 0) + F(-1, 0) - 2 * c), kz = Math.Abs(F(0, 1) + F(0, -1) - 2 * c);
                double k1 = Math.Abs(F(1, 1) + F(-1, -1) - 2 * c) * 0.5, k2 = Math.Abs(F(1, -1) + F(-1, 1) - 2 * c) * 0.5;
                raw[j * aw + i] = Math.Max(Math.Max(kx, kz), Math.Max(k1, k2));
            }
        });
        int Ax(int x) => Math.Clamp(x, ax0, ax1) - ax0;
        int Az(int z) => Math.Clamp(z, az0, az1) - az0;
        int bw = x1 - x0 + 1;
        var mid = new double[bw * ah];
        Parallel.For(0, ah, j =>
        {
            for (int i = 0; i < bw; i++)
            {
                double sum = 0;
                for (int t = -r; t <= r; t++) sum += k[t + r] * raw[j * aw + Ax(x0 + i + t)];
                mid[j * bw + i] = sum;
            }
        });
        Parallel.For(z0, z1 + 1, z =>
        {
            for (int i = 0; i < bw; i++)
            {
                double sum = 0;
                for (int t = -r; t <= r; t++) sum += k[t + r] * mid[Az(z + t) * bw + i];
                _kink[z * w + x0 + i] = (float)sum;
            }
        });
    }

    /// <summary>
    /// The needle filter (a lone sample more than 15 m off all eight neighbours drawn level with them, in the constructor and
    /// <see cref="Refresh"/>) undone over the samples x0..x1, z0..z1 (array coordinates, inclusive) where the needle stands amid ground a
    /// car drives (every cell of the ring about its own four open or come down onto): a fence post or a pit in a lane is the cars'
    /// ground, which they met on the original's; a spike on a cliff beside a road stays level, as before. <paramref name="raw"/> is a sample's raw height (array coordinates, clamped).
    /// </summary>
    private void Needles(int x0, int z0, int x1, int z1, Func<int, int, int> raw)
    {
        int w = _w, hh = _h;
        x0 = Math.Max(0, x0); z0 = Math.Max(0, z0); x1 = Math.Min(w - 1, x1); z1 = Math.Min(hh - 1, z1);
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int i = z * w + x;
                float r = (float)(raw(x, z) * MissionWorld.HeightScale);
                if (_ht[i] == r) continue;
                // amid driven ground: every cell of the ring about the needle's own four (a post or a pit in a lane), not a spike on a
                // cliff beside a road, which the filter keeps level as before
                bool amid = x >= 2 && z >= 2 && x <= w - 3 && z <= hh - 3;
                for (int cz = z - 2; cz <= z + 1 && amid; cz++)
                    for (int cx = x - 2; cx <= x + 1; cx++)
                    {
                        if (cz >= z - 1 && cz <= z && cx >= x - 1 && cx <= x) continue;
                        if (!_open[cz * w + cx] && !_rest[cz * w + cx]) { amid = false; break; }
                    }
                if (amid) _ht[i] = r;
            }
    }

    /// <summary>
    /// Whether the ground's steep bands at (fx, fz) run at a slant to the grid (<see cref="Way"/>: one way, coherence over
    /// <see cref="SlantCoherence"/>, more than <see cref="SlantAngle"/>° off both axes): the samples step a cliff or a bank there, which
    /// the straightening puts on its line, so a lip there is held only as a kicker's or along a straight run (<see cref="Lips"/>;
    /// holding every one kept the samples' sawtooth: M13's cliffs by the road at the first spawn, their rims rising with the ground
    /// behind them).
    /// </summary>
    public bool Slanted(double fx, double fz)
    {
        var (tx, tz, coh, _) = Way(fx, fz);
        if (coh < SlantCoherence) return false;
        double a = Math.Abs(tx), b = Math.Abs(tz);
        return Math.Min(a, b) * SlantCos > SlantSin * Math.Max(a, b);
    }

    /// <summary>
    /// Whether a lip of the 1.25 m grid at (fx, fz) (sample coordinates) has its jump held (the jump repair, `i76 terrainjumps`): on ground
    /// whose steep bands run along the grid (not <see cref="Slanted"/>), or within a sample of a lip <see cref="Lips"/> holds on slanted
    /// ground (a kicker's, or a straight run's).
    /// </summary>
    public bool Along(double fx, double fz)
    {
        if (!Slanted(fx, fz)) return true;
        int x0 = (int)Math.Floor(fx) - _sx0, z0 = (int)Math.Floor(fz) - _sz0;
        for (int z = Math.Max(0, z0 - 1); z <= Math.Min(_h - 1, z0 + 2); z++)
            for (int x = Math.Max(0, x0 - 1); x <= Math.Min(_w - 1, x0 + 2); x++)
                if (_kick[z * _w + x]) return true;
        return false;
    }

    /// <summary>See <see cref="Slanted"/>.</summary>
    public const double SlantAngle = 12, SlantCoherence = 0.5;
    private static readonly double SlantSin = DetMath.Sin(SlantAngle * Math.PI / 180), SlantCos = DetMath.Cos(SlantAngle * Math.PI / 180);

    private static readonly (int Dx, int Dz)[] LipWays = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1)];

    /// <summary>
    /// A kicker (<see cref="Lips"/>): a lip on slanted ground whose crest is level across its way, the sample beside it on one side or the
    /// other within this share of its drop (a ramp's top or a pit's corner; a slanted bank's tooth has the ground beside it rising or
    /// falling as far as the step: M13's banks by the road at the first spawn) ...
    /// </summary>
    public const double KickerLevel = 0.25;
    /// <summary>
    /// ... on a short slanted band: the slanted ground (<see cref="Slanted"/>) runs on no more than this many samples along its way through
    /// the lip, both ways together (Drag Jump's kickers by the spawn and the trenches 3–10; a slanted cliff's rim further, M10's 12–24 and
    /// more, and a slanted rim's lone teeth on the community pack's maps 11–12) ...
    /// </summary>
    public const int KickerBand = 10;
    /// <summary>
    /// ... and a short rim: the stepped lips on slanted ground linked with it (within <see cref="KickerLink"/> samples, along ways within 45°
    /// of each other) span no more than <see cref="KickerExtent"/> samples either way (a slanted bank's teeth a sample or two apart run on
    /// further: M10's 40 m walls).
    /// </summary>
    public const int KickerLink = 2, KickerExtent = 4;
    /// <summary>How far (samples) the kicker test reads a rim's lips about a lip.</summary>
    public const int KickerSpan = KickerLink + KickerExtent;
    /// <summary>
    /// A lip on slanted ground that is one of a straight run of this many or more lips along its way, across it along a grid axis (read
    /// up to <see cref="StraightReach"/> each way), with no lip of that way stepping off either end, is a rim along the grid whatever the
    /// lie about it reads (a slanted face rising to it: Drag Jump's ridge by the spawn), and held as one; a slanted rim's teeth step.
    /// </summary>
    public const int StraightRun = 3, StraightReach = 8;

    /// <summary>
    /// The ramps' lips on the ground a car drives (<see cref="_lip"/>, written over the samples x0..x1, z0..z1, array coordinates,
    /// inclusive): a sample whose ground turns down by <see cref="LipKink"/> or more along one of the grid's eight ways, rising to it by
    /// <see cref="LipRise"/> or more and falling <see cref="LipDrop"/> or more to the next sample (more than <see cref="TerrainJumps.RampDrop"/>
    /// only after a run-up, the ground rising over the sample before too), the cell before it drivable (a car
    /// reaches it, comes down onto it, or it is pinned). On slanted ground (<see cref="Slanted"/>) only a straight run's
    /// (<see cref="StraightRun"/>) or a kicker's (<see cref="KickerLevel"/>, <see cref="KickerBand"/>, <see cref="KickerExtent"/>): the
    /// rest are a slanted rim's teeth, which straightening puts on the rim's line. The lip and the samples either side of it along that
    /// way are held on the simulation's ground (1: the cells either side of the lip all over, easing out over the next), as the roads are:
    /// the smooth surfaces round a ramp's top over a sample or two, and a car took off lower and flatter or rolled over it (`i76 terrainjumps`).
    /// </summary>
    private void Lips(int x0, int z0, int x1, int z1)
    {
        int w = _w, hh = _h;
        x0 = Math.Max(0, x0); z0 = Math.Max(0, z0); x1 = Math.Min(w - 1, x1); z1 = Math.Min(hh - 1, z1);
        if (x1 < x0 || z1 < z0) return;
        // the lips are read a sample about the samples held (a lip holds its neighbours along its way), the kicker test reads a rim's
        // stepped lips within KickerSpan of those, and whether a lip steps its run's within StraightReach
        int pad = 3 + KickerSpan + StraightReach;
        int ax0 = Math.Max(0, x0 - pad), az0 = Math.Max(0, z0 - pad), ax1 = Math.Min(w - 1, x1 + pad), az1 = Math.Min(hh - 1, z1 + pad);
        int aw = ax1 - ax0 + 1;
        var (ways, level, slant, straight, step) = LipMasks(ax0, az0, ax1, az1);
        // on slanted ground a lip is held along a straight run, or on a kicker
        int hx0 = Math.Max(ax0, x0 - 1), hz0 = Math.Max(az0, z0 - 1), hx1 = Math.Min(ax1, x1 + 1), hz1 = Math.Min(az1, z1 + 1);
        var held = new byte[ways.Length];
        Parallel.For(hz0, hz1 + 1, z =>
        {
            for (int x = hx0; x <= hx1; x++)
            {
                int k = (z - az0) * aw + x - ax0;
                if (ways[k] == 0) continue;
                held[k] = !slant[k] ? ways[k] : (byte)(straight[k] | (Kicker(level, step, ax0, az0, ax1, az1, x, z) ? level[k] & step[k] : 0));
                if (x >= x0 && x <= x1 && z >= z0 && z <= z1) _kick[z * w + x] = slant[k] && held[k] != 0;
            }
        });
        Parallel.For(z0, z1 + 1, z =>
        {
            for (int x = x0; x <= x1; x++)
            {
                if (ways[(z - az0) * aw + x - ax0] == 0) _kick[z * w + x] = false;
                bool lip = held[(z - az0) * aw + x - ax0] != 0;
                for (int d = 0; d < LipWays.Length && !lip; d++)
                {
                    var (dx, dz) = LipWays[d];
                    // the sample before a lip along its way, or after it
                    for (int s = -1; s <= 1; s += 2)
                    {
                        int xx = x + s * dx, zz = z + s * dz;
                        if (xx >= ax0 && zz >= az0 && xx <= ax1 && zz <= az1 && (held[(zz - az0) * aw + xx - ax0] & (1 << d)) != 0) { lip = true; break; }
                    }
                }
                _lip[z * w + x] = lip ? 1 : 0;
            }
        });
    }

    /// <summary>
    /// Over the samples ax0..ax1, az0..az1 (array coordinates, inclusive; arrays indexed from ax0, az0): each sample's lip ways
    /// (<see cref="LipWaysAt"/>) and those whose crest is level (<see cref="KickerLevel"/>), whether on slanted ground, the ways of a
    /// straight run (<see cref="StraightRun"/>), and on slanted ground the rest (a kicker's, or a slanted rim's teeth).
    /// </summary>
    private (byte[] Ways, byte[] Level, bool[] Slant, byte[] Straight, byte[] Step) LipMasks(int ax0, int az0, int ax1, int az1)
    {
        int aw = ax1 - ax0 + 1, n = aw * (az1 - az0 + 1);
        var ways = new byte[n];
        var level = new byte[n];
        var slant = new bool[n];
        Parallel.For(az0, az1 + 1, z =>
        {
            for (int x = ax0; x <= ax1; x++)
            {
                int k = (z - az0) * aw + x - ax0;
                ways[k] = LipWaysAt(x, z, null, out level[k]);
                if (ways[k] != 0) slant[k] = Slanted(_sx0 + x, _sz0 + z);
            }
        });
        var straight = new byte[n];
        var step = new byte[n];
        Parallel.For(az0, az1 + 1, z =>
        {
            for (int x = ax0; x <= ax1; x++)
            {
                int k = (z - az0) * aw + x - ax0;
                if (ways[k] == 0) continue;
                straight[k] = Straight(ways, ax0, az0, ax1, az1, x, z);
                if (slant[k]) step[k] = (byte)(ways[k] & ~straight[k]);
            }
        });
        return (ways, level, slant, straight, step);
    }

    /// <summary>
    /// The ways (bit d: <see cref="LipWays"/>[d]) along which sample (x, z) (array coordinates) is a ramp's lip on ground a car drives
    /// (<see cref="Lips"/>, the lie aside); <paramref name="level"/> those along which its crest is level across the way
    /// (<see cref="KickerLevel"/>); <paramref name="drop"/>, where given, takes each way's fall to the next sample.
    /// </summary>
    private byte LipWaysAt(int x, int z, float[]? drop, out byte level)
    {
        level = 0;
        int w = _w, hh = _h;
        bool Drive(int cx, int cz) => cx >= 0 && cz >= 0 && cx < w - 1 && cz < hh - 1 && (_open[cz * w + cx] || _rest[cz * w + cx] || _pin[cz * w + cx]);
        byte m = 0;
        for (int d = 0; d < LipWays.Length; d++)
        {
            var (dx, dz) = LipWays[d];
            int xb = x - dx, zb = z - dz, xa = x + dx, za = z + dz;
            if (xb < 0 || zb < 0 || xa < 0 || za < 0 || xb >= w || zb >= hh || xa >= w || za >= hh) continue;
            double len = dx != 0 && dz != 0 ? Spacing * 1.4142135623730951 : Spacing;
            double h0 = _ht[z * w + x], before = (h0 - _ht[zb * w + xb]) / len, after = (_ht[za * w + xa] - h0) / len;
            double fall = h0 - _ht[za * w + xa];
            // a ramp a car drives up (no steeper than a wall: a wall's top seen from its foot is none)
            if (before < LipRiseSlope || before > WallGradient || fall < LipDrop) continue;
            if (fall > TerrainJumps.RampDrop)
            {
                int xc = xb - dx, zc = zb - dz;
                if (xc < 0 || zc < 0 || xc >= w || zc >= hh || (_ht[zb * w + xb] - _ht[zc * w + xc]) / len < LipRiseSlope) continue;
            }
            if ((DetMath.Atan(before) - DetMath.Atan(after)) * (180 / Math.PI) < LipKink) continue;
            // the cell (or one of the two cells) between the lip and the sample before it
            bool drive = dx != 0 && dz != 0 ? Drive(Math.Min(x, xb), Math.Min(z, zb))
                : dx != 0 ? Drive(Math.Min(x, xb), z - 1) || Drive(Math.Min(x, xb), z)
                : Drive(x - 1, Math.Min(z, zb)) || Drive(x, Math.Min(z, zb));
            if (!drive) continue;
            m |= (byte)(1 << d);
            if (drop is not null) drop[d] = (float)fall;
            // the crest across the way: the sample beside the lip on one side or the other within KickerLevel of the fall
            int xl = x - dz, zl = z + dx, xr = x + dz, zr = z - dx;
            double cross = double.MaxValue;
            if (xl >= 0 && zl >= 0 && xl < w && zl < hh) cross = Math.Abs(_ht[zl * w + xl] - h0);
            if (xr >= 0 && zr >= 0 && xr < w && zr < hh) cross = Math.Min(cross, Math.Abs(_ht[zr * w + xr] - h0));
            if (cross <= KickerLevel * fall) level |= (byte)(1 << d);
        }
        return m;
    }

    // per way, the ways within 45° of it (bits into LipWays)
    private static readonly byte[] NearWays = Enumerable.Range(0, 8).Select(d => (byte)Enumerable.Range(0, 8)
        .Where(e =>
        {
            var (a, b) = (LipWays[d], LipWays[e]);
            int dot = a.Dx * b.Dx + a.Dz * b.Dz;
            return dot > 0 && 2 * dot * dot >= (a.Dx * a.Dx + a.Dz * a.Dz) * (b.Dx * b.Dx + b.Dz * b.Dz);
        })
        .Sum(e => 1 << e)).ToArray();

    private static byte Near(byte m)
    {
        byte r = 0;
        for (int d = 0; d < 8; d++) if ((m & (1 << d)) != 0) r |= NearWays[d];
        return r;
    }

    /// <summary>
    /// Whether slanted lip (x, z) (array coordinates; the masks over ax0..ax1, az0..az1, <see cref="LipMasks"/>) is a kicker's: its
    /// crest level along a stepped way (<see cref="KickerLevel"/>), its slanted band short (<see cref="KickerBand"/>) and its rim short
    /// (<see cref="RimExtent"/>).
    /// </summary>
    private bool Kicker(byte[] level, byte[] step, int ax0, int az0, int ax1, int az1, int x, int z)
    {
        int k = (z - az0) * (ax1 - ax0 + 1) + x - ax0;
        if ((level[k] & step[k]) == 0) return false;
        if (BandRun(_sx0 + x, _sz0 + z, -1, KickerBand + 1) + BandRun(_sx0 + x, _sz0 + z, 1, KickerBand + 1) > KickerBand) return false;
        return RimExtent(step, ax0, az0, ax1, az1, x, z) <= KickerExtent;
    }

    /// <summary>
    /// How far (samples, the larger of x and z) the stepped lips on slanted ground linked with lip (x, z) (within <see cref="KickerLink"/>,
    /// along ways within 45° of each other) span, read up to <see cref="KickerExtent"/> + 1.
    /// </summary>
    private static int RimExtent(byte[] step, int ax0, int az0, int ax1, int az1, int x, int z)
    {
        int aw = ax1 - ax0 + 1;
        var found = new List<int> { (z - az0) * aw + x - ax0 };
        int mx0 = x, mx1 = x, mz0 = z, mz1 = z;
        for (int next = 0; next < found.Count; next++)
        {
            int k = found[next], kx = k % aw + ax0, kz = k / aw + az0;
            byte near = Near(step[k]);
            for (int zz = Math.Max(az0, kz - KickerLink); zz <= Math.Min(az1, kz + KickerLink); zz++)
                for (int xx = Math.Max(ax0, kx - KickerLink); xx <= Math.Min(ax1, kx + KickerLink); xx++)
                {
                    int q = (zz - az0) * aw + xx - ax0;
                    if ((step[q] & near) == 0 || found.Contains(q)) continue;
                    found.Add(q);
                    mx0 = Math.Min(mx0, xx); mx1 = Math.Max(mx1, xx); mz0 = Math.Min(mz0, zz); mz1 = Math.Max(mz1, zz);
                    if (mx1 - mx0 > KickerExtent || mz1 - mz0 > KickerExtent) return KickerExtent + 1;
                }
        }
        return Math.Max(mx1 - mx0, mz1 - mz0);
    }

    /// <summary>
    /// How many steps of a sample the slanted ground (<see cref="Slanted"/>) runs on from (fx, fz) along its way (<see cref="Way"/>, the
    /// way <paramref name="sign"/> of it, followed as it turns), up to <paramref name="most"/>.
    /// </summary>
    private int BandRun(double fx, double fz, int sign, int most)
    {
        var (tx, tz, _, _) = Way(fx, fz);
        tx *= sign; tz *= sign;
        int n = 0;
        while (n < most)
        {
            fx += tx; fz += tz;
            if (!Slanted(fx, fz)) break;
            n++;
            var (ux, uz, _, _) = Way(fx, fz);
            if (ux * tx + uz * tz < 0) { ux = -ux; uz = -uz; }
            (tx, tz) = (ux, uz);
        }
        return n;
    }

    /// <summary>
    /// The ways along a grid axis along which lip (x, z) (array coordinates; <paramref name="ways"/> over ax0..ax1, az0..az1) is one of a
    /// straight run of <see cref="StraightRun"/> or more lips along that way, the run across the way along a grid axis (read up to
    /// <see cref="StraightReach"/> each way) with no lip of that way a sample beside either end of it (a step).
    /// </summary>
    private static byte Straight(byte[] ways, int ax0, int az0, int ax1, int az1, int x, int z)
    {
        int aw = ax1 - ax0 + 1;
        bool Has(int xx, int zz, int d) => xx >= ax0 && zz >= az0 && xx <= ax1 && zz <= az1 && (ways[(zz - az0) * aw + xx - ax0] & (1 << d)) != 0;
        byte r = 0;
        for (int d = 0; d < 4; d++)
        {
            if (!Has(x, z, d)) continue;
            var (dx, dz) = LipWays[d];
            // the crest runs across the way
            int cx = dz != 0 ? 1 : 0, cz = dx != 0 ? 1 : 0;
            int run = 1;
            bool straight = true;
            for (int sg = -1; sg <= 1; sg += 2)
            {
                int t = 1;
                while (t <= StraightReach && Has(x + sg * t * cx, z + sg * t * cz, d)) { run++; t++; }
                if (t > StraightReach) continue;
                int ex = x + sg * t * cx, ez = z + sg * t * cz;
                if (Has(ex + cz, ez + cx, d) || Has(ex - cz, ez - cx, d)) straight = false;
            }
            if (straight && run >= StraightRun) r |= (byte)(1 << d);
        }
        return r;
    }

    /// <summary>
    /// One lip sample of <see cref="LipSamples"/>: its sample coordinates, ways (bits into the eight), the largest fall to the next sample,
    /// whether on slanted ground, and there the ways of a straight run, those whose crest is level, how far the slanted band runs through
    /// it (up to <see cref="KickerBand"/> + 1 each way) and its rim spans (<see cref="RimExtent"/>, −1: no stepped lip), whether a kicker's, and whether held.
    /// </summary>
    public readonly record struct LipSample(int X, int Z, byte Ways, float Drop, bool Slanted, byte Straight, byte Level, int Band, int Rim, bool Kicker, bool Held);

    /// <summary>Every lip sample on the ground a car drives, with what <see cref="Lips"/> reads of it (a diagnostic: `i76 terrainjumps --kickers`).</summary>
    public List<LipSample> LipSamples()
    {
        int w = _w, hh = _h;
        var (ways, level, slant, straight, step) = LipMasks(0, 0, w - 1, hh - 1);
        var res = new List<LipSample>();
        var buf = new float[8];
        for (int z = 0; z < hh; z++)
            for (int x = 0; x < w; x++)
            {
                int k = z * w + x;
                if (ways[k] == 0) continue;
                Array.Clear(buf);
                LipWaysAt(x, z, buf, out _);
                int band = 0, rim = -1;
                bool kick = false;
                if (slant[k])
                {
                    band = BandRun(_sx0 + x, _sz0 + z, -1, KickerBand + 1) + BandRun(_sx0 + x, _sz0 + z, 1, KickerBand + 1);
                    if (step[k] != 0) rim = RimExtent(step, 0, 0, w - 1, hh - 1, x, z);
                    kick = Kicker(level, step, 0, 0, w - 1, hh - 1, x, z);
                }
                bool held = !slant[k] || straight[k] != 0 || kick;
                res.Add(new LipSample(_sx0 + x, _sz0 + z, ways[k], buf.Max(), slant[k], straight[k], level[k], band, rim, kick, held));
            }
        return res;
    }

    /// <summary><see cref="_pd"/>: each sample's distance (samples, two chamfer passes) from a pinned cell's corner, up to <see cref="HoldEase"/> + 1.</summary>
    private void PinDistance()
    {
        int w = _w, hh = _h, n = w * hh;
        const float Big = 1e4f;
        for (int i = 0; i < n; i++) _pd[i] = Big;
        if (!FreeAll)
            for (int z = 0; z < hh - 1; z++)
                for (int x = 0; x < w - 1; x++)
                    if (_pin[z * w + x]) _pd[z * w + x] = _pd[z * w + x + 1] = _pd[(z + 1) * w + x] = _pd[(z + 1) * w + x + 1] = 0;
        for (int z = 0; z < hh; z++)
            for (int x = 0; x < w; x++)
            {
                int i = z * w + x;
                float d = _pd[i];
                if (x > 0) d = Math.Min(d, _pd[i - 1] + 1);
                if (z > 0) d = Math.Min(d, _pd[i - w] + 1);
                if (x > 0 && z > 0) d = Math.Min(d, _pd[i - w - 1] + 1.4142f);
                if (x < w - 1 && z > 0) d = Math.Min(d, _pd[i - w + 1] + 1.4142f);
                _pd[i] = d;
            }
        for (int z = hh - 1; z >= 0; z--)
            for (int x = w - 1; x >= 0; x--)
            {
                int i = z * w + x;
                float d = _pd[i];
                if (x < w - 1) d = Math.Min(d, _pd[i + 1] + 1);
                if (z < hh - 1) d = Math.Min(d, _pd[i + w] + 1);
                if (x < w - 1 && z < hh - 1) d = Math.Min(d, _pd[i + w + 1] + 1.4142f);
                if (x > 0 && z < hh - 1) d = Math.Min(d, _pd[i + w - 1] + 1.4142f);
                _pd[i] = Math.Min(d, (float)HoldEase + 1);
            }
    }

    /// <summary>
    /// Marks the cells each outline (grown by <see cref="PinMargin"/>) overlaps; an outline that stands on the ground only in places
    /// (<see cref="GroundBox.Bottom"/>: a bridge's deck) only the gentle ones whose highest corner is within <see cref="GroundFootprints.Reach"/>
    /// of its bottom (a deck's end on a pillar's top; not the cliff it passes).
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

    /// <summary>Samples about an edit whose drawn points can change: the lie reads three <see cref="FlowScale"/> about a cell, the line <see cref="FlowReach"/> about a point.</summary>
    private static int EditReach => (int)Math.Ceiling(3 * FlowScale + 3 * BandScale + FlowReach) + 4;

    /// <summary>
    /// The map editor's edit: the samples in the rectangle (global sample coordinates, inclusive) changed in <paramref name="tiles"/>;
    /// brings every array the drawn surface reads up to date for them and what they reach (the needle filter, the cells, the lie, the lips), in
    /// place. Reachability is not re-run (no seeds here): inside the edit a gentle cell is open (reached). Returns the rectangle of
    /// samples whose drawn points can have changed (the edit and <see cref="EditReach"/> samples about it).
    /// </summary>
    public (int X0, int Z0, int X1, int Z1) Refresh(TerrainTiles tiles, int sx0, int sz0, int sx1, int sz1)
    {
        Key = null;
        int w = _w, hh = _h;
        // the rectangle in array coordinates, clipped
        (int, int, int, int) Box(int pad) => (Math.Max(0, sx0 - _sx0 - pad), Math.Max(0, sz0 - _sz0 - pad), Math.Min(w - 1, sx1 - _sx0 + pad), Math.Min(hh - 1, sz1 - _sz0 + pad));
        var (ex0, ez0, ex1, ez1) = Box(0);
        if (ex1 < ex0 || ez1 < ez0) return (sx0 - EditReach, sz0 - EditReach, sx1 + EditReach, sz1 + EditReach);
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
        // a needle beside ground a car drives is the cars' ground
        Needles(a0, b0, a1, b1, Raw);
        // edited ground is straightened again (the repair is the build's, from the seeds)
        for (int z = ez0; z <= ez1; z++) Array.Clear(_keep, z * w + ex0, ex1 - ex0 + 1);
        // a cell's gentleness reads its corners, a sample's room its cells: two samples about the filtered heights; the lie its cells and
        // three FlowScale about
        var (d0, e0, d1, e1) = Box(2);
        Derive(d0, e0, d1, e1);
        var (l0, m0, l1, m1) = Box((int)Math.Ceiling(3 * FlowScale + 3 * BandScale) + 3);
        Lie(l0, m0, l1, m1);
        var (k0, n0, k1, n1) = Box((int)Math.Ceiling(3 * KinkScale) + 2);
        Kinks(k0, n0, k1, n1);
        // the lips read a sample about a height, and hold a sample about them, a kicker's its rim's within KickerSpan (the jump repair's held
        // ground there goes: it was the build's)
        var (p0, q0, p1, q1) = Box(Math.Max(4 + KickerSpan + StraightReach, (int)Math.Ceiling(3 * FlowScale + 3 * BandScale) + 5 + KickerBand));
        Lips(p0, q0, p1, q1);
        return (sx0 - EditReach, sz0 - EditReach, sx1 + EditReach, sz1 + EditReach);
    }

    /// <summary>The lowest and highest the drawn surface can be over a square of samples (the sample heights within the median's line of it, widened by the gentle ground's bound).</summary>
    public (float Min, float Max) HeightRange(int sx, int sz, int size)
    {
        float mn = float.MaxValue, mx = float.MinValue;
        int m = (int)Math.Ceiling(FlowReach) + 3;
        for (int z = sz - m; z <= sz + size + m; z++)
            for (int x = sx - m; x <= sx + size + m; x++) { float v = H(x, z); mn = Math.Min(mn, v); mx = Math.Max(mx, v); }
        return (mn - (float)Gap - 0.01f, mx + (float)Gap + 0.01f);
    }

    private double Bilerp(float[] f, double fx, double fz) => CellAt(fx, fz).Lerp(f);

    /// <summary>A point's cell: its four samples' indices (clamped to the arrays, as <see cref="Idx"/>) and its place in it.</summary>
    private readonly struct Cell(int i00, int i10, int i01, int i11, double tx, double tz)
    {
        public readonly int I00 = i00, I10 = i10, I01 = i01, I11 = i11;
        public readonly double Tx = tx, Tz = tz;
        /// <summary>Bilinear in the cell, as every per-sample array is read.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public double Lerp(float[] f) => Lerp4(f[I00], f[I10], f[I01], f[I11], Tx, Tz);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private Cell CellAt(double fx, double fz)
    {
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        int x0 = Math.Clamp(ix - _sx0, 0, _w - 1), x1 = Math.Clamp(ix + 1 - _sx0, 0, _w - 1);
        int r0 = Math.Clamp(iz - _sz0, 0, _h - 1) * _w, r1 = Math.Clamp(iz + 1 - _sz0, 0, _h - 1) * _w;
        return new Cell(r0 + x0, r0 + x1, r1 + x0, r1 + x1, fx - ix, fz - iz);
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

    /// <summary>Whether the cell with corner (sx, sz) is ground a car drives on or comes down onto, or is pinned.</summary>
    public bool Held(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        if (x < 0 || z < 0 || x >= _w - 1 || z >= _h - 1) return false;
        int i = z * _w + x;
        return _open[i] || _pin[i] || _rest[i];
    }

    /// <summary>Whether the middle of the cell with corner (sx, sz) is under a road's ribbon (held on the simulation's ground however steep).</summary>
    public bool Road(int sx, int sz)
    {
        int nh = _holds.Length / HoldStride;
        var p = new Vector2(sx + 0.5f, sz + 0.5f);
        for (int k = 0; k < nh; k++)
            if (_holds[k * HoldStride + 5] == 0 && Capsule(k, p.X, p.Y) <= _holds[k * HoldStride + 4] - RoadMargin) return true;
        return false;
    }

    /// <summary>A needle-filtered sample's height, metres.</summary>
    public double Sample(int sx, int sz) => H(sx, sz);

    /// <summary>The bilinear surface on the (needle-filtered) samples, metres: the simulation's own.</summary>
    public double Bilinear(double fx, double fz)
    {
        var (a, b, c, d, tx, tz) = Corners(fx, fz);
        return Lerp4(a, b, c, d, tx, tz);
    }

    /// <summary>The four samples of the cell over (fx, fz) (clamped to the arrays, as <see cref="H"/>) and the point's place in it.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private (float A, float B, float C, float D, double Tx, double Tz) Corners(double fx, double fz)
    {
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        int x0 = Math.Clamp(ix - _sx0, 0, _w - 1), x1 = Math.Clamp(ix + 1 - _sx0, 0, _w - 1);
        int r0 = Math.Clamp(iz - _sz0, 0, _h - 1) * _w, r1 = Math.Clamp(iz + 1 - _sz0, 0, _h - 1) * _w;
        var ht = _ht;
        return (ht[r0 + x0], ht[r0 + x1], ht[r1 + x0], ht[r1 + x1], fx - ix, fz - iz);
    }

    /// <summary>Bilinear between a cell's four values (a float difference along x, as every reader of the arrays has it), in doubles.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static double Lerp4(float a, float b, float c, float d, double tx, double tz)
    {
        double p = a + (b - a) * tx, q = c + (d - c) * tx;
        return p + (q - p) * tz;
    }

    /// <summary><see cref="Triangles"/> on a cell's four samples.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static double Tri(double a, double b, double c, double d, double tx, double tz)
    {
        if (Math.Abs(a - d) < Math.Abs(b - c))
            return tx >= tz ? a + (b - a) * tx + (d - b) * tz : a + (c - a) * tz + (d - c) * tx;
        return tx + tz <= 1 ? a + (b - a) * tx + (c - a) * tz : d + (c - d) * (1 - tx) + (b - d) * (1 - tz);
    }

    private static double Slope(double a, double b) => a * b <= 0 ? 0 : 2 * a * b / (a + b);

    /// <summary>Monotone cubic Hermite (Fritsch–Butland slopes) through p0 at t = 0 and p1 at t = 1.</summary>
    private static double Pchip(double pm, double p0, double p1, double p2, double t)
    {
        double m0 = Slope(p0 - pm, p1 - p0), m1 = Slope(p1 - p0, p2 - p1);
        double t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * m0 + (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * m1;
    }

    private double Smooth(float[] f, double fx, double fz) => Smooth(f, WindowAt(fx, fz));

    /// <summary>A point's 4 × 4 samples about its cell (columns ix − 1 .. ix + 2 and rows iz − 1 .. iz + 2, clamped as <see cref="Idx"/>) and its place in the cell.</summary>
    private readonly struct Window(int c0, int c1, int c2, int c3, int r0, int r1, int r2, int r3, double tx, double tz)
    {
        public readonly int C0 = c0, C1 = c1, C2 = c2, C3 = c3, R0 = r0, R1 = r1, R2 = r2, R3 = r3;
        public readonly double Tx = tx, Tz = tz;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private Window WindowAt(double fx, double fz)
    {
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        int C(int x) => Math.Clamp(x - _sx0, 0, _w - 1);
        int R(int z) => Math.Clamp(z - _sz0, 0, _h - 1) * _w;
        return new Window(C(ix - 1), C(ix), C(ix + 1), C(ix + 2), R(iz - 1), R(iz), R(iz + 1), R(iz + 2), fx - ix, fz - iz);
    }

    private static double Smooth(float[] f, in Window w)
    {
        double tx = w.Tx;
        int c0 = w.C0, c1 = w.C1, c2 = w.C2, c3 = w.C3;
        double r0 = Pchip(f[w.R0 + c0], f[w.R0 + c1], f[w.R0 + c2], f[w.R0 + c3], tx);
        double r1 = Pchip(f[w.R1 + c0], f[w.R1 + c1], f[w.R1 + c2], f[w.R1 + c3], tx);
        double r2 = Pchip(f[w.R2 + c0], f[w.R2 + c1], f[w.R2 + c2], f[w.R2 + c3], tx);
        double r3 = Pchip(f[w.R3 + c0], f[w.R3 + c1], f[w.R3 + c2], f[w.R3 + c3], tx);
        return Pchip(r0, r1, r2, r3, w.Tz);
    }

    /// <summary>The uniform cubic B-spline on the samples (C², through none of them: each pulled toward its neighbours by a sixth of their curvature), metres.</summary>
    public double BSpline(double fx, double fz) => BSpline(WindowAt(fx, fz));

    private double BSpline(in Window w)
    {
        static (double, double, double, double) Basis(double t)
        {
            double u = 1 - t, t2 = t * t, t3 = t2 * t;
            return (u * u * u / 6, (3 * t3 - 6 * t2 + 4) / 6, (-3 * t3 + 3 * t2 + 3 * t + 1) / 6, t3 / 6);
        }
        var (x0, x1, x2, x3) = Basis(w.Tx);
        var (z0, z1, z2, z3) = Basis(w.Tz);
        var ht = _ht;
        int c0 = w.C0, c1 = w.C1, c2 = w.C2, c3 = w.C3;
        double sum = 0;
        sum += z0 * (x0 * ht[w.R0 + c0] + x1 * ht[w.R0 + c1] + x2 * ht[w.R0 + c2] + x3 * ht[w.R0 + c3]);
        sum += z1 * (x0 * ht[w.R1 + c0] + x1 * ht[w.R1 + c1] + x2 * ht[w.R1 + c2] + x3 * ht[w.R1 + c3]);
        sum += z2 * (x0 * ht[w.R2 + c0] + x1 * ht[w.R2 + c1] + x2 * ht[w.R2 + c2] + x3 * ht[w.R2 + c3]);
        sum += z3 * (x0 * ht[w.R3 + c0] + x1 * ht[w.R3 + c1] + x2 * ht[w.R3 + c2] + x3 * ht[w.R3 + c3]);
        return sum;
    }

    /// <summary>The smooth surface through the samples, metres (no tolerance applied).</summary>
    public double SmoothHeight(double fx, double fz) => Smooth(_ht, fx, fz);

    /// <summary>
    /// The smooth surface's normal over a broad span (game frame): its slope averaged over 20 m along each axis and 10 m
    /// across, for paved road, which the samples' own lumps (a few metres each) would otherwise shade as a bumpy track.
    /// </summary>
    /// <summary>
    /// <see cref="BroadNormal"/> over a grid, each smooth height read once: with a stride that divides a sample, the points BroadNormal reads
    /// (2 samples along, 1 across) lie on the grid itself, at the very same coordinates, so the sums are the same to the bit.
    /// </summary>
    public Vector3[] BroadNormals(int x0, int z0, double stride, int n)
    {
        int s1 = (int)Math.Round(1 / stride);
        var o = new Vector3[n * n];
        if (s1 < 1 || s1 * stride != 1)
        {
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++) o[j * n + i] = BroadNormal(x0 + i * stride, z0 + j * stride);
            return o;
        }
        const double d = 2;
        int a = 2 * s1, gw = n + 2 * a;
        var g = new double[gw * gw];
        // the points a broad normal reads: (fx ± 2, fz + k) and (fx + k, fz ± 2), k = -1, 0, 1; the corners are never read
        for (int b = 0; b < gw; b++)
            for (int c = 0; c < gw; c++)
            {
                bool rowBand = b >= a - s1 && b < n + a + s1, colBand = c >= a - s1 && c < n + a + s1;
                // (exact: every coordinate here is a multiple of the stride, a power of two, far inside a double's precision)
                if (rowBand || colBand) g[b * gw + c] = Smooth(_ht, x0 + (c - a) * stride, z0 + (b - a) * stride);
            }
        double scale = 1 / (3 * 2 * d * Spacing);
        for (int j = 0; j < n; j++)
            for (int ii = 0; ii < n; ii++)
            {
                double gx = 0, gz = 0;
                for (int k = -1; k <= 1; k++)
                {
                    gx += g[(j + a + k * s1) * gw + ii + 2 * a] - g[(j + a + k * s1) * gw + ii];
                    gz += g[(j + 2 * a) * gw + ii + a + k * s1] - g[j * gw + ii + a + k * s1];
                }
                o[j * n + ii] = Vector3.Normalize(new Vector3((float)(-gx * scale), 1, (float)(-gz * scale)));
            }
        return o;
    }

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
    /// The drawn point for sample coordinates (fx, fz): the game-frame position in metres (X = 5 fx and Z = 5 fz: no point moves in plan),
    /// and the height the shading normal is taken from (the smooth surface on held ground, where the drawn one is held to the
    /// simulation's creases; elsewhere the drawn one).
    /// </summary>
    public Vector3 Point(double fx, double fz, out double shadeY)
    {
        double px = fx * Spacing, pz = fz * Spacing;
        var cell = CellAt(fx, fz);
        var win = WindowAt(fx, fz);
        double b = cell.Lerp(_ht);
        double room = cell.Lerp(_room);
        // a ramp's lip (Lips, and the jump repair's), eased over the cells about it: held as the roads are, then the simulation's ground itself
        double lip = FreeAll ? 0 : SmoothStep(0, 1, cell.Lerp(_lip));
        double hold = Math.Max(Hold(fx, fz, cell), lip);
        double s = Smooth(_ht, win);
        // a wall, a bank or a step: the original's, its contours straightened (Flow); a smooth flank (the ground bends little) the
        // B-spline within SmoothGap of the bilinear; between them a blend. About a way straightening would open or close, the original's
        // (Repair). Gentle ground then pulled toward the cubic and a fractal relief within the room it has (Gap; less on ground nearly as
        // steep as a car climbs, none on steeper)
        double kink = cell.Lerp(_kink);
        double q = SmoothStep(KinkLo, KinkHi, kink);
        double y = q > 0 ? Flow(fx, fz, kink) : 0;
        if (q < 1)
        {
            double sm = b + SmoothGap * DetMath.Tanh((BSpline(win) - b) / SmoothGap);
            y = sm + q * (y - sm);
        }
        double keep = cell.Lerp(_keep);
        if (keep > 0) y += (b - y) * keep;
        if (room > 1e-6)
        {
            // the relief only where no car drives (an unreached plateau's top), and on the ground a car drives the pull toward the cubic
            // only as far as the ground bends (a wall's rim and foot, straightened), the B-spline where it bends little: there the relief's
            // bumps nodded a car on level ground up and down several times a second, and the cubic terraced the samples' 10 cm steps (the
            // surface's own bump table makes rough ground rough, as in the original)
            double wild = cell.Lerp(_wild);
            double r = wild > 0 ? wild * 0.5 * Noise.Fbm(px / 11, s / 11, pz / 11, 2) : 0;
            double k = wild + (1 - wild) * q;
            if (k > 0) y += k * room * DetMath.Tanh((s + r - y) / room);
        }
        // and ground that bends little, or lies further than NearWall from a cell steeper than a car climbs, no further than Gap from the
        // simulation's: only a wall's rim and foot move as straightening puts them
        double free = q * cell.Lerp(_near);
        if (free < 1)
        {
            double g = Gap / (1 - free);
            y = b + g * DetMath.Tanh((y - b) / g);
        }
        shadeY = y;
        // held: the cubic within the tolerance of the simulation's (the bilinear itself where the ground is too steep for it), eased in
        // over HoldEase
        if (hold > 0)
        {
            double tol = Math.Min(Tolerance, room);
            double yh = tol > 1e-6 ? b + tol * DetMath.Tanh((s - b) / tol) : b;
            y += (yh - y) * hold;
            shadeY += (s - shadeY) * hold;
            // a ramp's lip: the simulation's ground itself, its crease where the ramp ends
            if (lip > 0) y += (b - y) * lip;
        }
        return new Vector3((float)px, (float)y, (float)pz);
    }

    /// <summary>
    /// The samples' surface as triangles: each cell split along the diagonal whose ends are nearer in height (as the 1997 look's cells
    /// are, <see cref="TerrainTriangles"/>), metres. Each triangle is as steep as the bilinear surface at its square corner, so a wall's
    /// face is as steep, and every height on it lies the same way between the wall's two levels (the bilinear's levels curve each
    /// their own way about a step's corner, and their mean lies wider).
    /// </summary>
    public double Triangles(double fx, double fz)
    {
        var (a, b, c, d, tx, tz) = Corners(fx, fz);
        return Tri(a, b, c, d, tx, tz);
    }

    /// <summary>
    /// How much the point is held on the simulation's ground (0 to 1): fully within a road's ribbon (and <see cref="RoadMargin"/> past
    /// it), within <see cref="StrictReach"/> of a spawn where the ground is gentle (the room for the cubic there tells), and on a pinned
    /// cell, easing out over <see cref="HoldEase"/>. (A ramp's lip, <see cref="Lips"/>, is held on it too, in <see cref="Point"/>.)
    /// </summary>
    public double Hold(double fx, double fz) => Hold(fx, fz, CellAt(fx, fz));

    private double Hold(double fx, double fz, in Cell cell)
    {
        if (FreeAll) return 0;
        double h = 1 - SmoothStep(0, HoldEase, cell.Lerp(_pd));
        if (h >= 1) return 1;
        int bx = (int)Math.Floor((fx - _sx0) / HoldBucket), bz = (int)Math.Floor((fz - _sz0) / HoldBucket);
        if (bx < 0 || bz < 0 || bx >= _bw || bz >= _bh) return h;
        double gentle = -1;
        foreach (int k in _bucket[bz * _bw + bx])
        {
            int o = k * HoldStride;
            double d = Capsule(k, fx, fz), r = _holds[o + 4];
            if (d >= r + HoldEase) continue;
            double c = 1 - SmoothStep(r, r + HoldEase, d);
            if (_holds[o + 5] != 0)
            {
                if (gentle < 0) gentle = SmoothStep(0, 0.05, cell.Lerp(_room));
                c *= gentle;
            }
            h = Math.Max(h, c);
        }
        return h;
    }

    /// <summary>The distance (samples) from (fx, fz) to capsule k's line.</summary>
    private double Capsule(int k, double fx, double fz)
    {
        int o = k * HoldStride;
        double ax = _holds[o], az = _holds[o + 1], dx = _holds[o + 2] - ax, dz = _holds[o + 3] - az;
        double l2 = dx * dx + dz * dz, t = l2 > 0 ? Math.Clamp(((fx - ax) * dx + (fz - az) * dz) / l2, 0, 1) : 0;
        double ex = fx - (ax + dx * t), ez = fz - (az + dz * t);
        return Math.Sqrt(ex * ex + ez * ez);
    }

    /// <summary>Whether the cell with corner (sx, sz) is held on the simulation's ground all over (<see cref="Hold"/> 1 at its finest level's every point).</summary>
    public bool Strict(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        if (x < 0 || z < 0 || x >= _w - 1 || z >= _h - 1) return false;
        for (int j = 0; j <= 4; j++)
            for (int i = 0; i <= 4; i++)
                if (Hold(sx + i * 0.25, sz + j * 0.25) < 1) return false;
        return true;
    }

    /// <summary>
    /// The ground's way at (fx, fz), from the lie (the blurred structure tensor, read bilinearly between the cells' middles; where it runs
    /// several ways, the narrow one's, <see cref="SmallScale"/>): the unit vector along its steep bands (either sign), how much one way
    /// it is (0: every way alike, or level; 1: one way), and how far the line runs each way (<see cref="FlowReach"/>, or
    /// <see cref="SmallReach"/> on the narrow lie).
    /// </summary>
    private (double X, double Z, double Coherence, double Reach) Way(double fx, double fz)
    {
        double ux = Math.Clamp(fx - _sx0 - 0.5, 0, _w - 2), uz = Math.Clamp(fz - _sz0 - 0.5, 0, _h - 2);
        int ix = Math.Min((int)ux, Math.Max(0, _w - 3)), iz = Math.Min((int)uz, Math.Max(0, _h - 3));
        double tx = ux - ix, tz = uz - iz;
        int i = iz * _w + ix, i1 = _w > 2 ? i + 1 : i, i2 = _h > 2 ? i + _w : i, i3 = _w > 2 && _h > 2 ? i + _w + 1 : i;
        var lie = _lie;
        int o0 = i * LieStride, o1 = i1 * LieStride, o2 = i2 * LieStride, o3 = i3 * LieStride;
        double L(int c) => Lerp4(lie[o0 + c], lie[o1 + c], lie[o2 + c], lie[o3 + c], tx, tz);
        double a = L(0), b = L(1), c = L(2);
        double tr = a + c, d = a - c, r = Math.Sqrt(d * d + 4 * b * b);
        double reach = FlowReach;
        if (tr > 1e-9)
        {
            // where the broad lie runs several ways (a mesa or a pit a few samples across), the narrow one's way, normalised
            double w = SmoothStep(0.4, 0.8, r / tr);
            double a1 = L(3), b1 = L(4), c1 = L(5), t1 = a1 + c1;
            if (w < 1 && t1 > 1e-9)
            {
                a = a / tr * w + a1 / t1 * (1 - w); b = b / tr * w + b1 / t1 * (1 - w); c = c / tr * w + c1 / t1 * (1 - w);
                tr = a + c; d = a - c; r = Math.Sqrt(d * d + 4 * b * b);
                reach = FlowReach * w + SmallReach * (1 - w);
            }
        }
        if (tr <= 1e-9 || r <= 1e-12) return (1, 0, 0, reach);
        // the slope's way (cos θ, sin θ) from (cos 2θ, sin 2θ) = (a − c, 2b) / r; along the contours, across it
        double c2 = d / r, cs = Math.Sqrt(Math.Max(0, (1 + c2) * 0.5)), sn = Math.Sqrt(Math.Max(0, (1 - c2) * 0.5));
        if (b < 0) sn = -sn;
        return (-sn, cs, Math.Min(1, r / tr), reach);
    }

    /// <summary>
    /// The original's ground at (fx, fz) with its contours straightened: the weighted median (interpolated between neighbouring heights,
    /// weights falling linearly to the ends) of its heights (<see cref="Triangles"/>) along the line through the point that follows the ground's way
    /// (<see cref="Way"/>, stepped at its middle), <see cref="FlowReach"/> each way where the ground runs one way, shorter as it runs
    /// several (a corner keeps its own). A median reorders heights and mixes none: a wall keeps its levels and its face its steepness,
    /// while the samples' steps along a wall at a slant (a sample across every one, two or three along) even out to the wall's line.
    /// </summary>
    private double Base(double fx, double fz, double kappa)
    {
        var (a, b, c, d, tx, tz) = Corners(fx, fz);
        if (kappa >= 1) return Tri(a, b, c, d, tx, tz);
        double bl = Lerp4(a, b, c, d, tx, tz);
        return kappa <= 0 ? bl : bl + kappa * (Tri(a, b, c, d, tx, tz) - bl);
    }

    private double Flow(double fx, double fz, double kink)
    {
        var (tx, tz, coh, along) = Way(fx, fz);
        // the triangles where a wall is a few metres high (its face as steep as the original's at a slant, where that decides what a car
        // climbs); the bilinear surface elsewhere (its slope runs smooth across a cell, the triangles' turns at their diagonals)
        double kappa = SmoothStep(TriLo, TriHi, kink) * (1 - SmoothStep(TriTop, TriOff, kink));
        double b = Base(fx, fz, kappa);
        // the samples' steps along a wall repeat every 1 / sin(its angle off the grid) samples: a wall near the grid's way reads further
        double reach = along * SmoothStep(0, 1, coh);
        int n = FlowSteps;
        if (reach < 1e-3 || n <= 0) return b;
        double step = reach / n;
        int m = 2 * n + 1;
        Span<HeightWeight> v = stackalloc HeightWeight[m];
        var steps = StepWeights;
        v[0] = new(b, 1);
        double x0 = _sx0, x1 = _sx0 + _w - 1, z0 = _sz0, z1 = _sz0 + _h - 1;
        // the two ways along the line, stepped side by side (independent: the processor overlaps them); heights in the order back, then on
        double xa = fx, za = fz, dxa = tx * -1, dza = tz * -1;
        double xb = fx, zb = fz, dxb = tx * 1, dzb = tz * 1;
        for (int i = 1; i <= n; i++)
        {
            var (uax, uaz, _, _) = Way(xa + dxa * step * 0.5, za + dza * step * 0.5);
            var (ubx, ubz, _, _) = Way(xb + dxb * step * 0.5, zb + dzb * step * 0.5);
            if (uax * dxa + uaz * dza < 0) { uax = -uax; uaz = -uaz; }
            if (ubx * dxb + ubz * dzb < 0) { ubx = -ubx; ubz = -ubz; }
            xa = Math.Clamp(xa + uax * step, x0, x1); za = Math.Clamp(za + uaz * step, z0, z1);
            xb = Math.Clamp(xb + ubx * step, x0, x1); zb = Math.Clamp(zb + ubz * step, z0, z1);
            (dxa, dza) = (uax, uaz);
            (dxb, dzb) = (ubx, ubz);
            v[i] = new(Base(xa, za, kappa), steps[i]);
            v[n + i] = new(Base(xb, zb, kappa), steps[i]);
        }
        return Median(v);
    }

    private readonly record struct HeightWeight(double V, double W);

    /// <summary>The weight of the line's i-th step each way, 1 − i / (<see cref="FlowSteps"/> + 1).</summary>
    private static readonly double[] StepWeights = Enumerable.Range(0, FlowSteps + 1).Select(i => 1 - (double)i / (FlowSteps + 1)).ToArray();

    /// <summary><see cref="Median(Span{double}, Span{double})"/> on pairs (the same order, the same sums).</summary>
    private static double Median(Span<HeightWeight> v)
    {
        int m = v.Length;
        for (int i = 1; i < m; i++)
        {
            var a = v[i];
            int j = i - 1;
            while (j >= 0 && v[j].V > a.V) { v[j + 1] = v[j]; j--; }
            v[j + 1] = a;
        }
        double tot = 0;
        for (int i = 0; i < m; i++) tot += v[i].W;
        double half = tot * 0.5, acc = 0, prevC = 0, prevV = v[0].V;
        for (int i = 0; i < m; i++)
        {
            double c = acc + v[i].W * 0.5;
            if (c >= half)
            {
                if (i == 0) return v[0].V;
                return prevV + (v[i].V - prevV) * ((half - prevC) / (c - prevC));
            }
            acc += v[i].W; prevC = c; prevV = v[i].V;
        }
        return v[m - 1].V;
    }

    /// <summary>
    /// The weighted median of <paramref name="v"/>: sorted (stably), each height stands at the middle of its share of the weight, and the
    /// half way is read between the two heights about it. Exact on a plateau, smooth as the heights move.
    /// </summary>
    public static double Median(Span<double> v, Span<double> w)
    {
        int m = v.Length;
        // insertion sort, stable: the same order for the same heights on every machine
        for (int i = 1; i < m; i++)
        {
            double a = v[i], b = w[i];
            int j = i - 1;
            while (j >= 0 && v[j] > a) { v[j + 1] = v[j]; w[j + 1] = w[j]; j--; }
            v[j + 1] = a; w[j + 1] = b;
        }
        double tot = 0;
        for (int i = 0; i < m; i++) tot += w[i];
        double half = tot * 0.5, acc = 0, prevC = 0, prevV = v[0];
        for (int i = 0; i < m; i++)
        {
            double c = acc + w[i] * 0.5;
            if (c >= half)
            {
                if (i == 0) return v[0];
                return prevV + (v[i] - prevV) * ((half - prevC) / (c - prevC));
            }
            acc += w[i]; prevC = c; prevV = v[i];
        }
        return v[m - 1];
    }

    /// <summary>Whether the cell with corner (sx, sz) is gentle: nowhere steeper than <see cref="WallGradient"/> on the (needle-filtered) samples.</summary>
    public bool Gentle(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && _gentle[z * _w + x];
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
    }}
