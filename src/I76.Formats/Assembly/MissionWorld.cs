using System.Numerics;
using I76.Formats.Mission;
using I76.Formats.Vfs;

namespace I76.Formats.Assembly;

/// <summary>
/// A placed object; <paramref name="OnLine"/>: an LDEF link's piece, whose position the line already set on the ground, the
/// <paramref name="Link"/>-th of line <paramref name="Line"/> (its record's header is the object's, so its class id is the line's).
/// </summary>
public sealed record Placement(PlacedObject Object, string? Definition, bool OnLine = false, int Line = -1, int Link = -1)
{
    /// <summary>Its index among the mission's placements, the line objects' links numbered after them (-1: not from the mission).</summary>
    public int MapIndex { get; init; } = -1;
    /// <summary>
    /// The class ids the original's placement loader creates an object for: the vehicles (1, 8, 9), the structures (2, 3, 4,
    /// 7, 10, 0xb, 0xc) and the Intersection pieces (0x50, 0x52, 0x53). Any other falls through its switch and nothing is made.
    /// </summary>
    public static bool Accepted(uint classId) => classId is 1 or 2 or 3 or 4 or 7 or 8 or 9 or 10 or 0xb or 0xc or 0x50 or 0x52 or 0x53;

    /// <summary>The vehicle class ids (a car 1, a gun emplacement 8, a helicopter 9): the loader opens the name's .vcf for them, the .sdf for the others.</summary>
    public static bool VehicleClass(uint classId) => classId is 1 or 8 or 9;

    /// <summary>
    /// Whether the loader finds the file the class id asks for: a vehicle class's .vcf, a scenery class's .sdf. The loader
    /// adds the extension by the class id, so a car placed with a sign's class (a custom map's) opens <c>name.sdf</c>, finds
    /// nothing and is not made, and a street light placed with a car's class finds no <c>name.vcf</c>.
    /// </summary>
    public static bool FitsClass(uint classId, string definition) =>
        definition.EndsWith(VehicleClass(classId) ? ".vcf" : ".sdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An object the original never makes (a custom map's): its class id not <see cref="Accepted"/>, or its file not the kind the
    /// class id opens (<see cref="FitsClass"/>). Not drawn, never collides, no vehicle, no script object.
    /// </summary>
    public bool Refused => Definition is not null && !Object.IsKeyword && (!Accepted(Object.ObjectType) || !FitsClass(Object.ObjectType, Definition));
}

/// <summary>
/// Everything a mission puts in the world, resolved without any engine:
/// terrain, palette, placements mapped to definitions, the WDEF scenery.
/// </summary>
public sealed class MissionWorld
{
    public const double SampleScale = 0.2;    // world -> sample (one sample is 5 units)
    public const double SampleBias = 0.5;     // the engine rounds, floor(x + 0.5)
    /// <summary>
    /// Raw height to world units: raw * (0.1 / hdiv) / scale, measured at
    /// runtime as raw * 0.1. Whether hdiv
    /// varies per mission is RE gate R2.
    /// </summary>
    public const double HeightScale = 0.1;

    public MissionFile Mission { get; }
    public TerrainTiles Terrain { get; }
    /// <summary>The .ter file the terrain came from.</summary>
    public string TerrainPath { get; }
    public string? PaletteName { get; private set; }
    public List<Placement> Placements { get; }
    public List<string> WdefRefs { get; private set; }
    /// <summary>LDEF polylines, one placement per link, in line and link order (Definition resolved like ODEF names).</summary>
    public List<Placement> LinePlacements { get; } = [];

    private readonly AssetVfs _vfs;

    /// <summary>
    /// The mission's palette file. Creeper Canyon (M08 and Nitro's N58) names "t013_16.ACT", which no archive holds (a typo for
    /// t03_16.ACT: its .lum and .tbl are t03's): the cockpit's 8-bit art then had no palette and drew white. A name the game does not
    /// have becomes the 16-bit (then the 8-bit) palette of the stem its .lum names, else stays as written.
    /// </summary>
    public static string? ResolvePalette(AssetVfs vfs, MissionFile mission)
    {
        var name = mission.Palette();
        if (name is null || vfs.Exists(name)) return name;
        var lum = WorldSettings.Read(mission)?.Luminance;
        if (string.IsNullOrEmpty(lum)) return name;
        var stem = Path.GetFileNameWithoutExtension(lum);
        foreach (var alt in new[] { stem + "_16.act", stem + ".act" })
            if (vfs.Exists(alt)) return alt;
        return name;
    }

    public MissionWorld(AssetVfs vfs, ModelAssembler asm, string msnPath)
    {
        Mission = new MissionFile(msnPath);
        TerrainPath = FindTerrain(vfs.Install, Mission)
            ?? throw new FileNotFoundException($"{Path.GetFileName(msnPath)} needs its terrain {Mission.TerrainName() ?? Mission.Name + ".ter"} in the game's miss16 or addon folder.");
        Terrain = TerrainTiles.Load(Mission, TerrainPath);
        _vfs = vfs;
        PaletteName = ResolvePalette(vfs, Mission);
        WdefRefs = Mission.WdefRefs();
        Placements = Mission.PlacedObjects()
            .Select((o, i) => new Placement(o, o.IsKeyword || o.Name.Length == 0 ? null : asm.ResolveDefinition(o.Name, o.ObjectType)) { MapIndex = i })
            .ToList();
        int lineNo = 0;
        foreach (var line in LineObjects.Read(Mission))
        {
            var def = asm.ResolveDefinition(line.Name, line.Header.Length >= 0x60 ? BitConverter.ToUInt32(line.Header, 0x5c) : 0);
            // the handler sets the model's (first) part on each link, replacing the part's own offset: its centred mesh
            // at the link's midpoint, lifted by the half height of its box (the stock fences' and tyre walls' boxes are centred)
            var (offset, lift) = def is not null && asm.Assemble(def)?.Parts.FirstOrDefault() is { Mesh.Vertices.Length: > 0 } part
                ? (part.ToModel.T, -part.Mesh.Vertices.Min(v => v.Y)) : (Vector3.Zero, 0f);
            int link = 0;
            foreach (var (rot, pos) in LineObjects.Placements(line, PlacedHeight, offset, lift))
                LinePlacements.Add(new Placement(new PlacedObject(line.Name, 0, rot, pos, line.Header), def, OnLine: true, Line: lineNo, Link: link++)
                    { MapIndex = Placements.Count + LinePlacements.Count });
            lineNo++;
        }
    }

    private Lazy<OutsideGround?>? _outside;

    /// <summary>
    /// The ground past the map's tiles (<see cref="OutsideGround"/>): made on first use, then the same object for the simulation and the
    /// drawing; null for a map too big for it. <see cref="ForgetOutside"/> after the terrain changed (the map editor).
    /// </summary>
    public OutsideGround? Outside
    {
        get
        {
            // read once: a ForgetOutside on another thread between a second read and .Value would leave it null
            var o = Volatile.Read(ref _outside);
            if (o is null)
            {
                var made = new Lazy<OutsideGround?>(() => OutsideGround.For(_vfs, this));
                o = Interlocked.CompareExchange(ref _outside, made, null) ?? made;
            }
            return o.Value;
        }
    }

    /// <summary>
    /// Where the simulation's smooth ground (Smooth Terrain, <see cref="DrawnGround"/>) takes the modern look's smoothed surface from: the
    /// game's, the very one it draws (from its bake cache) when it draws that one (<see cref="SmoothTerrain"/>); null, or null from it: made from this world
    /// (<see cref="TerrainSurface.ForWorld"/>), as a server does. The same surface either way.
    /// </summary>
    public Func<ITerrainSurface?>? ModernSurfaceSource { get; set; }

    /// <summary>
    /// The ground grid the cars drive on with Smooth Terrain, by its hash (<see cref="GroundGrid"/>), when it is not this machine's own: a
    /// network client's is the host's (downloaded at the join, <see cref="GroundStore"/>), a successor's after a host migration too. Null:
    /// this machine's own, built from its surface (single player, a host).
    /// </summary>
    public byte[]? GroundHash { get; set; }

    /// <summary>
    /// Which terrain the modern look draws (<see cref="ModernTerrain"/>): Smooth Terrain's smoothed surface, which the cars then drive on,
    /// or (false, the default) the classic one over the grid they drive on. Set by the game before the surface is first made: the rule
    /// the mission is played by (Play Options', the host's, a restored snapshot's).
    /// </summary>
    public bool SmoothTerrain { get; set; }

    /// <summary>The terrain was edited: <see cref="Outside"/> is made again from it when next asked for (what holds the old one keeps it).</summary>
    public void ForgetOutside() => Volatile.Write(ref _outside, null);

    private sealed record FootprintSet(long Mark, List<GroundBox> Boxes);
    private FootprintSet? _footprints;
    private sealed record LinkSet(long Mark, List<(Vector3 A, Vector3 B)> Links);
    private LinkSet? _links;

    /// <summary>
    /// The outlines of the placed objects' ground-standing parts as they stand now (<see cref="GroundFootprints.Of"/>), from models
    /// assembled here (an assembler of its own, so any thread may ask); made again when the placements have changed (the map editor).
    /// </summary>
    public IReadOnlyList<GroundBox> Footprints()
    {
        long mark = PlacementMark();
        if (_footprints is { } f && f.Mark == mark) return f.Boxes;
        var boxes = GroundFootprints.Of(this, new ModelAssembler(_vfs));
        _footprints = new FootprintSet(mark, boxes);
        return boxes;
    }

    /// <summary>The ends of the drive-on structures as they stand now (<see cref="GroundFootprints.DriveOnLinks"/>), made again when the placements have changed.</summary>
    public IReadOnlyList<(Vector3 A, Vector3 B)> DriveOnLinks()
    {
        long mark = PlacementMark();
        if (_links is { } l && l.Mark == mark) return l.Links;
        var links = GroundFootprints.DriveOnLinks(this, new ModelAssembler(_vfs));
        _links = new LinkSet(mark, links);
        return links;
    }

    // what the footprints are made from: every placement's model, position and rotation
    private long PlacementMark()
    {
        var h = new HashCode();
        foreach (var p in Placements.Concat(LinePlacements))
        {
            h.Add(p.Definition); h.Add(p.Object.ObjectType); h.Add(p.Object.Position);
            foreach (var r in p.Object.Rotation) h.Add(r);
        }
        return ((long)Placements.Count << 32) ^ (uint)h.ToHashCode();
    }

    /// <summary>The names WDEF holds, read again: after <see cref="WorldSettings.Patch"/> changed the mission's look in memory (the map editor).</summary>
    public void RefreshLook()
    {
        PaletteName = ResolvePalette(_vfs, Mission);
        WdefRefs = Mission.WdefRefs();
    }

    /// <summary>
    /// The .ter a mission plays on: the name TDEF/ZONE gives, looked for in addon\ and then miss16\ (the ZONE handler,
    /// the Nitro Pack). When that file is in neither, the mission's own stem (.ter, beside it, then addon\ and
    /// miss16\): a deviation for community levels whose ZONE names a file their authors never shipped
    /// (copies in circulation: an h2h.rac names h2h16.ter, fmspeedcbt.cbt a 13-character "fmspeedcbt.te"), which the original fails to load
    /// (docs/deviations.md).
    /// </summary>
    public static string? FindTerrain(GameInstall install, MissionFile msn)
    {
        string? Beside(string name) => Directory.EnumerateFiles(Path.GetDirectoryName(msn.Path)!)
            .FirstOrDefault(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase));
        // a map in a folder inside addon\ (the port's, GameInstall.FindMission) has its terrain beside it
        if (msn.TerrainName() is { } named && (install.FindTerrain(named) ?? Beside(named)) is { } hit) return hit;
        var stem = msn.Name + ".ter";
        return Beside(stem) ?? install.FindTerrain(stem);
    }

    /// <summary>
    /// Where a placed object stands: its file position with the height set to the terrain's bilinear height at its x, z.
    /// The loader (the original's scene loader, called with its ground flag for every ODEF record) overwrites
    /// the node's y with the bilinear terrain height at x and z, so a pole authored at y=100 stands on the ground. The sim's colliders
    /// and the drawing both use it. In a map's last cells the samples past the tiles are the outside ground's (<see cref="Outside"/>), as
    /// the simulation's ground has them: off a high edge the original's 0, so the object sinks toward it as in the original. A fence link's piece keeps the
    /// height its line gave it (from the posts' heights).
    /// </summary>
    public Vector3 GroundedPosition(Placement p)
    {
        if (p.OnLine) return p.Object.Position;
        // x and z read out before the height's call and the vector made after it: `Position with { Y = call }` kept the position
        // in a vector register across the call, and .NET 8's ARM64 code lost its z there (Apple silicon: every placement at z 0)
        float x = p.Object.Position.X, z = p.Object.Position.Z;
        return new Vector3(x, (float)PlacedHeight(x, z), z);
    }

    /// <summary><see cref="BilinearHeight"/>, but for a cell with a corner off the tiles, whose samples there are the outside ground's.</summary>
    private double PlacedHeight(double x, double z)
    {
        double fx = SampleScale * x, fz = SampleScale * z;
        int sx = (int)Math.Floor(fx), sz = (int)Math.Floor(fz);
        if (Terrain.Sample(sx, sz) is not null && Terrain.Sample(sx + 1, sz) is not null && Terrain.Sample(sx, sz + 1) is not null && Terrain.Sample(sx + 1, sz + 1) is not null
            || Outside is not { } o)
            return BilinearHeight(x, z);
        double S(int a, int b) => Terrain.Sample(a, b) is { } v ? v & MissionFile.HeightMask : o.Raw(a, b);
        double tx = fx - sx, tz = fz - sz;
        double a0 = S(sx, sz) + (S(sx + 1, sz) - S(sx, sz)) * tx;
        double a1 = S(sx, sz + 1) + (S(sx + 1, sz + 1) - S(sx, sz + 1)) * tx;
        return (a0 + (a1 - a0) * tz) * HeightScale;
    }

    public static int ToSample(double world) => (int)Math.Floor(world * SampleScale + SampleBias);

    public int RawHeightAtSample(int sx, int sz) => (Terrain.Sample(sx, sz) ?? 0) & MissionFile.HeightMask;

    /// <summary>The engine's ground height: the nearest sample, no interpolation (terramesh_height).</summary>
    public double GroundHeight(double x, double z) => RawHeightAtSample(ToSample(x), ToSample(z)) * HeightScale;

    /// <summary>The mean ground height over every sample of the map's occupied tiles (each tile counted once per grid cell using it).</summary>
    public double AverageGroundHeight()
    {
        var (r0, r1, c0, c1) = Terrain.Bounds();
        double sum = 0; long n = 0;
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
            {
                byte t = Terrain.TileAt(r, c);
                if (t == MissionFile.ZmapEmpty || t >= Terrain.TileCount) continue;
                foreach (var s in Terrain.TileSamples(t)) sum += s & MissionFile.HeightMask;
                n += MissionFile.TerrainTile * MissionFile.TerrainTile;
            }
        return n == 0 ? 0 : sum / n * HeightScale;
    }

    /// <summary>The lowest ground sample of the map's occupied tiles, in metres (0 with no ground).</summary>
    public double LowestGroundHeight()
    {
        var (r0, r1, c0, c1) = Terrain.Bounds();
        int low = int.MaxValue;
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
            {
                byte t = Terrain.TileAt(r, c);
                if (t == MissionFile.ZmapEmpty || t >= Terrain.TileCount) continue;
                foreach (var s in Terrain.TileSamples(t)) low = Math.Min(low, s & MissionFile.HeightMask);
            }
        return low == int.MaxValue ? 0 : low * HeightScale;
    }

    /// <summary>
    /// The bilinear terrain height. floor() of the sample
    /// coordinate, four raw samples (0 outside the terrain), lerp in x then z,
    /// times 0.1. 0 anywhere outside 0..10240 samples. Roads stand on this.
    /// </summary>
    public double BilinearHeight(double x, double z)
    {
        double fx = SampleScale * x, fz = SampleScale * z;
        if (fx + SampleBias < 0 || fz + SampleBias < 0 || fx + SampleBias > 0x2800 || fz + SampleBias > 0x2800) return 0;
        int sx = (int)Math.Floor(fx), sz = (int)Math.Floor(fz);
        double S(int a, int b) => (Terrain.Sample(a, b) ?? 0) & MissionFile.HeightMask;
        double tx = fx - sx, tz = fz - sz;
        double a0 = S(sx, sz) + (S(sx + 1, sz) - S(sx, sz)) * tx;
        double a1 = S(sx, sz + 1) + (S(sx + 1, sz + 1) - S(sx, sz + 1)) * tx;
        return (a0 + (a1 - a0) * tz) * HeightScale;
    }

    /// <summary>Centre of the occupied terrain, in world units (game frame).</summary>
    public Vector3 Centre()
    {
        var (r0, r1, c0, c1) = Terrain.Bounds();
        float cx = (c0 + c1 + 1) * 0.5f * TerrainTiles.Tile / (float)SampleScale;
        float cz = (r0 + r1 + 1) * 0.5f * TerrainTiles.Tile / (float)SampleScale;
        return new Vector3(cx, (float)GroundHeight(cx, cz), cz);
    }

    /// <summary>
    /// The original's per-vertex light (docs/engine/terrain-lighting.md), on
    /// sample coordinates. The normal is the unnormalised (-dhdx, 1, -dhdz);
    /// back-facing ground returns ambient; the final value is clamped to 1.
    /// </summary>
    public static double FaithfulLight(Func<int, int, double> sample, int x, int z, double viewZ,
        Vector3 light, double ambient, double fadeA, double fadeB, double hdiv = 5.0)
    {
        double k = 0.1 / hdiv;
        double dhdx = (sample(x + 1, z) - sample(x - 1, z)) * k / 2;
        double dhdz = (sample(x, z + 1) - sample(x, z - 1)) * k / 2;
        double dot = light.Y - dhdx * light.X - dhdz * light.Z;
        if (dot < 0) return ambient;
        double fade = Math.Clamp(viewZ * fadeA + fadeB, 0.75, 1.0);
        return Math.Min(dot * fade + ambient, 1.0);
    }
}
