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
/// <item>What cars touch (every cell under a road's ribbon, however steep, and its level shoulders; drivable cells about the spawns; on a
/// surface given only seeds, drivable cells about every seed; cells under a placed object's ground-standing parts, <see cref="GroundFootprints"/>)
/// is drawn on a smooth surface through the samples (separable monotone cubic, no overshoot), pulled back to within
/// <see cref="Tolerance"/> of the bilinear surface the cars ride on.</item>
/// <item>The rest of the gentle ground (cells nowhere steeper than <see cref="WallGradient"/>, what a car can drive) is the same cubic with a
/// fractal relief, held within <see cref="Gap"/> of the simulation's ground.</item>
/// <item>Steep cells are the simulation's bilinear surface itself, so what a car climbs on the samples it climbs here and what it cannot
/// it cannot; but a cliff (a cell whose corners split at a jump a car cannot climb, the ground about it in two levels, <see cref="Step"/>)
/// is drawn as crisp as the mesh allows: each side at its own level up to the cliff's outline, which is smooth in plan, and the face
/// between them <see cref="FaceWidth"/> (2.5 m) wide whatever the wall's height (<see cref="Cliff"/>). Where a car reaches a cliff's
/// side, that side keeps the samples' steepness out to a smooth line beyond their steps (<see cref="ApronSlope"/>), so no level strip
/// opens a way the samples did not; gentle ground no car reaches is cut back to the outline (<see cref="Toward"/>). The samples step a
/// cliff that runs at a slant or a curve a sample at a time; drawn from them it was a sawtooth, and softened (as before) a ramp a car
/// climbed (<see cref="GroundReach"/>).</item>
/// </list>
/// </summary>
public sealed class TerrainSurface : IMapSurface
{
    /// <summary>The most the drawn ground may stand off the simulation's on held cells, metres.</summary>
    public const double Tolerance = 0.04;

    /// <summary>
    /// I76_TERRAIN_FREE=1 (a dev hook, for A/B): no cell is held on the simulation's ground (the roads, spawns and placed objects too are
    /// shaped as the rest of the ground). Rendering only; the simulation's ground and the 1997 look are unchanged.
    /// </summary>
    public static readonly bool FreeAll = Environment.GetEnvironmentVariable("I76_TERRAIN_FREE") == "1";

    /// <summary>A stretch of road between two of its points: their middles (sample coordinates) and its half width (samples).</summary>
    public readonly record struct RoadSpan(Vector2 A, Vector2 B, float Half);

    /// <summary>Samples beside a road's ribbon within which its drivable cells stay on the simulation's ground with it.</summary>
    public const double RoadMargin = 0;

    /// <summary>
    /// Samples past the cells under a road's ribbon within which its shoulders are held with it: steep cells that are no steeper across
    /// the road than a car climbs (a ridge or a ramp the road runs up, level beside it); a wall or a drop beside the road is a cliff.
    /// </summary>
    public const float RoadShoulder = 2;

    /// <summary>
    /// How far gentle ground off what cars touch may stand off the simulation's (metres): the smooth surface and its relief, held within
    /// this. Road ribbons, spawns (<see cref="StrictReach"/> about them) and placed objects stay within <see cref="Tolerance"/>, and the
    /// bound grows from that over <see cref="GapEase"/> samples. I76_TERRAIN_GAP=m sets it.
    /// </summary>
    public static readonly double Gap = double.TryParse(Environment.GetEnvironmentVariable("I76_TERRAIN_GAP"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out double gapEnv) ? Math.Max(Tolerance, gapEnv) : DefaultGap;
    public const double DefaultGap = 0.35;
    /// <summary>Drivable cells within this many samples of a spawn point (of any seed, on a surface given only seeds) are held on the simulation's ground.</summary>
    public const double StrictReach = 2.5;
    /// <summary>Samples from a held cell over which the gentle ground's bound grows from <see cref="Tolerance"/> to <see cref="Gap"/>.</summary>
    public const double GapEase = 3;
    /// <summary>
    /// A cell steeper than this anywhere (rise per unit run, 36°) is no ground a car
    /// reaches. Measured in the simulation (a Piranha on a plane, full throttle): it
    /// climbs 30° from a standing start and with a run-up, stalls on 33–35°, and from
    /// 40° up the corner sweep throws it back off the slope like a wall, at any speed.
    /// </summary>
    public const double WallGradient = 0.73;
    public const double Spacing = 5.0;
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

    /// <summary>
    /// A cliff's face rises over this much across its outline, metres (two of the finest level's 1.25 m steps, so the mesh draws the
    /// outline where it lies between its vertices, not a step at a time), whatever the wall's height: a 3.65 m wall (the lowest a car
    /// cannot climb straight up on the samples, 5 m apart) rises at 56°.
    /// </summary>
    public const double FaceWidth = 2.5;
    /// <summary>
    /// How far a cliff's drawn outline may lie from the samples' own (where their bilinear surface crosses the middle of the wall),
    /// metres: enough to smooth the steps of a wall that runs at a slant (up to half a sample each way); <see cref="ThinReach"/> about a
    /// wall, a tower or a gap a sample or two across, which the smoothing would otherwise shave down.
    /// </summary>
    public const double OutlineReach = 2.5;
    /// <summary>
    /// <see cref="OutlineReach"/> about a sample whose side of the cliff runs on for no more than two samples along a grid line or a
    /// diagonal through it (a wall, a tower or a gap a sample or two across), metres: its middle keeps its full height or depth.
    /// </summary>
    public const double ThinReach = 1.25;
    /// <summary>
    /// The outline is where the cliff's sides, blurred over this many samples about the point (a triweight kernel, σ about 1.2 samples),
    /// meet half way: a line with no steps.
    /// </summary>
    public const double OutlineBlur = 5;
    /// <summary>
    /// The share of the height range about each corner of a cell (its 3×3) the cell's jump leaves empty from which the ground there is a
    /// cliff in two levels (<see cref="Step"/>): none under the first, fully from the second. A plane steep along the grid leaves a third
    /// (its three rows), across it less.
    /// </summary>
    public const double CliffMin = 0.45, CliffFull = 0.7;
    /// <summary>
    /// A cell's jump (metres) from which it is drawn as a cliff (<see cref="Step"/>), fully from the second: under the first a car climbs
    /// it straight up the samples (<see cref="WallGradient"/> over 5 m), from the second not even across their diagonal.
    /// </summary>
    public const double JumpMin = WallGradient * Spacing, JumpFull = JumpMin * 1.4142135623730951;

    /// <summary>
    /// Gentle ground may stand off the simulation's by no more than this times how much gentler than <see cref="WallGradient"/> its
    /// steepest cell about the point is (metres per unit of rise per run): two points 1.25 m apart, each off by that much the other
    /// way, make a quad of the finest level as steep as a car climbs at worst. The cubic is steeper than the samples' bilinear surface
    /// at a ramp's middle (half as steep again where it runs between level ground), and a ramp a car just climbs on the samples (a
    /// map's 3.6 m step between two tiles, M13's) stood as a wall.
    /// </summary>
    public const double GradeRoom = 1.25 / (2 * 1.4142135623730951);

    private readonly int _sx0, _sz0, _w, _h;
    private readonly float[] _ht;    // filtered heights, metres
    private readonly bool[] _open;   // per cell (indexed like samples; the last row and column unused)
    private readonly bool[] _pin;    // per cell: under a placed object (drawn as an open cell, but no ground a car reaches)
    private readonly bool[] _rest;   // per cell: gentle ground a car does not drive to but comes down onto (held)
    // per cell: within StrictReach of a road, script path or spawn (the cars' ground: drivable cells there stay on the simulation's)
    private readonly bool[] _near;
    // per cell: under a road's ribbon (held on the simulation's ground however steep: a road is where cars drive)
    private readonly bool[] _road;
    // per cell, derived: held on the simulation's ground (a drivable cell near the cars' ground, a pinned one; every drivable one on a
    // seedless surface); per sample: how far (samples) from such a cell, up to GapEase (the bound eases in over it)
    private readonly bool[] _strict;
    private readonly float[] _sd;
    // derived from _ht (not cached: made again from it): per cell, gentle (no steeper than WallGradient anywhere) and its steepest
    // gradient (rise per run)
    private readonly bool[] _gentle;
    private readonly float[] _grade;
    private readonly bool[] _jump;   // per cell: its corners split at a jump a car cannot climb straight up (JumpMin): a cliff's cell maybe (Step)
    private int _openCount;

    public int OpenCells => _openCount;

    /// <summary>
    /// Names this surface's arrays (<see cref="CacheKey"/>) while they are as built, so what is made from it can be kept for the same surface made
    /// again; cleared when the surface is edited (<see cref="Refresh"/>).
    /// </summary>
    public string? Key { get; set; }

    /// <summary>Changes with anything that changes the surface's arrays: cached surfaces (<see cref="CacheKey"/>) are keyed by it.</summary>
    public const int Version = 9;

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
        return [new(0, 0, B(head)), new(1, 0, B(_ht)), new(2, 0, B(_open)), new(3, 0, B(_pin)), new(4, 0, B(_rest)), new(5, 0, B(_near)), new(6, 0, B(_road))];
    }

    /// <summary>A surface from <see cref="ToBlobs"/>' blobs, or null if they do not fit together.</summary>
    public static TerrainSurface? FromBlobs(IReadOnlyList<BakeCache.Blob> b)
    {
        if (b.Count != 7 || b[0].Data.Length != 20) return null;
        static T[] A<T>(byte[] d) where T : unmanaged => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, T>(d).ToArray();
        var head = A<int>(b[0].Data);
        long n = (long)head[2] * head[3];
        if (head[2] <= 0 || head[3] <= 0 || b[1].Data.Length != n * 4 || b[2].Data.Length != n || b[3].Data.Length != n || b[4].Data.Length != n
            || b[5].Data.Length != n || b[6].Data.Length != n) return null;
        return new TerrainSurface(head, A<float>(b[1].Data), A<bool>(b[2].Data), A<bool>(b[3].Data), A<bool>(b[4].Data), A<bool>(b[5].Data), A<bool>(b[6].Data));
    }

    private TerrainSurface(int[] head, float[] ht, bool[] open, bool[] pin, bool[] rest, bool[] near, bool[] road)
    {
        (_sx0, _sz0, _w, _h, _openCount) = (head[0], head[1], head[2], head[3], head[4]);
        (_ht, _open, _pin, _rest, _near, _road) = (ht, open, pin, rest, near, road);
        int n = _w * _h;
        (_strict, _sd) = (new bool[n], new float[n]);
        Strictness();
        (_gentle, _grade, _jump) = (new bool[n], new float[n], new bool[n]);
        Derive(0, 0, _w - 1, _h - 1);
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
        for (int i = 0; i < n; i++) if (_open[i]) _openCount++;
        (_gentle, _grade, _jump) = (new bool[n], new float[n], new bool[n]);
        Derive(0, 0, w - 1, hh - 1);
    }

    /// <summary>
    /// Makes the derived fields over the cells x0..x1, z0..z1 (array coordinates, inclusive) from <see cref="_ht"/>: which are gentle,
    /// and how steep.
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
                // the widest gap between the corners' heights
                Span<double> o = [a, b, c, d];
                o.Sort();
                _jump[i] = Math.Max(Math.Max(o[1] - o[0], o[2] - o[1]), o[3] - o[2]) >= JumpMin;
            }
        });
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
    /// brings every array the drawn surface reads up to date for them and what they reach (the needle filter, the cells, the cliffs'
    /// levels), in place. Reachability is not re-run (no seeds here): inside the edit a gentle cell is open (reached), so ground made
    /// level is drawn as drivable ground, a cliff raised as a cliff. Returns the rectangle of samples whose drawn points can have changed
    /// (the edit and eight samples about it).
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
        // the cells held on the simulation's ground and the bound's ease about them (the whole map's: two passes)
        Strictness();
        // a cell's gentleness reads its corners, a sample's levels its 3×3: two samples about the filtered heights
        var (d0, e0, d1, e1) = Box(2);
        Derive(d0, e0, d1, e1);
        return (sx0 - 8, sz0 - 8, sx1 + 8, sz1 + 8);
    }

    /// <summary>The lowest and highest the drawn surface can be over a square of samples (the sample heights about it, widened by the gentle ground's bound).</summary>
    public (float Min, float Max) HeightRange(int sx, int sz, int size)
    {
        float mn = float.MaxValue, mx = float.MinValue;
        // the cubic reads the samples one about (two past its far corner), a cliff's levels the 3×3 about those
        for (int z = sz - 2; z <= sz + size + 3; z++)
            for (int x = sx - 2; x <= sx + size + 3; x++) { float v = H(x, z); mn = Math.Min(mn, v); mx = Math.Max(mx, v); }
        return (mn - (float)Gap - 0.01f, mx + (float)Gap + 0.01f);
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
    /// The drawn point for sample coordinates (fx, fz): the game-frame position in metres (X = 5 fx and Z = 5 fz: no point moves in plan),
    /// and the height the shading normal is taken from (the smooth surface on held ground, where the drawn one is held to the
    /// simulation's creases; elsewhere the drawn one).
    /// </summary>
    public Vector3 Point(double fx, double fz, out double shadeY)
    {
        double b = Bilinear(fx, fz);
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        bool onX = fx == ix, onZ = fz == iz;
        double px = fx * Spacing, pz = fz * Spacing;
        // the cells the point touches: held (the cars' ground, a placed object's), gentle (ground a car drives on) or steep
        bool held = false, gentle = false, steep = false;
        double grade = 0;
        for (int cz = onZ ? iz - 1 : iz; cz <= iz; cz++)
            for (int cx = onX ? ix - 1 : ix; cx <= ix; cx++)
            {
                int x = cx - _sx0, z = cz - _sz0;
                if (x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1) grade = Math.Max(grade, _grade[z * _w + x]);
                if (Strict(cx, cz)) held = true;
                else if (Gentle(cx, cz)) gentle = true;
                else steep = true;
            }
        // how far the ground may stand off the simulation's here and leave what a car climbs on the samples climbable (GradeRoom)
        double room = GradeRoom * Math.Max(0, WallGradient - grade);
        double y;
        if (held)
        {
            double s = Smooth(_ht, fx, fz), tol = Math.Min(Tolerance, room);
            y = tol > 1e-6 ? b + tol * DetMath.Tanh((s - b) / tol) : b;
            shadeY = s;
        }
        else if (gentle && !steep)
        {
            // the cubic and a fractal relief, no further from the simulation's ground than the bound, which eases in from the held cells;
            // and on ground nearly as steep as a car climbs no further than leaves it climbable (GradeRoom)
            double s = Smooth(_ht, fx, fz);
            double g = Tolerance + (Gap - Tolerance) * SmoothStep(0, GapEase, Bilerp(_sd, fx, fz));
            g = Math.Max(1e-4, Math.Min(g, room));
            double r = 0.5 * Noise.Fbm(px / 11, s / 11, pz / 11, 2);
            shadeY = y = Toward(b + g * DetMath.Tanh((s + r - b) / g), fx, fz, ix, iz);
        }
        // between gentle and steep ground the simulation's (what a car climbs or not there it climbs or not here), and so on the edge of a
        // cliff's cell with steep ground that is no cliff (a ramp beside a wall); inside a cliff's cells its face, crisp and smooth in plan
        else
        {
            bool cliffs = !gentle;
            for (int cz = onZ ? iz - 1 : iz; cz <= iz && cliffs; cz++)
                for (int cx = onX ? ix - 1 : ix; cx <= ix && cliffs; cx++)
                    if (cx != ix || cz != iz) cliffs = Step(fx, fz, cx, cz).C > 0;
            shadeY = y = cliffs ? Cliff(fx, fz, ix, iz, b) : gentle ? Toward(b, fx, fz, ix, iz) : b;
        }
        return new Vector3((float)px, (float)y, (float)pz);
    }

    /// <summary>
    /// Gentle ground no car reaches next to a cliff (<paramref name="y"/> its height; a mesa's top, the floor outside an arena's wall) is
    /// cut back where the cliff's smooth outline passes inside a corner of it the samples' steps put out, a top lowered to the face and a
    /// floor raised to it, never the other way: the samples step a gentle top or floor at a slant a cell at a time, and its edge was the
    /// cliff's sawtooth outline. The cliff the nearest cell about the point that steps one (<see cref="Step"/>). Ground a car reaches
    /// keeps its cells' edge: cut back there, it closed ways (a ridge's top, a pass beside a wall).
    /// </summary>
    private double Toward(double y, double fx, double fz, int ix, int iz)
    {
        // not ground a car reaches: there it closed ways (a top cut back along a ridge, a floor raised in a pass beside a wall)
        bool onX = fx == ix, onZ = fz == iz;
        for (int cz = onZ ? iz - 1 : iz; cz <= iz; cz++)
            for (int cx = onX ? ix - 1 : ix; cx <= ix; cx++)
                if (Drive(cx, cz)) return y;
        int bx = 0, bz = 0;
        double best = double.MaxValue;
        for (int cz = iz - 1; cz <= iz + 1; cz++)
            for (int cx = ix - 1; cx <= ix + 1; cx++)
            {
                int x = cx - _sx0, z = cz - _sz0;
                if (x < 0 || z < 0 || x >= _w - 1 || z >= _h - 1 || !_jump[z * _w + x]) continue;
                double dx = Math.Max(0, Math.Max(cx - fx, fx - cx - 1)), dz = Math.Max(0, Math.Max(cz - fz, fz - cz - 1)), d = dx * dx + dz * dz;
                if (d < best) { best = d; bx = cx; bz = cz; }
            }
        if (best == double.MaxValue) return y;
        var (c, up, dn, _, _, _, _, _) = Step(fx, fz, bx, bz);
        if (c <= 0) return y;
        double yc = Cliff(fx, fz, bx, bz, y, crisp: true);
        return y >= (up + dn) * 0.5 ? Math.Min(y, yc) : Math.Max(y, yc);
    }

    /// <summary>
    /// A point's height by the cliff of cell (<paramref name="lx"/>, <paramref name="lz"/>): <paramref name="b0"/> (the simulation's, so
    /// what a car climbs or not on the samples it climbs or not here) where the cell steps no cliff (<see cref="Step"/>); else each side
    /// at its own level up to the cliff's outline and the face between them <see cref="FaceWidth"/> wide. The outline is where an
    /// indicator (each sample's height between the lower and upper levels, 0 to 1) blurred over <see cref="OutlineBlur"/> crosses a half,
    /// read as a distance by the blurred indicator's slope: a line with no steps. It lies no further than <see cref="OutlineReach"/> from
    /// where the samples' own bilinear indicator crosses a half, so a wall or a gap thinner than the blur keeps its middle. With
    /// <paramref name="crisp"/>, no apron on a side a car reaches.
    /// </summary>
    private double Cliff(double fx, double fz, int lx, int lz, double b0, bool crisp = false)
    {
        var (c, up, dn, thin, reachLo, reachHi, upC, dnC) = Step(fx, fz, lx, lz);
        int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
        if (c <= 0) return b0;
        double span = up - dn;
        // the indicator against the cell's levels (their means over its corners), the same for every point of it: read against each
        // point's own, a sample's share changed across the cell and the outline with it (a dip in the face where three levels meet)
        double inv = 1 / Math.Max(upC - dnC, 1e-3);
        double Ind(int sx, int sz) => Math.Clamp((H(sx, sz) - dnC) * inv, 0, 1);
        // the samples' own outline: their bilinear indicator's distance (samples) from a half, to first order
        double tx = fx - ix, tz = fz - iz;
        double a = Ind(ix, iz), b = Ind(ix + 1, iz), cc = Ind(ix, iz + 1), d = Ind(ix + 1, iz + 1);
        double ib = (a + (b - a) * tx) * (1 - tz) + (cc + (d - cc) * tx) * tz;
        double gx = (b - a) * (1 - tz) + (d - cc) * tz, gz = (cc - a) * (1 - tx) + (d - b) * tx;
        double gl = Math.Sqrt(gx * gx + gz * gz);
        double own = gl > 1e-6 ? (ib - 0.5) / gl : 2 * (ib - 0.5);
        // the smooth one: the indicator blurred by a separable triweight kernel (smooth as the point moves, samples entering its reach at
        // no weight), and its slope, by the quotient rule
        const int Back = (int)OutlineBlur, Taps = 2 * Back + 2;
        Span<double> kx = stackalloc double[Taps], kz = stackalloc double[Taps], dkx = stackalloc double[Taps], dkz = stackalloc double[Taps];
        double r2 = OutlineBlur * OutlineBlur, kxs = 0, kzs = 0, dkxs = 0, dkzs = 0;
        for (int k = 0; k < Taps; k++)
        {
            double t = fx - (ix - Back + k), u = Math.Max(0, 1 - t * t / r2);
            kx[k] = u * u * u; dkx[k] = -6 * t / r2 * u * u;
            t = fz - (iz - Back + k); u = Math.Max(0, 1 - t * t / r2);
            kz[k] = u * u * u; dkz[k] = -6 * t / r2 * u * u;
            kxs += kx[k]; kzs += kz[k]; dkxs += dkx[k]; dkzs += dkz[k];
        }
        double sw = 0, swx = 0, swz = 0;
        for (int j = 0; j < Taps; j++)
        {
            double rw = 0, rwx = 0;
            int sz = iz - Back + j;
            for (int k = 0; k < Taps; k++) { double v = Ind(ix - Back + k, sz); rw += kx[k] * v; rwx += dkx[k] * v; }
            sw += kz[j] * rw; swx += kz[j] * rwx; swz += dkz[j] * rw;
        }
        double wsum = kxs * kzs, rho = sw / wsum;
        double rx = (swx - rho * dkxs * kzs) / wsum, rz = (swz - rho * kxs * dkzs) / wsum, rl = Math.Sqrt(rx * rx + rz * rz);
        double smooth = rl > 1e-6 ? (rho - 0.5) / rl : 8 * (rho - 0.5);
        double reach = (OutlineReach + (ThinReach - OutlineReach) * thin) / Spacing, half = FaceWidth / Spacing / 2;
        double phi = Math.Clamp(smooth, own - reach, own + reach);
        double f = Math.Clamp(0.5 + phi / (2 * half), 0, 1);
        // a side a car reaches (drivable ground about it) is not levelled out to the face where the samples were too steep to climb: the
        // ground rises from its foot (falls from its rim) at ApronSlope at the least, from a line no nearer the wall than the samples' own
        // foot (rim) anywhere along it within OutlineSpan, so smooth in plan as the face; no ground a car could not drive on before can it
        // drive on now (a level strip at a wall's foot was a lane round its corner; a canyon the samples step at a slant, a ditch they
        // break, a ledge between two drops, ways through). A
        // side no car reaches (a mesa's top, the floor outside an arena's wall) keeps its crisp edge
        if (!crisp && (reachLo > 0 || reachHi > 0))
        {
            // along the wall (across the smooth indicator's slope), the furthest in from the samples' foot and rim, to first order
            double tl = rl > 1e-6 ? rl : gl > 1e-6 ? gl : 1;
            double tX = rl > 1e-6 ? -rz / tl : gl > 1e-6 ? -gz / tl : 1, tZ = rl > 1e-6 ? rx / tl : gl > 1e-6 ? gx / tl : 0;
            double inFoot = 0, inRim = 0;
            for (int k = -OutlineSteps; k <= OutlineSteps; k++)
            {
                double qx = fx + tX * k * OutlineSpan / OutlineSteps, qz = fz + tZ * k * OutlineSpan / OutlineSteps;
                int jx = (int)Math.Floor(qx), jz = (int)Math.Floor(qz);
                double ux = qx - jx, uz = qz - jz;
                double a2 = Ind(jx, jz), b2 = Ind(jx + 1, jz), c2 = Ind(jx, jz + 1), d2 = Ind(jx + 1, jz + 1);
                double i2 = (a2 + (b2 - a2) * ux) * (1 - uz) + (c2 + (d2 - c2) * ux) * uz;
                double g2x = (b2 - a2) * (1 - uz) + (d2 - c2) * uz, g2z = (c2 - a2) * (1 - ux) + (d2 - b2) * ux, g2 = Math.Sqrt(g2x * g2x + g2z * g2z);
                inFoot = Math.Max(inFoot, g2 > 1e-6 ? i2 / g2 : i2 > 0 ? 2 : 0);
                inRim = Math.Max(inRim, g2 > 1e-6 ? (1 - i2) / g2 : i2 < 1 ? 2 : 0);
            }
            double apron = ApronSlope * Spacing;
            // a rim cut no lower than the samples' own surface, which is as steep (along a wall that turns, the line along it reads
            // another wall's rim and cut a dip in the face); where the two sides' lines leave no room between them, as near the
            // samples' slope as lies between them
            double flo = reachLo * Math.Min(1, apron * inFoot / span), fhi = Math.Max(ib, 1 - reachHi * Math.Min(1, apron * inRim / span));
            f = flo <= fhi ? Math.Clamp(f, flo, fhi) : Math.Clamp(ib, fhi, flo);
        }
        return b0 + c * (dn + span * f - b0);
    }

    /// <summary>
    /// Whether the cell with corner (ix, iz) steps a cliff, and its two levels at (fx, fz): its corners split at their widest gap (the
    /// jump), each corner's own height on its side and on the other the mean of its 3×3's heights on that side. It is a cliff (1) when
    /// the jump is a wall a car cannot climb across the samples (<see cref="JumpMin"/>, <see cref="JumpFull"/>) and the ground about every
    /// corner is in two levels, the gap between them most of their range (<see cref="CliffMin"/>, <see cref="CliffFull"/>): a mesa's rim
    /// or a wall's foot, not a slope that rises sample by sample nor a ramp beside a wall.
    /// </summary>
    private (double C, double Up, double Dn, double Thin, double ReachLo, double ReachHi, double UpC, double DnC) Step(double fx, double fz, int ix, int iz)
    {
        Span<double> h = [H(ix, iz), H(ix + 1, iz), H(ix, iz + 1), H(ix + 1, iz + 1)];
        Span<double> o = stackalloc double[4];
        h.CopyTo(o);
        o.Sort();
        double jump = 0, t = 0;
        for (int k = 0; k < 3; k++) if (o[k + 1] - o[k] > jump) { jump = o[k + 1] - o[k]; t = (o[k + 1] + o[k]) * 0.5; }
        double c = SmoothStep(JumpMin, JumpFull, jump);
        if (c <= 0) return default;
        Span<double> up = stackalloc double[4], dn = stackalloc double[4];
        double two = 1;
        for (int k = 0; k < 4; k++)
        {
            int sx = ix + (k & 1), sz = iz + (k >> 1);
            double above = double.MaxValue, below = double.MinValue, lo = double.MaxValue, hi = double.MinValue;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    double v = H(sx + dx, sz + dz);
                    lo = Math.Min(lo, v); hi = Math.Max(hi, v);
                    if (v > t) above = Math.Min(above, v); else below = Math.Max(below, v);
                }
            two = Math.Min(two, (above - below) / (hi - lo));
            bool upper = h[k] > t;
            double other = Extend(sx, sz, t, !upper);
            up[k] = upper ? h[k] : other;
            dn[k] = upper ? other : h[k];
        }
        c *= SmoothStep(CliffMin, CliffFull, two);
        if (c <= 0) return default;
        double tx = Math.Clamp(fx - ix, 0, 1), tz = Math.Clamp(fz - iz, 0, 1);
        double U = (up[0] + (up[1] - up[0]) * tx) * (1 - tz) + (up[2] + (up[3] - up[2]) * tx) * tz;
        double D = (dn[0] + (dn[1] - dn[0]) * tx) * (1 - tz) + (dn[2] + (dn[3] - dn[2]) * tx) * tz;
        // thin corners: a wall or a gap a sample or two across (their side runs on for no more than two samples along a grid line or a
        // diagonal through them, and so through a neighbour on their side across it), or a tower or a hole (so every way)
        Span<double> thin = stackalloc double[4];
        for (int k = 0; k < 4; k++)
        {
            int sx = ix + (k & 1), sz = iz + (k >> 1);
            bool upper = h[k] > t;
            bool Same(int x, int z) => H(x, z) > t == upper;
            bool Short(int x, int z, int dx, int dz)
            {
                int n = 1;
                if (Same(x + dx, z + dz)) n += Same(x + 2 * dx, z + 2 * dz) ? 2 : 1;
                if (Same(x - dx, z - dz)) n += Same(x - 2 * dx, z - 2 * dz) ? 2 : 1;
                return n <= 2;
            }
            int shortWays = 0;
            bool ridge = false;
            foreach (var (dx, dz) in ThinDirs)
            {
                if (!Short(sx, sz, dx, dz)) continue;
                shortWays++;
                // across: the perpendicular direction
                int px = dz == 0 ? 0 : dx == 0 ? 1 : dx, pz = dz == 0 ? 1 : dx == 0 ? 0 : -dz;
                ridge |= Same(sx + px, sz + pz) && Short(sx + px, sz + pz, dx, dz) || Same(sx - px, sz - pz) && Short(sx - px, sz - pz, dx, dz);
            }
            thin[k] = ridge || shortWays == ThinDirs.Length ? 1 : 0;
        }
        double T = (thin[0] + (thin[1] - thin[0]) * tx) * (1 - tz) + (thin[2] + (thin[3] - thin[2]) * tx) * tz;
        // each side a car reaches: a corner of the cell on it touches drivable ground (reached, or come down onto)
        double reachLo = 0, reachHi = 0;
        for (int k = 0; k < 4; k++)
        {
            int sx = ix + (k & 1), sz = iz + (k >> 1);
            if (!(Drive(sx - 1, sz - 1) || Drive(sx, sz - 1) || Drive(sx - 1, sz) || Drive(sx, sz))) continue;
            if (h[k] > t) reachHi = 1; else reachLo = 1;
        }
        return (c, U, D, T, reachLo, reachHi, (up[0] + up[1] + up[2] + up[3]) * 0.25, (dn[0] + dn[1] + dn[2] + dn[3]) * 0.25);
    }

    /// <summary>
    /// The least slope (rise per run) a cliff's side a car reaches keeps toward the face from a line no nearer the wall than the samples'
    /// foot (rim) of it (<see cref="Cliff"/>): more than a car climbs (<see cref="WallGradient"/>), as it was on the samples.
    /// </summary>
    public const double ApronSlope = 0.8;

    /// <summary>Samples along a wall either way over which a reached side's foot or rim is read (<see cref="Cliff"/>), and the steps it is read in.</summary>
    public const double OutlineSpan = 2;
    private const int OutlineSteps = 8;

    private bool Drive(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && (_open[z * _w + x] || _rest[z * _w + x]);
    }

    private static readonly (int, int)[] ThinDirs = [(1, 0), (0, 1), (1, 1), (1, -1)];

    /// <summary>
    /// The ground of one side of a cliff (above <paramref name="t"/> if <paramref name="upper"/>, else at or below it) carried on under
    /// sample (sx, sz) on the other: from each neighbour on that side (along the grid; across its diagonals where none is), straight on
    /// along the line from the sample on past it where that is on the side too and the ground rises to the wall (falls, above: the
    /// floor's own slope continued under the wall, so a floor too steep to drive is no level lane at the wall's foot), else level; their mean, kept on the side.
    /// </summary>
    private double Extend(int sx, int sz, double t, bool upper)
    {
        bool On(double v) => upper ? v > t : v <= t;
        double sum = 0;
        int n = 0;
        for (int pass = 0; pass < 2 && n == 0; pass++)
            for (int k = 0; k < 4; k++)
            {
                // the grid's four directions, then the diagonals'
                int dx = pass == 0 ? (k == 0 ? 1 : k == 1 ? -1 : 0) : (k & 1) == 0 ? 1 : -1;
                int dz = pass == 0 ? (k == 2 ? 1 : k == 3 ? -1 : 0) : (k & 2) == 0 ? 1 : -1;
                double a = H(sx + dx, sz + dz);
                if (!On(a)) continue;
                double b = H(sx + 2 * dx, sz + 2 * dz);
                // carried on along its own slope toward the wall where it rises to it (falls, above); else level: a floor falling into the
                // wall dug a ditch at its foot
                sum += On(b) ? (upper ? Math.Min(2 * a - b, a) : Math.Max(2 * a - b, a)) : a;
                n++;
            }
        if (n == 0) return t;
        double v = sum / n;
        return upper ? Math.Max(v, t) : Math.Min(v, t);
    }

    /// <summary>Whether the cell with corner (sx, sz) is gentle: nowhere steeper than <see cref="WallGradient"/> on the (needle-filtered) samples.</summary>
    public bool Gentle(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && _gentle[z * _w + x];
    }

    /// <summary>Whether the cell with corner (sx, sz) is held on the simulation's ground (on the cars' ground or pinned).</summary>
    public bool Strict(int sx, int sz)
    {
        int x = sx - _sx0, z = sz - _sz0;
        return x >= 0 && z >= 0 && x < _w - 1 && z < _h - 1 && _strict[z * _w + x];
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
