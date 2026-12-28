using I76.Formats.Assembly;
using I76.Formats.Audio;
using I76.Formats.Mission;
using I76.Formats.Vfs;
using I76.Sim.Collision;
using I76.Sim.Math;
using I76.Sim.Rng;
using I76.Sim.Terrain;
using I76.Sim.Vehicles;
using I76.Formats;

namespace I76.Sim.Missions;

/// <summary>
/// A mission made simulable: the ground (terrain plus drive-on structures),
/// the static colliders, every placed vehicle as a sim vehicle, an entity for
/// every placement the script can name, and the script itself.
/// </summary>
public sealed partial class MissionSetup
{
    public required SimWorld World { get; init; }
    public required StaticWorld Statics { get; init; }
    public required WorldGround Ground { get; init; }
    /// <summary>Every simulated car with the placement it came from (the player's first).</summary>
    public required List<(Placement Placement, string Definition, Vehicle Vehicle)> Cars { get; init; }
    public required List<Entity> Entities { get; init; }
    public MissionScript? Script { get; init; }
    public required Weapons.Combat Combat { get; init; }
    public required I76.Sim.Damage.DamageModel Damage { get; init; }
    public ObjectiveText? ObjectiveText { get; init; }
    /// <summary>The placement each scenery collider came from (a line object's root: its first link).</summary>
    public required Dictionary<StaticObject, Placement> PlacementOf { get; init; }
    /// <summary>A line object's root (<see cref="LineRoots"/>): its links' placements, node k the k-th.</summary>
    public IReadOnlyDictionary<StaticObject, IReadOnlyList<Placement>> LinksOf { get; init; } = new Dictionary<StaticObject, IReadOnlyList<Placement>>();

    /// <summary>The longest a line object's root reaches: the loader cuts a guard rail or a tyre wall into roots no larger.</summary>
    public const float LineRootRadius = 20f;

    /// <summary>
    /// An LDEF line (guard rails, strung fences, tyre walls) as the original's loader makes it: a root of the record's class id
    /// with a node per link. The first link is the .sdf's node (its record's type, flags and hit points: AF1_RAL3 type 2, 75);
    /// every further link is a new node with a copy of its geometry record (the same 'A' wreck), type 3 and the constructor's
    /// 400, flags 0 (the root type's default collider). So a guard rail's links but the first never damage a ramming car,
    /// are not quartered, never explode and are driven through once dead. The chain is then cut into roots of collider radius
    /// at most <see cref="LineRootRadius"/>: the longest run of links from the start of what is left whose radius is within it
    /// stays, the rest goes to a new root (each its own collider, 400 HP, the record's class id); a single link wider than
    /// that keeps all that is left. Measured: each of T05's nine guard rails is one root of type 2, its first link 75 HP,
    /// the others type 3 with 400.
    /// </summary>
    private static List<(StaticObject Root, List<Placement> Links)> LineRoots(List<Placement> links, uint type, StructureDef sd, ModelAssembler asm,
        ModelAssembler destroyedAsm, Func<string, uint> nodeClass)
    {
        var o = new List<(StaticObject, List<Placement>)>();
        var def = links[0].Definition!;
        if (asm.Assemble(def)?.Parts.FirstOrDefault() is not { Mesh.Vertices.Length: > 2 } part) return o;
        var wreck = destroyedAsm.Assemble(def)?.Parts.FirstOrDefault();
        var record = sd.Nodes.FirstOrDefault(n => n.Name.Equals(part.NodeName, StringComparison.OrdinalIgnoreCase));
        Affine At(Placement p, ModelPart mp) => Affine.FromEngine(p.Object.Rotation, p.Object.Position).Compose(mp.ToModel);
        var world = links.Select(p => { var a = At(p, part); return part.Mesh.Vertices.Select(a.Apply).ToArray(); }).ToList();
        float Radius(int from, int to)
        {
            var pts = world.Skip(from).Take(to - from + 1).SelectMany(v => v).ToList();
            var c = (pts.Aggregate(DetMath.Min) + pts.Aggregate(DetMath.Max)) * 0.5f;
            return pts.Max(q => System.Numerics.Vector3.Distance(q, c));
        }
        int start = 0;
        while (start < links.Count)
        {
            int end = links.Count - 1;
            if (Radius(start, end) > LineRootRadius)
            {
                int e = end;
                bool all = false;
                do
                {
                    if (e == start) { all = true; break; }
                    e--;
                } while (Radius(start, e) > LineRootRadius);
                if (!all) end = e;
            }
            var group = links.GetRange(start, end - start + 1);
            var intact = new AssembledModel { Definition = def, Kind = "sdf" };
            var dead = new AssembledModel { Definition = def, Kind = "sdf" };
            var nodes = new List<StructureNode>();
            for (int k = 0; k < group.Count; k++)
            {
                bool own = start + k == 0;
                string name = $"{part.NodeName}#{k}";
                intact.Parts.Add(new ModelPart(name, part.Mesh, At(group[k], part)));
                if (wreck is not null) dead.Parts.Add(new ModelPart(name, wreck.Mesh, At(group[k], wreck)));
                nodes.Add(new StructureNode
                {
                    Name = part.NodeName, Type = own && record is not null ? record.Type : 3, Flags = own && record is not null ? record.Flags : 0,
                    Hp = own && record is not null ? record.Hp : StaticObject.RootHp, MaxHp = own && record is not null ? record.MaxHp : StaticObject.RootHp,
                    Wreck = wreck is not null,
                });
            }
            var walk = StructureNode.Order([.. nodes.Select(_ => -1)]);
            nodes = [.. nodes.Select((n, i) => new StructureNode { Name = n.Name, Type = n.Type, Flags = n.Flags, Hp = n.Hp, MaxHp = n.MaxHp, Wreck = n.Wreck, Walk = walk[i] })];
            int Index(string n) => n.LastIndexOf('#') is var h and >= 0 && int.TryParse(n[(h + 1)..], out int k) ? k : -1;
            uint Class(string n) => Index(n) is var k and >= 0 && nodes[k].Flags != 0 ? nodeClass(part.NodeName) : 0;
            uint Type(string n) => Index(n) is var k and >= 0 ? nodes[k].Type : 0;
            var identity = new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
            if (StaticWorld.Build(links[0].Object.Name, type, identity, System.Numerics.Vector3.Zero, intact, Class, Type, Index, (i, b) => nodes[i].Base ??= b,
                    signPart: n => Index(n) is var k and >= 0 && nodes[k].Sign) is { } so)
            {
                so.Origin = group[0].Object.Position;
                so.Nodes.AddRange(nodes);
                so.OrderSurfaces();
                so.Explosion = sd.Explosion;
                so.Sound = sd.Sound;
                if (dead.Parts.Count > 0)
                    so.Remains = StaticWorld.Build(links[0].Object.Name, type, identity, System.Numerics.Vector3.Zero, dead, Class, Type, Index, signPart: n => Index(n) is var k and >= 0 && nodes[k].Sign);
                o.Add((so, group));
            }
            start = end + 1;
        }
        return o;
    }

    /// <summary>
    /// The player's car is the placement flagged as the player (ODEF flags bit 4),
    /// else a 'spawn' keyword, else a placement of the requested car, else the
    /// first vehicle; requested overrides its definition (a scenario's or a
    /// trip's car replaces the player placement's). With no placement the car
    /// starts at origin.
    /// </summary>
    /// <summary>
    /// A structure's nodes and the root's explosion, from its .sdf.
    /// The nodes are the SGEO records (not roots): each its
    /// own HP (from the record for types 2, 3, 4, 7, 10, 0xb and 0xc, else the ctor's 400;
    /// signs and cacti 5, poles 50, pines 100, the grain hopper's leg and bin
    /// 100), type, flags and parent. The root keeps the
    /// ctor's 400 (<see cref="StaticObject.RootHp"/>). The root's explosion:
    /// only when a node carries flag 0x1000000 (an effect marker, the
    /// fireworks stand's CF1_ZZZ1, the hopper's CR1_ZZZ1), the .xdf named in
    /// the SDFC record, kept by the engine as 8 characters ("xbldx2.x", so by its
    /// stem), or x1_bldx1 where that is "null"; it goes off at the marker
    /// (<see cref="Marker"/>). A node's own explosion is by its flags
    /// (<see cref="StructureNode.Explosion"/>). The sound goes with either:
    /// the SDFC sound, or vexplode.wav where that is "null".
    /// </summary>
    private sealed record StructureDef(string? Explosion, string Sound, StructureNode[] Nodes, Affine? Marker)
    {
        public static readonly StructureDef None = new(null, "vexplode.wav", [], null);

        /// <summary>A fresh copy of the nodes for one placement, and the part-name lookup its colliders are tagged by (an 'A' part is its '_' twin's).</summary>
        public (List<StructureNode> Nodes, Func<string, int> Index) Instance()
        {
            var walk = StructureNode.Order([.. Nodes.Select(n => n.Parent)]);
            var nodes = Nodes.Select((n, i) => new StructureNode
            {
                Name = n.Name, Parent = n.Parent, Type = n.Type, Flags = n.Flags, Hp = n.Hp, MaxHp = n.MaxHp, Walk = walk[i], Wreck = n.Wreck,
                Gate = n.Gate is { } g ? new GateMotion { Offset = g.Offset, Delta = g.Delta, Rate = g.Rate } : null,
            }).ToList();
            var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nodes.Count; i++) at.TryAdd(nodes[i].Name, i);
            return (nodes, name => at.TryGetValue(name, out int i) ? i
                : name.Length > 4 && name[3] is 'A' or 'a' && at.TryGetValue(name[..3] + "_" + name[4..], out int t) ? t : -1);
        }
    }

    private static StructureDef StructureInfo(AssetVfs vfs, string? sdf)
    {
        if (sdf is null || vfs.TryRead(sdf) is not { } d) return StructureDef.None;
        var f = new Formats.Bwd2.Bwd2File(d);
        string? fx = null; string sound = "vexplode.wav";
        var nodes = new List<StructureNode>();
        Affine? marker = null;
        if (f.First("SGEO") is { } g && g.PayloadSize >= 4)
        {
            var scene = f.SceneNodes().Where(t => t.Tag == "SGEO").SelectMany(t => t.Nodes).ToList();
            var parentOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in scene) parentOf.TryAdd(n.Name, n.IsRoot ? "" : n.Parent);
            var recs = new List<(string Name, uint Type, uint Flags, int Hp, GateMotion? Gate)>();
            var sceneByName = new Dictionary<string, Formats.Bwd2.SceneNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in scene) sceneByName.TryAdd(n.Name, n);
            // the leading u32 counts the records the engine makes nodes of (the first detail's, not its 'A' twins or other details)
            int count = (int)System.Math.Min(Formats.Bin.U32(f.Data, g.PayloadOffset), (uint)((g.PayloadSize - 4) / 0x78));
            for (int k = 0, q = g.PayloadOffset + 4; k < count; k++, q += 0x78)
            {
                var name = Formats.Bin.CStr(f.Data, q, 8);
                if (!parentOf.ContainsKey(name)) continue;   // an empty or NULL slot
                uint type = Formats.Bin.U32(f.Data, q + 0x5c), flags = Formats.Bin.U32(f.Data, q + 0x60);
                // a gate's (7) and a spinner's (10) init take theirs from the record too
                int hp = type is 2 or 3 or 4 or 7 or 10 or 0xb or 0xc ? Formats.Bin.I32(f.Data, q + 0x64) : StaticObject.RootHp;
                // a gate (the original's scene loader): the record's offset and its time; the init
                // takes B through the node's own transform and stores 1 / time
                GateMotion? gate = null;
                if (type == 7 && sceneByName.TryGetValue(name, out var gn))
                {
                    var offset = new System.Numerics.Vector3(Formats.Bin.F32(f.Data, q + 0x68), Formats.Bin.F32(f.Data, q + 0x6c), Formats.Bin.F32(f.Data, q + 0x70));
                    gate = new GateMotion { Offset = offset, Delta = Affine.From(gn.Transform).Rotate(offset), Rate = 1f / Formats.Bin.F32(f.Data, q + 0x74) };
                }
                recs.Add((name, type, flags, hp, gate));
            }
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < recs.Count; i++) index.TryAdd(recs[i].Name, i);
            // the nodes whose destroyed slot has geometry: the 'A' twins the model shows with every node dead
            var wrecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (new ModelAssembler(vfs) { DestroyedNode = _ => true }.Assemble(sdf) is { } dead)
                foreach (var part in dead.Parts)
                    if (part.Mesh.Vertices.Length > 2)
                        wrecks.Add(part.NodeName.Length > 4 && part.NodeName[3] is 'A' or 'a' ? part.NodeName[..3] + "_" + part.NodeName[4..] : part.NodeName);
            foreach (var r in recs)
                nodes.Add(new StructureNode
                {
                    Name = r.Name, Type = r.Type, Flags = r.Flags, Hp = r.Hp, MaxHp = r.Hp, Gate = r.Gate, Wreck = wrecks.Contains(r.Name),
                    Parent = parentOf.TryGetValue(r.Name, out var pn) && index.TryGetValue(pn, out int pi) ? pi : -1,
                });
            // The first marker node, its world origin by
            if (recs.FindIndex(r => (r.Flags & 0x1000000) != 0) is var mi and >= 0)
            {
                var byName = new Dictionary<string, Formats.Bwd2.SceneNode>(StringComparer.OrdinalIgnoreCase);
                foreach (var n in scene) byName.TryAdd(n.Name, n);
                Affine World(Formats.Bwd2.SceneNode n, int depth)
                {
                    var t = Affine.From(n.Transform);
                    if (depth > 16 || n.IsRoot || n.Detached || !byName.TryGetValue(n.Parent, out var up) || ReferenceEquals(up, n)) return t;
                    return World(up, depth + 1).Compose(t);
                }
                if (byName.TryGetValue(recs[mi].Name, out var mn)) marker = World(mn, 0);
            }
        }
        if (f.First("SDFC") is { } c && c.PayloadSize >= 0x2c + 8)
        {
            if (marker is not null) fx = SdfcExplosion(f) ?? "x1_bldx1";
            if (c.PayloadSize >= 0x39 + 1 && Formats.Bin.CStr(f.Data, c.PayloadOffset + 0x39, System.Math.Min(13, c.PayloadSize - 0x39)) is { Length: > 0 } snd
                && !snd.Equals("null", StringComparison.OrdinalIgnoreCase)) sound = snd;
        }
        else if (marker is not null) fx = "x1_bldx1";
        return new StructureDef(fx, sound, [.. nodes], marker);
    }

    /// <summary>The .xdf an SDFC names (+0x2c), or null for none or 'null'.</summary>
    private static string? SdfcExplosion(Formats.Bwd2.Bwd2File f)
    {
        if (f.First("SDFC") is not { } c || c.PayloadSize < 0x2c + 8) return null;
        var n = Formats.Bin.CStr(f.Data, c.PayloadOffset + 0x2c, 13);
        if (n.IndexOf('.') is >= 0 and var dot) n = n[..dot];
        return n.Length == 0 || n.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : n + ".xdf";
    }

    /// <summary>
    /// Each SGEO record's collision class, by name; 0 where it leaves the type's default. A destroyed twin's or another
    /// detail's is its node's (Bwd2File.SgeoRecords): the node swaps geometry and keeps its flags and type, so the Catch-E-Na
    /// Inn's fallen roof, a type-0x37 node, stays without a collider though its own record says box.
    /// </summary>
    private static Func<string, uint> NodeClasses(AssetVfs vfs, string? sdf)
    {
        var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (sdf is not null && sdf.EndsWith(".sdf", StringComparison.OrdinalIgnoreCase) && vfs.TryRead(sdf) is { } d)
        {
            var f = new Formats.Bwd2.Bwd2File(d);
            foreach (var (name, _, node) in f.SgeoRecords())
            {
                // A type-0x37 node (an effect marker) or flag bit 1 never collides
                uint flags = Formats.Bin.U32(f.Data, node + 0x60), type = Formats.Bin.U32(f.Data, node + 0x5c);
                map.TryAdd(name, type == 0x37 || (flags & 1) != 0 ? 0x1000 : flags & 0xf000);
            }
        }
        return n => map.GetValueOrDefault(n);
    }

    /// <summary>Whether a part's node is a sign by its own type (a part of no node: as the placement is).</summary>
    private static Func<string, bool> SignPart(List<StructureNode> nodes, Func<string, int> nodeIndex) =>
        n => nodeIndex(n) is var i and >= 0 ? nodes[i].Sign : nodes.TrueForAll(x => x.Sign);

    /// <summary>Each SGEO node's sphere, by name: its centre (+0x40, part space) and radius (+0x4c).</summary>
    private static Func<string, (System.Numerics.Vector3 Centre, float Radius)?> NodeSpheres(AssetVfs vfs, string? sdf)
    {
        var map = new Dictionary<string, (System.Numerics.Vector3, float)>(StringComparer.OrdinalIgnoreCase);
        if (sdf is not null && sdf.EndsWith(".sdf", StringComparison.OrdinalIgnoreCase) && vfs.TryRead(sdf) is { } d
            && new Formats.Bwd2.Bwd2File(d) is var f && f.First("SGEO") is { } g)
            for (int r = g.PayloadOffset + 4; r + 0x78 <= g.PayloadOffset + g.PayloadSize; r += 0x78)
                map.TryAdd(Formats.Bin.CStr(f.Data, r, 8), (new(Formats.Bin.F32(f.Data, r + 0x40), Formats.Bin.F32(f.Data, r + 0x44), Formats.Bin.F32(f.Data, r + 0x48)), Formats.Bin.F32(f.Data, r + 0x4c)));
        return n => map.TryGetValue(n, out var s) ? s : null;
    }

    /// <summary>
    /// Each SGEO record's node type, by name; 0 for the root, whose type holds the placement's type instead (the original
    /// reads a bridge's root as 0xc), but a CTF flag's. A destroyed twin's or another detail's is its node's (Bwd2File.SgeoRecords): the
    /// Wagon Wheel's fallen lot is a lot like the standing one, though its own record says 2.
    /// </summary>
    private static Func<string, uint> NodeTypes(AssetVfs vfs, string? sdf)
    {
        var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (sdf is not null && sdf.EndsWith(".sdf", StringComparison.OrdinalIgnoreCase) && vfs.TryRead(sdf) is { } d)
        {
            var f = new Formats.Bwd2.Bwd2File(d);
            // only the placement's own root (the first record) takes the placement's type; a file whose nodes are
            // all scene roots (bebridg2: T05's bridge, deck EB1_ZRD2 among them) still has them as children of it
            var roots = f.SceneNodes().Where(t => t.Tag == "SGEO").SelectMany(t => t.Nodes).Where(n => n.IsRoot).Select(n => n.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int root = -1;
            foreach (var (name, record, node) in f.SgeoRecords())
            {
                if (root < 0) root = roots.Contains(name) && record == node ? node : 0;
                // a CTF flag's root (a1flagN's base, 0x5b) keeps its own type: the flag is an object of the flag's class,
                // whose parts the car's collide slot ignores
                uint own = Formats.Bin.U32(f.Data, node + 0x5c);
                map.TryAdd(name, node == root && own is not (0x5a or 0x5b) ? 0 : own);
            }
        }
        return n => map.GetValueOrDefault(n);
    }

    /// <summary>
    /// A placement a melee arena's object loader makes as a vehicle: a .vcf (a car, a helicopter, a gun emplacement) with a vehicle
    /// class id (1, 8, 9: a .vcf placed with a scenery class's id is never made, <see cref="Placement.Refused"/>), not one of its keywords (spawn, regen and check go into tables). The player's flag (0x10) is left out: the
    /// melee builds the player at a spawn point, and the original would load such a placement as a second copy of the player's car
    /// (no stock or community arena has one).
    /// </summary>
    public static bool MapVehicle(Placement p) =>
        p.Definition?.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) == true && !p.Refused && !p.Object.IsPlayer && !MeleeKeyword(p.Object.Name);

    /// <summary>The object loader's melee names, after a leading '#': "spawn" and "check" (prefixes of 5) and "regen".</summary>
    internal static bool MeleeKeyword(string name)
    {
        var n = name.TrimStart('#');
        return n.StartsWith("spawn", StringComparison.OrdinalIgnoreCase) || n.StartsWith("check", StringComparison.OrdinalIgnoreCase)
            || n.Equals("regen", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A melee's game, when the mission was set up as one.</summary>
    public MeleeGame? Melee { get; init; }

    /// <summary>
    /// The human players' cars by seat (the player's first): a co-op mission's every seat, else the player's alone.
    /// Each takes a <see cref="Session.SimSession.AddDriver"/> in seat order.
    /// </summary>
    public IReadOnlyList<Vehicle> Humans { get; init; } = [];

    /// <param name="melee">A melee's roster (the opponents' cars, or a network melee's AI fill): the mission is set up as a melee.</param>
    /// <param name="meleeRules">The melee's kind; a network melee builds no player's car, its players join with <see cref="MeleeGame.AddPlayer"/>.</param>
    /// <param name="seed">The session's seed for what is not the game's rand stream (the poetry decks).</param>
    /// <param name="coop">
    /// A co-op story mission (docs/multiplayer.md "Co-op"): the player placement's car is seat 0's, each other seat's car
    /// stands in formation beside and behind it, every one a human (<see cref="SimWorld.Humans"/>), and the script's
    /// player is the group (<see cref="ScriptHost.Coop"/>). Null for single player; ignored for a melee.
    /// </param>
    /// <summary>
    /// Smooth Terrain's integer ground for a world: the one of <paramref name="hash"/> (a network client's: the host's) if this machine has
    /// it, else its own
    /// (<see cref="GroundStore.Local"/>: keyed by the surface's bake key, so a map's grid is built once and read back after; the surface itself
    /// is only made if the grid has to be built); null for a map too big to hold at once, whose cars drive on the float drawn ground.
    /// </summary>
    public static GroundGrid? GroundGridFor(MissionWorld w, byte[]? hash = null)
    {
        if (w.Terrain.Huge || GroundStore.Off) return null;
        if (hash is not null && GroundStore.Open(hash, w.Terrain) is { } host) return host;
        try
        {
            // the game's surface (the drawing's, with its bake key), else the inputs' key and the surface made from them only if needed
            if (w.ModernSurfaceSource?.Invoke() is { } drawn) return GroundStore.Local((drawn as IMapSurface)?.Key, w.Terrain, () => drawn);
            var inputs = ModernTerrain.Of(w, smooth: true);
            return GroundStore.Local(inputs.CacheKey(), w.Terrain, inputs.Surface);
        }
        catch (Exception e) when (e is InvalidOperationException or AggregateException { InnerException: InvalidOperationException })
        {
            // a map the grid cannot be made of (no tiles, a surface that moves points in plan): its cars drive on the float drawn
            // ground, as a map too big for one's
            GroundStore.Log?.Invoke($"ground grid: none for this map ({e.GetBaseException().Message})");
            return null;
        }
    }

    public static MissionSetup Build(AssetVfs vfs, MissionWorld w, ModelAssembler asm, string? requested = null,
        System.Numerics.Vector3 origin = default, bool script = true, CrtRand? rand = null, IReadOnlyList<string>? melee = null,
        MeleeRules? meleeRules = null, int seed = 1, CoopSetup? coop = null, bool smoothTerrain = false)
    {
        if (melee is not null) coop = null;
        var carFiles = new CarFiles(vfs);   // the mission's car files, for the cars built again in play (VehicleFactory reads through it)
        using var loading = carFiles.Use();   // the load's own reads fill it, so the first respawn of a car reads no archive either
        if (coop is not null && (coop.Cars.Count is < 1 or > 8)) throw new ArgumentOutOfRangeException(nameof(coop), "a co-op game has 1 to 8 humans");
        if (coop?.Cars[0] is { Length: > 0 } seat0) requested = seat0;
        bool network = melee is not null && meleeRules?.Network == true;
        var settings = WorldSettings.Read(w.Mission);
        var surfaces = settings is null ? Enumerable.Repeat(new Surface(1.9f, 0.03f, 0, 0, 0), 8).ToArray() : TerrainGround.ReadSurfaces(settings);
        // past the map's tiles: the outside ground (the one the drawing reads too), the same on every machine
        var terrain = new TerrainGround(w.Terrain, surfaces, w.Outside)
        {
            // Smooth Terrain: the modern look's surface (the drawing's own when the game gives it, MissionWorld.ModernSurfaceSource), made when first turned on
            DrawnSource = () => w.ModernSurfaceSource?.Invoke() is { } drawn ? DrawnGround.For(drawn, w.Terrain) : new DrawnGround(TerrainSurface.ForWorld(w), w.Terrain),
            // ... as integers (GroundGrid): the host's when this is a network client, else this machine's own, built once a map and kept
            GridSource = hash => GroundGridFor(w, hash ?? w.GroundHash),
        };
        var statics = new StaticWorld();
        var staticOf = new Dictionary<Placement, StaticObject>();
        var classes = new Dictionary<string, Func<string, uint>>(StringComparer.OrdinalIgnoreCase);
        var types = new Dictionary<string, Func<string, uint>>(StringComparer.OrdinalIgnoreCase);
        var structures = new Dictionary<string, StructureDef>(StringComparer.OrdinalIgnoreCase);
        var destroyedAsm = new ModelAssembler(vfs) { Destroyed = true };
        var flagBases = new Dictionary<Placement, CtfBase>();
        // every placement stands on the terrain (the original's scene loader with its ground flag, from the ODEF loader),
        // the vehicle types 1, 8 and 9 included: a gun emplacement's collider stands where its model does
        foreach (var (p, type) in w.Placements.Select(p => (p, p.Object.ObjectType)))
        {
            if (p.Definition is null || p.Refused || !StaticWorld.Collides(type)) continue;
            // outside a CTF game the flags are not there at all (the object loader drops a1flag*)
            if (melee is not null && IsFlagPlacement(p) && meleeRules?.Kind != MeleeKind.Ctf) continue;
            var sd = structures.TryGetValue(p.Definition, out var known) ? known : structures[p.Definition] = StructureInfo(vfs, p.Definition);
            var (nodes, nodeIndex) = sd.Instance();
            if (asm.Assemble(p.Definition) is { } m && statics.Add(p.Object.Name, type, p.Object.Rotation, w.GroundedPosition(p), m,
                    classes.TryGetValue(p.Definition, out var nc) ? nc : classes[p.Definition] = NodeClasses(vfs, p.Definition),
                    types.TryGetValue(p.Definition, out var nt) ? nt : types[p.Definition] = NodeTypes(vfs, p.Definition),
                    nodeIndex, (i, b) => nodes[i].Base ??= b, NodeSpheres(vfs, p.Definition), SignPart(nodes, nodeIndex)) is { } so)
            {
                staticOf[p] = so;
                so.Nodes.AddRange(nodes);
                so.OrderSurfaces();
                so.InitGateRoot();
                // a gate's slide in the world: the record's offset through its node's transform to the model and the placement
                var place = Affine.FromEngine(p.Object.Rotation, w.GroundedPosition(p));
                foreach (var part in m.Parts)
                    if (nodeIndex(part.NodeName) is var gi and >= 0 && nodes[gi].Gate is { } gate && nodes[gi].Name.Equals(part.NodeName, StringComparison.OrdinalIgnoreCase))
                        gate.World = place.Rotate(part.ToModel.Rotate(gate.Offset));
                so.Explosion = sd.Explosion;
                so.Sound = sd.Sound;
                if (melee is not null && IsFlagPlacement(p) && FlagBase(p, m, types[p.Definition], classes[p.Definition], NodeSpheres(vfs, p.Definition), place, so) is { } fb)
                    flagBases[p] = fb;
                if (sd.Marker is { } mk) so.Marker = Affine.FromEngine(p.Object.Rotation, w.GroundedPosition(p)).Apply(mk.Apply(System.Numerics.Vector3.Zero));
                // what it leaves when destroyed: the 'A' geometry, if any, whatever the placement's type (a dead
                // type-3 node gives the car no response: StaticObject.Unfelt, by the node's own type)
                if ((type != 4 || nodes.Exists(n => !n.Sign)) && destroyedAsm.Assemble(p.Definition) is { } dm
                    && !dm.Parts.Select(x => x.NodeName).SequenceEqual(m.Parts.Select(x => x.NodeName)))
                    so.Remains = StaticWorld.Build(p.Object.Name, type, p.Object.Rotation, w.GroundedPosition(p), dm, classes[p.Definition], types[p.Definition], nodeIndex, nodeSphere: NodeSpheres(vfs, p.Definition), signPart: SignPart(nodes, nodeIndex));
            }
        }
        var linksOf = new Dictionary<StaticObject, IReadOnlyList<Placement>>();
        foreach (var line in w.LinePlacements.GroupBy(p => p.Line))
        {
            var links = line.OrderBy(p => p.Link).ToList();
            var first = links[0];
            uint type = first.Object.ObjectType;
            if (first.Definition is not { } ldef || first.Refused || !StaticWorld.Collides(type)) continue;
            var sd = structures.TryGetValue(ldef, out var lknown) ? lknown : structures[ldef] = StructureInfo(vfs, ldef);
            foreach (var (o, group) in LineRoots(links, type, sd, asm, destroyedAsm, classes.TryGetValue(ldef, out var lc) ? lc : classes[ldef] = NodeClasses(vfs, ldef)))
            {
                statics.Objects.Add(o);
                staticOf[group[0]] = o;
                linksOf[o] = group;
            }
        }
        var ground = new WorldGround(terrain, statics);
        rand ??= new CrtRand(1);
        var world = new SimWorld(ground, rand) { SmoothTerrain = smoothTerrain };   // before the cars are stood on the ground

        static bool IsCar(string? d) => d?.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) == true;
        // a .vcf placement the loader makes as a vehicle: one of a vehicle class (Placement.Refused); a car placed with a sign's or
        // a building's class id opens its name's .sdf and is never made
        static bool CarPlacement(Placement p) => !p.Refused && IsCar(p.Definition);
        var def = string.IsNullOrEmpty(requested) ? null : requested.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) ? requested : requested + ".vcf";
        // a melee builds its own cars (the melee flag): the player from a placement of its own, team 1 (0x10010)
        // the requested car (a trip's or a scenario's vehscn.vcf) takes the player's placement's place
        var at = melee is not null ? null : w.Placements.FirstOrDefault(p => p.Object.IsPlayer && CarPlacement(p))
                 ?? w.Placements.FirstOrDefault(p => p.Object.Name.Equals("spawn", StringComparison.OrdinalIgnoreCase))
                 ?? w.Placements.FirstOrDefault(p => def is not null && CarPlacement(p) && string.Equals(p.Definition, def, StringComparison.OrdinalIgnoreCase))
                 ?? w.Placements.FirstOrDefault(CarPlacement);
        // no car from the shell: the original seeds vppirna1 at start-up and never loads the mission's own car for the player;
        // a co-op game's "Mission's own car" (seat 0 without a car) is the placement's, as the lobby offers it
        def ??= coop is not null && IsCar(at?.Definition) ? at!.Definition! : "vppirna1.vcf";
        at ??= new Placement(new PlacedObject(def, 0x10, [1, 0, 0, 0, 1, 0, 0, 0, 1], origin, new byte[0x64]), def);

        // a melee arena's own vehicles (cars, helicopters, gun emplacements) are made by the object loader as a mission's are,
        // after the player's car (a network melee's players join later): MapVehicle
        var order = network ? w.Placements.Where(MapVehicle).ToList()
            : melee is not null ? w.Placements.Where(MapVehicle).Prepend(at).ToList()
            : w.Placements.Where(p => CarPlacement(p) && p != at).Prepend(at).ToList();
        var cars = new List<(Placement, string, Vehicle)>();
        var byPlacement = new Dictionary<Placement, Vehicle>();
        foreach (var p in order)
        {
            var carDef = p == at ? def : p.Definition!;
            if (asm.Assemble(carDef) is null) continue;
            // the car the shell gave (a trip's or a scenario's) sounds as its body; the mission's own cars as their files say
            var v = VehicleFactory.Create(vfs, carDef, meleeBrakes: melee is not null, bodySound: p == at && requested is { Length: > 0 });
            v.Rot = Rows.FromEngine(p.Object.Rotation);
            var pos = p.Object.Position;
            // the class is the .vdf's (the player's car sits on a type-1 placement whatever it is)
            // the loader creates every placement on the terrain (bilinear at its origin), whatever its file y:
            // a helicopter's (class 9) post-load only lifts it to the terrain if below, an emplacement's (class 8) sets
            // no height and its class update is empty, so both stay there
            pos.Y = v.ObjectClass switch
            {
                8 or 9 => terrain.Height(pos.X, pos.Z),
                _ => ground.Query(pos.X, pos.Y + 2, pos.Z).Height,
            };
            v.Pos = new Double3(pos.X, pos.Y, pos.Z);
            VehicleStep.PrimeWheels(v, ground);
            world.Vehicles.Add(v);
            byPlacement[p] = v;
            cars.Add((p, carDef, v));
            if (p == at) world.Player = v;
        }

        // co-op: the other seats' cars, built as the player's (the shell's car, its body's sounds) and stood beside it
        var seatCars = new List<(string Def, Vehicle Car)>();
        // the script's paths, which the formation keeps off (its cars are about to drive them)
        List<IReadOnlyList<System.Numerics.Vector3>>? coopPaths = null;
        if (coop is not null && world.Player is { } lead)
        {
            world.Coop = true;
            coopPaths = script ? w.Mission.ReadFsmProgram()?.Paths.Select(x => (IReadOnlyList<System.Numerics.Vector3>)x.Points).ToList() : null;
            seatCars.Add((def, lead));
            for (int k = 1; k < coop.Cars.Count; k++)
            {
                var carDef = coop.Cars[k] is { Length: > 0 } c ? (c.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) ? c : c + ".vcf") : def;
                if (asm.Assemble(carDef) is null) throw new FileNotFoundException($"co-op seat {k}: no car {carDef}");
                var v = VehicleFactory.Create(vfs, carDef, bodySound: true);
                VehicleFactory.AddDriverHandguns(vfs, carDef, v);   // the server has no cockpit to fit them (as a network melee's)
                v.Rot = lead.Rot;
                v.Pos = SpawnSpace.Beside(world, lead, v, coopPaths);
                VehicleStep.PrimeWheels(v, ground);
                world.Vehicles.Add(v);
                world.Humans.Add(v);
                cars.Add((at, carDef, v));
                seatCars.Add((carDef, v));
            }
        }

        var entities = new List<Entity>();
        foreach (var p in w.Placements)
        {
            var o = p.Object;
            if (p.Refused) continue;   // never made: the script's handle for it is null
            var e = new Entity(o.Name, o.Raw.Length >= 8 ? o.Raw[..8] : [], o.ObjectType, o.ObjectFlags)
            {
                Vehicle = byPlacement.GetValueOrDefault(p),
                StaticPosition = o.Position,
                StaticRot = Rows.FromEngine(o.Rotation),
            };
            entities.Add(e);
            if (staticOf.TryGetValue(p, out var so)) { so.Owner = e; e.Static = so; }
        }
        if (!w.Placements.Contains(at) && byPlacement.TryGetValue(at, out var pv))
            entities.Add(new Entity(at.Object.Name, [], 1, 0x10010) { Vehicle = pv });
        // the other seats: the player's object flags (the player bit, team 1), no placement of their own
        for (int k = 1; k < seatCars.Count; k++)
            entities.Add(new Entity($"coop{k}", [], 1, 0x10010) { Vehicle = seatCars[k].Car });

        ObjectiveText? text = null;
        if (settings?.Text is { Length: > 0 } npt && vfs.TryRead(npt.Contains('.') ? npt : npt + ".npt") is { } bytes)
            text = ObjectiveText.Parse(System.Text.Encoding.Latin1.GetString(bytes));
        MissionScript? ms = null;
        var lengths = new Dictionary<string, float?>(StringComparer.OrdinalIgnoreCase);
        float? Length(string name)
        {
            if (!lengths.TryGetValue(name, out var l)) lengths[name] = l = SoundFiles.Read(vfs, name)?.Seconds;
            return l;
        }
        // Nitro's poetry key makes the driver of the mission say a line of their own (Poetry)
        int nitroDriver = vfs.Install.IsNitro ? I76.Formats.Vfs.GameInstall.DriverVariant(w.Mission.Name, true) : 0;
        // (Groove has none in the Nitro Pack: with Interstate '76 on the machine he says his I76 kill lines)
        bool i76Lines = nitroDriver == 1 && I76.Formats.Audio.CompanionSounds.Available;
        bool night = settings is not null && !Lighting.ForHour(settings.Hour).IsDay;
        MeleeGame? game = null;
        if (melee is not null)
        {
            var host = new ScriptHost(world, entities, new Objectives(text ?? new ObjectiveText([], [])), Length) { Tactics = I76.Formats.Exe.TacticsTable.For(vfs.Install) };
            game = new MeleeGame
            {
                World = world, Host = host, Rand = rand, Roster = melee, PlayerCar = def, Rules = meleeRules ?? MeleeRules.SinglePlayer,
                // the arena's own cars and helicopters, in load order: the AI's list takes them as the object loader makes them (a gun
                // emplacement is not on it)
                MapCars = [.. entities.Where(e => e.Vehicle is { ObjectClass: not 8 } v && v != world.Player && byPlacement.ContainsValue(v))],
                // the load: the car with its damage state; the opponents have no specials (SPEC 0 three times)
                Build = (vcf, player) =>
                {
                    using var cached = carFiles.Use();   // a respawn mid-tick reads the files the load read
                    var v = VehicleFactory.Create(vfs, vcf, meleeBrakes: true, bodySound: true, specials: player);
                    if (v.ObjectClass == 9) HeliStep.Setup(v, player, network);   // a hidden helicopter flown in a network melee
                    else if (v.Build is { } b) v.Health = I76.Sim.Damage.VehicleDamage.Create(v, b, player, rand, network);
                    if (player) VehicleFactory.AddDriverHandguns(vfs, vcf, v);   // the game fits the player's own at the cockpit; a network car has none
                    if (night) v.Flags |= VehicleFlags.Lights;
                    return v;
                },
            };
            LoadMeleePoints(game, w.Placements, p => flagBases.TryGetValue(p, out var b) ? b : null);
            ms = new MissionScript(null, host, rand, seed, nitroDriver, i76Lines) { Melee = game };
        }
        else if (script && w.Mission.ReadFsmProgram() is { Code.Length: > 0 } program)
        {
            var host = new ScriptHost(world, entities, new Objectives(text ?? new ObjectiveText([], [])), Length) { Tactics = I76.Formats.Exe.TacticsTable.For(vfs.Install) };
            // the human group before the script: the VM finds the group's actor slots and the per-human routines as it is made
            if (seatCars.Count > 0)
            {
                var seats = new List<CoopSeat>();
                for (int k = 0; k < seatCars.Count; k++)
                    seats.Add(new CoopSeat { Index = k, Entity = host.Of(seatCars[k].Car)!, CarFile = seatCars[k].Def });
                bool shellCar = requested is { Length: > 0 };
                host.Coop = new CoopGroup(seats, coop!.RespawnDelay, (vcf, seat) =>
                {
                    // a respawn's car: as the seat's first (the damage state, a helicopter's block, the handguns, the night's lights)
                    using var cached = carFiles.Use();
                    var v = VehicleFactory.Create(vfs, vcf, bodySound: seat > 0 || shellCar);
                    if (v.ObjectClass == 9) HeliStep.Setup(v, true);
                    else if (v.Build is { } b) v.Health = I76.Sim.Damage.VehicleDamage.Create(v, b, true, rand);
                    if (seat > 0) VehicleFactory.AddDriverHandguns(vfs, vcf, v);
                    if (night) v.Flags |= VehicleFlags.Lights;
                    return v;
                })
                {
                    Paths = coopPaths, ExtraEnemies = System.Math.Clamp(coop.ExtraEnemies, 0, CoopSetup.MaxExtraEnemies), RollingStart = coop.RollingStart,
                    // Co-op Scaling's copy of an enemy car: as the mission's own cars are built (an AI car's damage state, the night's lights)
                    BuildEnemy = vcf =>
                    {
                        using var cached = carFiles.Use();
                        var v = VehicleFactory.Create(vfs, vcf);
                        if (v.Build is { } b) v.Health = I76.Sim.Damage.VehicleDamage.Create(v, b, false, rand);
                        if (night) v.Flags |= VehicleFlags.Lights;
                        return v;
                    },
                };
            }
            ms = new MissionScript(program, host, rand, seed, nitroDriver, i76Lines);
            MarkTaurus(ms.Vm!.Actors);
            host.FindKeyCars(w.Mission.FsmPayload(), ms.Vm, w.Mission.Name);
        }
        // the explosion templates in the original's load order (the first file with a key keeps it): the startup three, then
        // each scenery object's SDFC file in ODEF order, then the LDEF links'. Weapon effects register as first used; no
        // stock weapon effect shares a key with another file.
        var effects = new Weapons.EffectTemplates(vfs.TryRead);
        effects.Register(Weapons.EffectTemplates.Preloaded);
        var sdfcs = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in w.Placements.Concat(w.LinePlacements))
            if (p.Definition is { } sdf && sdf.EndsWith(".sdf", StringComparison.OrdinalIgnoreCase))
            {
                if (!sdfcs.TryGetValue(sdf, out var fx)) sdfcs[sdf] = fx = vfs.TryRead(sdf) is { } d ? SdfcExplosion(new Formats.Bwd2.Bwd2File(d)) : null;
                if (fx is not null) _ = effects[fx];
            }
        var combat = new Weapons.Combat(world, n => effects[n]);
        var teamOf = entities.Where(e => e.Vehicle is not null).ToDictionary(e => e.Vehicle!, e => e.Team);
        combat.MeleeActive = melee is not null;
        combat.NetSession = network;
        world.Step.NetSession = network;
        combat.NitroRules = vfs.Install.IsNitro;
        combat.FreeForAll = network && meleeRules?.TeamPlay != true;
        combat.Team = v => teamOf.TryGetValue(v, out var t) ? t : ms?.Host.Of(v)?.Team ?? 0;
        if (ms is not null) { ms.Combat = combat; ms.Host.Combat = combat; ms.Host.Roads = Ai.RoadNetwork.Build(w.Mission, (x, z) => terrain.OriginalHeight(x, z)); }   // road points: the drawn ground is within 4 cm there
        // each car's damage state, in load order (the original draws one rand() per special)
        foreach (var (p, _, v) in cars)
            if (v.Build is { } b && v.ObjectClass is not (8 or 9)) v.Health = I76.Sim.Damage.VehicleDamage.Create(v, b, world.IsPlayerSide(v), rand);
        // the ctor's initial lights: on under a night preset
        if (settings is not null && !Lighting.ForHour(settings.Hour).IsDay)
            foreach (var (_, _, v) in cars) v.Flags |= VehicleFlags.Lights;
        // helicopters: the helicopter's creation's block and flags 0x81 (engine on, landed),
        // The helicopter's post-load's pool from the front armour; no car damage state (and none of its rand() draws)
        foreach (var (p, _, v) in cars)
            if (v.ObjectClass == 9)
            {
                HeliStep.Setup(v, world.IsPlayerSide(v), network);   // a network session's post-load: in the air, 20 up
            }
        // gun emplacements: the emplacement's creation's block, no car damage state; the
        // placement's static collider is theirs (a type-2-like per-node box collider), and when they die it keeps
        // the burnt state-3 geometry (the zones' state 3, the gun hidden)
        var wreckAsm = new ModelAssembler(vfs) { Wrecked = true };
        foreach (var (p, gunDef, v) in cars)
            if (v.ObjectClass == 8 && p != at)
            {
                v.Emplacement = new EmplacementState();
                // its collider record is the hierarchy's (its bounds' centre and radius), not a COLP box, which
                // type 8 skips: the box is set to the model's bounds, for its centre and radius (brackets, the aim point)
                if (asm.Assemble(gunDef) is { } gm && gm.Parts.SelectMany(x => x.Mesh.Vertices.Select(x.ToModel.Apply)).ToList() is { Count: > 0 } pts)
                {
                    var lo = pts.Aggregate(DetMath.Min); var hi = pts.Aggregate(DetMath.Max);
                    v.BoxX = [lo.X, lo.X, hi.X, hi.X]; v.BoxY = [lo.Y, lo.Y, hi.Y, hi.Y]; v.BoxZ = [lo.Z, lo.Z, hi.Z, hi.Z];
                }
                if (staticOf.TryGetValue(p, out var so))
                {
                    so.Vehicle = v;
                    v.Emplacement.Collider = so;
                    if (wreckAsm.Assemble(gunDef) is { } wm)
                    {
                        var burnt = new AssembledModel { Definition = wm.Definition, Kind = wm.Kind, ObjectCode = wm.ObjectCode };
                        burnt.Parts.AddRange(wm.Parts.Where(x => !wm.GizmoOf.ContainsKey(x)));
                        so.Remains = StaticWorld.Build(p.Object.Name, 8, p.Object.Rotation, w.GroundedPosition(p), burnt);
                    }
                }
            }
        var damage = new I76.Sim.Damage.DamageModel(world, combat);
        if (coop is not null && seatCars.Count > 0) damage.CoopDamageFactor = coop.DamageFactor;
        if (ms is not null)
        {
            var host = ms.Host;
            host.Damage = damage;
            damage.Killed += v => { if (host.Of(v) is { } e) host.Died(e); };
            if (host.Escorted.Count > 0) damage.Spared = host.SparedByEscort;
            if (game is not null) { damage.KilledBy += game.Credit; game.Explode = damage.Destroy; }
            damage.Recorded += (victim, attacker, kind, mask) =>
            {
                if (host.Of(victim) is not { } ve || host.Of(attacker) is not { } ae) return;
                host.RecordDamage(ve, ae, kind switch
                {
                    I76.Sim.Damage.DamageKind.Collision => ScriptHost.Hit.Ram,
                    I76.Sim.Damage.DamageKind.Round or I76.Sim.Damage.DamageKind.Explosion => ScriptHost.Hit.Shot,
                    _ => ScriptHost.Hit.Attacked,
                });
            };
        }
        return new MissionSetup { Humans = seatCars.Count > 0 ? seatCars.Select(x => x.Car).ToList() : world.Player is { } hp ? [hp] : [], Melee = game, PlacementOf = staticOf.ToDictionary(kv => kv.Value, kv => kv.Key), LinksOf = linksOf, Damage = damage, Combat = combat, World = world, Statics = statics, Ground = ground, Cars = cars, Entities = entities, Script = ms, ObjectiveText = text };
    }

    /// <summary>
    /// The Taurus car: the object the script's actor labelled "taurus" (in any case) names takes load-based cornering
    /// when it is a car (class 1), as the original sets it once the mission is read, whatever the play options say. The
    /// flag picks the cornering law, the AI's planned cornering limit and the steering-slide threshold, and outside a
    /// network game a car resting on its roof is put back on its wheels instead of wrecked. Nothing else decides it (not
    /// the car file, the team or the car's name); in T05 the label names a wreck, which is not a car. With more than one
    /// actor so labelled the last one is the Taurus, as the original keeps the last match. Returns the car flagged, or null.
    /// </summary>
    public static Vehicle? MarkTaurus(IEnumerable<(string Label, byte[] Id, object? Handle)> actors)
    {
        object? taurus = null;
        foreach (var (label, _, handle) in actors)
            if (label.Equals("taurus", StringComparison.OrdinalIgnoreCase)) taurus = handle;
        if (taurus is not Entity { Vehicle: { ObjectClass: 1 } v }) return null;
        v.Flags |= VehicleFlags.LoadBasedCornering;
        return v;
    }

    /// <summary>
    /// A CTF flag's base from its model (<see cref="CtfBase"/>): the part of node type 0x5b (the disc, its finest detail),
    /// its sphere (centre and radius) and collider class, raised 0.1 m as the flag is when it loads, and the whole model's
    /// bounding sphere; each from the placement's own position. Null for a model without such a part (a stock flag's base then).
    /// </summary>
    private static CtfBase? FlagBase(Placement p, AssembledModel m, Func<string, uint> types, Func<string, uint> classes,
        Func<string, (System.Numerics.Vector3 Centre, float Radius)?> spheres, Affine place, StaticObject so)
    {
        if (m.Parts.FirstOrDefault(x => types(x.NodeName) == 0x5b) is not { } part || spheres(part.NodeName) is not var (centre, radius)) return null;
        var home = new System.Numerics.Vector3(p.Object.Position.X, p.Object.Position.Y, p.Object.Position.Z);
        var lift = new System.Numerics.Vector3(0, 0.1f, 0);
        System.Numerics.Vector3 At(System.Numerics.Vector3 local) => place.Apply(part.ToModel.Apply(local) + lift) - home;
        return new CtfBase(At(System.Numerics.Vector3.Zero), At(centre), radius, radius * (classes(part.NodeName) == 0x5000 ? 0.75f : 1f),
            so.Centre - home, so.BoundRadius);
    }

    /// <summary>An a1flagN placement (the CTF flag), class 2 or 3.</summary>
    private static bool IsFlagPlacement(Placement p) =>
        p.Object.ObjectType is 2 or 3 && p.Object.Name.TrimStart('#').StartsWith("a1flag", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The object loader's melee rules, after a
    /// leading '#' is stripped: "spawn" (a prefix of 5, case-blind) a spawn point, in CTF
    /// into the table of team N−1 (0–4, else 0); "regen" a regen pad; "check" (a
    /// prefix) checkpoint N, check99 the finish; a1flagN a CTF flag. None of them is an object.
    /// </summary>
    internal static void LoadMeleePoints(MeleeGame game, IEnumerable<Placement> placements, Func<Placement, CtfBase?>? flagBases = null)
    {
        bool ctf = game.Rules.Kind == MeleeKind.Ctf;
        if (ctf) game.Ctf = new CtfGame();
        foreach (var p in placements)
        {
            string name = p.Object.Name.TrimStart('#');
            var pos = new Double3(p.Object.Position.X, p.Object.Position.Y, p.Object.Position.Z);
            if (p.Object.ObjectType == 1)
            {
                if (name.StartsWith("spawn", StringComparison.OrdinalIgnoreCase))
                {
                    var spot = new MeleeGame.Spot(Rows.FromEngine(p.Object.Rotation), pos);
                    int table = 0;
                    if (ctf)
                    {
                        // sscanf("spawn%d") minus 1: a team table 0–4, anything else 0
                        table = int.TryParse(name[5..], out int n) && n - 1 is >= 0 and <= 4 ? n - 1 : 0;
                        if (game.TeamSpawns[table].Count < 64) game.TeamSpawns[table].Add(spot);
                    }
                    else if (game.Spawns.Count < 64) game.Spawns.Add(spot);
                }
                else if (name.Equals("regen", StringComparison.OrdinalIgnoreCase)) game.Regens.Add(new MeleeGame.Spot(Rows.FromEngine(p.Object.Rotation), pos));
                else if (name.StartsWith("check", StringComparison.OrdinalIgnoreCase) && int.TryParse(name[5..], out int cn) && cn is >= 1 and <= 99)
                    game.Checkpoints[cn] = pos;
            }
        }
        // a CTF game's flags, by number: only the teams that play (2–4) keep theirs in the table, the rest never have a member
        if (ctf)
            foreach (var (p, n) in CtfFlagPlacements(placements))
                game.Ctf!.AddFlag(n, new Double3(p.Object.Position.X, p.Object.Position.Y, p.Object.Position.Z), flagBases?.Invoke(p));
    }

    /// <summary>
    /// A CTF arena's flags (a1flagN placements, '#' stripped) with their numbers, in the order of the CTF game's flags
    /// (<see cref="CtfGame.Flags"/>, and so of the snapshots' flags): by number, those of one number as placed.
    /// </summary>
    public static List<(Placement Placement, int Number)> CtfFlagPlacements(IEnumerable<Placement> placements) =>
        [.. placements.Where(IsFlagPlacement)
            .Select(p => (p, ok: int.TryParse(p.Object.Name.TrimStart('#')[6..], out int n), n))
            .Where(x => x.ok).Select(x => (x.p, x.n)).OrderBy(x => x.n)];
}
