using System.Numerics;
using I76.Formats.Assembly;
using I76.Sim.Terrain;
using I76.Sim.Math;
using I76.Formats;

namespace I76.Sim.Collision;

/// <summary>A convex polygon in world space: outward normal n, plane n·p + d = 0.</summary>
public sealed record Poly(Vector3 N, float D, Vector3[] V)
{
    /// <summary>The structure node it belongs to (<see cref="StaticObject.Nodes"/>), or −1 for the placement's root.</summary>
    public int Node { get; init; } = -1;
}

/// <summary>
/// One node of a structure (an SGEO record with isRoot 0): its own
/// hit points (from the record for types 2, 3, 4, 0xb and 0xc, else the class-2
/// constructor's 400), type, flags and
/// parent, −1 when that is the placement's root.
/// </summary>
public sealed class StructureNode
{
    public required string Name { get; init; }
    public int Parent { get; init; } = -1;
    public uint Type { get; init; }
    public uint Flags { get; init; }
    public int Hp, MaxHp;
    /// <summary>Flag 0x200 on the node.</summary>
    public bool Destroyed;
    /// <summary>The bottom of its geometry's bounds, in the world: where its explosion and chunks start (the corners of its bounds averaged). Null without geometry, which throws no chunks.</summary>
    public Vector3? Base { get; set; }
    /// <summary>Its own death explosion, by its flags (0x400000 x1_bldx1, 0x800000 x1_cars1); never for type 3.</summary>
    public string? Explosion => Type == 3 ? null : (Flags & 0x400000) != 0 ? "x1_bldx1" : (Flags & 0x800000) != 0 ? "x1_cars1" : null;
    /// <summary>The slot it goes to: the structure slot takes 2, 3, 0xb, 0xc and 0x5c, 4 is the sign's.</summary>
    public bool Damageable => Type is 2 or 3 or 0xb or 0xc or 0x5c;
    /// <summary>
    /// A gate (7) or a spinner (10): its own slot, with its record's HP, any packet. Its death swaps it and its subtree
    /// to their destroyed look (every stock door and spinner: nothing), flags the root if it is a direct child (no marker
    /// explosion), and throws no chunks.
    /// </summary>
    public bool GateSlot => Type is 7 or 10 && !Stripped;
    /// <summary>
    /// The type-7 node whose block a Gate-class root took (<see cref="StaticObject.InitGateRoot"/>): it has no slot of its
    /// own any more, so rounds and rams do it nothing. It still slides with triggerGate.
    /// </summary>
    public bool Stripped { get; set; }
    /// <summary>
    /// A type-4 node, whatever its placement's type (Nitro p12's and S01's swend_1 barriers, N28's sdtrn_1): a car
    /// passes through it (the original skips it) and its hit goes to the sign slot, which throws the whole placement.
    /// </summary>
    public bool Sign => Type == 4;
    /// <summary>Its destroyed slot has geometry (an 'A' twin): a dead node keeps a collider, else its class drops to none.</summary>
    public bool Wreck { get; init; }
    /// <summary>A type-7 node's slide (<see cref="GateMotion"/>), null for every other node.</summary>
    public GateMotion? Gate { get; set; }
    /// <summary>
    /// Its place in the original's walk of the tree for a car's contact (<see cref="Order"/>): from 1, the root being 0.
    /// 0 for every node of a structure made without it, which then meets a car at its nearest node.
    /// </summary>
    public int Walk { get; init; }

    /// <summary>
    /// The walk the original's car-against-scenery test makes of a placement's tree, each node's place in it from 1: each
    /// node before its children, a node's children last record first (the loader prepends them). A car's contact with the
    /// placement is the first node in this order that it touches: a fallen water tower's legs, walked before its tank,
    /// decide the contact wherever the tank is touched too.
    /// </summary>
    public static int[] Order(IReadOnlyList<int> parents)
    {
        var rank = new int[parents.Count];
        int next = 1;
        void Visit(int parent, int depth)
        {
            if (depth > 64) return;
            for (int c = parents.Count - 1; c >= 0; c--)
                if (parents[c] == parent && c != parent) { rank[c] = next++; Visit(c, depth + 1); }
        }
        Visit(-1, 0);
        return rank;
    }
}

/// <summary>
/// A gate: a type-7 node that slides between where it was placed and a point
/// beside it when the script's triggerGate says.
/// The original's scene loader hands the record's offset and time
/// to the gate; its init takes the placed spot
/// as A and the offset through the node's own transform as B, and stores
/// 1 / time. Its pass-A tick, while the gate is idle, moves each axis
/// by dt / time of what is left (all the way when that is outside 0..0.95),
/// and within 0.2 of B on every axis puts it there, marks the gate done and swaps A and
/// B, so the next trigger takes it back. A trigger while it moves does nothing.
/// </summary>
public sealed class GateMotion
{
    /// <summary>The record's offset, in the node's own frame.</summary>
    public required Vector3 Offset { get; init; }
    /// <summary>B − A in the node's parent frame (the node's rotation times the offset): the 0.2 test is on its axes.</summary>
    public required Vector3 Delta { get; init; }
    /// <summary>B − A in the world.</summary>
    public Vector3 World { get; set; }
    /// <summary>1 / the record's time, per second.</summary>
    public required float Rate { get; init; }
    /// <summary>Where it is: 0 where it was placed, 1 at B.</summary>
    public float X;
    /// <summary>Where the next trigger sends it.</summary>
    public float Target = 1;
    /// <summary>Sliding.</summary>
    public bool Moving;

    /// <summary>triggerGate: starts the slide. False when it was sliding already.</summary>
    public bool Trigger()
    {
        if (Moving) return false;
        Moving = true;
        return true;
    }

    /// <summary>One pass-A tick. True when it moved.</summary>
    public bool Tick(float dt)
    {
        if (!Moving) return false;
        float f = dt * Rate, left = Target - X;
        X = f is >= 0 and <= 0.95f ? X + f * left : Target;
        left = System.Math.Abs(Target - X);
        // each axis also snaps once within 0.005; within 0.2 on all three it arrives
        if (System.Math.Abs(Delta.X) * left < 0.2f && System.Math.Abs(Delta.Y) * left < 0.2f && System.Math.Abs(Delta.Z) * left < 0.2f)
        {
            X = Target;
            Target = 1 - Target;
            Moving = false;
        }
        return true;
    }

    /// <summary>How far it stands from where it was placed, in the world.</summary>
    public Vector3 Shift => World * X;
}

/// <summary>One static collider: a placed scenery object.</summary>
public sealed partial class StaticObject
{
    public required string Name { get; init; }
    public required uint Type { get; init; }
    /// <summary>Where it was placed (the root's translation in the world).</summary>
    public Vector3 Origin { get; set; }
    public Vector3 Centre;
    public float Radius;
    /// <summary>Class 0x3000 nodes: the render mesh's polygons, world space.</summary>
    public List<Poly> Polys { get; } = [];
    /// <summary>Types 0xb–0xd: the upward polygons (n.y &gt; 0.4) the ground query drives on.</summary>
    public List<Poly> Surfaces { get; } = [];
    public bool IsStructure => Type is 0xb or 0xc or 0xd;
    /// <summary>Whatever the placement stands for elsewhere (a mission entity).</summary>
    public object? Owner { get; set; }
    /// <summary>A gun emplacement's collider (type 8): hits on any of its nodes go to that vehicle's damage slot, not here.</summary>
    public Vehicles.Vehicle? Vehicle { get; set; }
    /// <summary>Node flag 0x200: destroyed; it no longer collides or takes hits.</summary>
    public bool Destroyed { get; set; }
    /// <summary>
    /// The root's hit points (class-2 block +0/+4): the class-2 ctor's
    /// <see cref="RootHp"/>, which the placement keeps (the original creates
    /// it with isRoot 1). Splash hits only roots (the collider
    /// lists); rounds and rams hit the node they touch (<see cref="Nodes"/>).
    /// </summary>
    public int Hp = RootHp, MaxHp = RootHp;
    /// <summary>Blk = {400, 400, …}.</summary>
    public const int RootHp = 400;
    /// <summary>The structure's SGEO nodes; empty for a collider made without them (hits then go to the root).</summary>
    public List<StructureNode> Nodes { get; } = [];
    /// <summary>The world position of its first 0x1000000 node, where the root's explosion goes off; null without one, and then the root has none.</summary>
    public Vector3? Marker { get; set; }
    /// <summary>The session's stable id: the collider's place in the static world, from 1 (0 until a session assigns it).</summary>
    public int NetId;
    /// <summary>Type 4's sphere about Centre (0.75 × the bounding radius): the spawn spacing's, and the collider of one made without parts (<see cref="StaticWorld.AddBox"/>).</summary>
    public float SphereRadius;
    /// <summary>The collider record's radius (rec[4]): the farthest vertex from <see cref="Centre"/>, in 3D. A splash reaches what it touches.</summary>
    public float BoundRadius;
    /// <summary>The explosion it dies in: the node flags' x1_bldx1 / x1_cars1, or the SDFC explosion name; none for plain nodes.</summary>
    public string? Explosion { get; set; }
    /// <summary>The sound its marker's explosion goes with (the SDFC sound, else vexplode.wav); none without an explosion.</summary>
    public string Sound { get; set; } = "vexplode.wav";

    /// <summary>
    /// Whether the root has the structure block's explosion (class 2, 0xb and 0xc; 3 never explodes): only those read the
    /// SDFC explosion and sound. A Sign- or Gate-class root's are never set, so its marker never goes off.
    /// </summary>
    public bool RootExplodes => Type is 2 or 0xb or 0xc;

    /// <summary>
    /// The sound of an explosion that went with a death (<see cref="Damage.StructureDestroyed.Booms"/>): the marker's (−1)
    /// is the SDFC sound, a node's own explosion (n ≥ 0) vexplode.wav whatever the SDFC says (the per-node sound is the
    /// table's "null" for every stock node), as is a gate's (−2).
    /// </summary>
    public string BoomSound(int boom) => boom == -1 ? Sound : "vexplode.wav";
    /// <summary>
    /// What a destroyed structure leaves to collide with: its 'A' geometry
    /// (the grain hopper's fallen bin, a ramp, a barn's wreck). Null when it leaves nothing.
    /// A car meets none of a dead type-3 node's (<see cref="Unfelt"/>); rounds stop on all of it.
    /// </summary>
    public StaticObject? Remains { get; set; }
    /// <summary>Some of its remains are swapped in: those collide again, but take no more damage.</summary>
    public bool Collapsed { get; private set; }
    /// <summary>Counts the geometry swaps, for whatever mirrors the colliders.</summary>
    public int Revision { get; private set; }
    /// <summary>
    /// A sign as a whole (type 4, every node a sign, or made without nodes): the car passes through it and any touch
    /// knocks it off. A type-4 placement of anything else (a billboard or a building given the Sign class id) is made of
    /// its own nodes: they collide and take hits by their own types, and only what reaches the root itself (a splash,
    /// a sign node) goes to the sign's slot (measured in the original: M10's billboards, placed as type 4, are type-2
    /// nodes that stop a car and lose HP to it, and are not thrown).
    /// </summary>
    public bool SignPlacement
    {
        get
        {
            // asked for every object by every car every tick (Solid too): found again only when the node list grows (the
            // mission build fills it; a node's type never changes)
            if (_signNodes != Nodes.Count) { _sign = Type == 4 && Nodes.TrueForAll(n => n.Sign); _signNodes = Nodes.Count; }
            return _sign;
        }
    }
    private int _signNodes = -1;
    private bool _sign;

    /// <summary>
    /// Counts the changes to any placement's bounds (its centre, XZ radius, sphere radius or part spheres), in every world: the
    /// object pass's index (<see cref="ObjectIndex"/>) is built again after one. Whatever sets those must call <see cref="BoundsChanged"/>.
    /// </summary>
    internal static int BoundsEpoch;
    internal static void BoundsChanged() => Interlocked.Increment(ref BoundsEpoch);

    /// <summary>
    /// Thrown by the sign's slot (<see cref="Knock"/>): the whole placement gone from the collider lists as one tumbling
    /// piece, so nothing reaches it any more (no contact, round or splash, nor the scripts' building tests). Not the
    /// destroyed flag: the original's throw leaves the root's flags as they were, so a thrown sign is not dead to a script's
    /// isDead, and a root already flagged (a direct child died first) is still thrown (measured).
    /// </summary>
    public bool Thrown { get; set; }

    /// <summary>The same as <see cref="Thrown"/>.</summary>
    public bool Knocked => Thrown;

    /// <summary>Whether it still collides and carries cars.</summary>
    public bool Solid => !Thrown && (Nodes.Count == 0 || SignPlacement ? !Destroyed || Collapsed : Polys.Count + Boxes.Count + Spheres.Count + Surfaces.Count > 0);

    /// <summary>The whole placement's destruction geometry swap (then the rebuild): an emplacement's wreck, or a collider without nodes.</summary>
    public void Collapse()
    {
        if (Remains is not { } r || Collapsed) return;
        _uncollapsed ??= _intact ?? ([.. Polys], [.. Surfaces], [.. Boxes], [.. Spheres], [.. MeshBounds], Centre, Radius, BoundRadius);
        Polys.Clear(); Polys.AddRange(r.Polys);
        Surfaces.Clear(); Surfaces.AddRange(r.Surfaces);
        Boxes.Clear(); Boxes.AddRange(r.Boxes);
        MeshBounds.Clear(); MeshBounds.AddRange(r.MeshBounds);
        Spheres.Clear(); Spheres.AddRange(r.Spheres);
        Centre = r.Centre; Radius = r.Radius; BoundRadius = r.BoundRadius;
        Collapsed = true;
        Revision++;
        BoundsChanged();
    }

    private (Poly[] Polys, Poly[] Surfaces, NodeBox[] Boxes, NodeSphere[] Spheres, NodeBox[] MeshBounds, Vector3 Centre, float Radius, float BoundRadius)? _intact;
    /// <summary>The geometry as built, kept by the first <see cref="Collapse"/>, for a restore into the same session.</summary>
    private (Poly[] Polys, Poly[] Surfaces, NodeBox[] Boxes, NodeSphere[] Spheres, NodeBox[] MeshBounds, Vector3 Centre, float Radius, float BoundRadius)? _uncollapsed;

    /// <summary>
    /// The geometry after nodes died (and the rebuild):
    /// a live node keeps its own, a dead one takes its 'A' twin from
    /// <see cref="Remains"/>, or nothing.
    /// </summary>
    public void Refresh()
    {
        if (Nodes.Count == 0) { if (Destroyed) Collapse(); return; }
        _intact ??= ([.. Polys], [.. Surfaces], [.. Boxes], [.. Spheres], [.. MeshBounds], Centre, Radius, BoundRadius);
        bool Alive(int n) => n < 0 ? !Destroyed : !Nodes[n].Destroyed;
        bool Dead(int n) => n < 0 ? Destroyed : Nodes[n].Destroyed;
        Polys.Clear(); Surfaces.Clear(); Boxes.Clear(); Spheres.Clear(); MeshBounds.Clear();
        Polys.AddRange(_intact.Value.Polys.Where(p => Alive(p.Node)).Select(Moved));
        Surfaces.AddRange(_intact.Value.Surfaces.Where(p => Alive(p.Node)).Select(Moved));
        Boxes.AddRange(_intact.Value.Boxes.Where(b => Alive(b.Node)).Select(Moved));
        MeshBounds.AddRange(_intact.Value.MeshBounds.Where(b => Alive(b.Node)).Select(Moved));
        Spheres.AddRange(_intact.Value.Spheres.Where(b => Alive(b.Node)).Select(Moved));
        bool swapped = false;
        if (Remains is { } r)
        {
            foreach (var p in r.Polys) if (Dead(p.Node)) { Polys.Add(Moved(p)); swapped = true; }
            foreach (var p in r.Surfaces) if (Dead(p.Node)) { Surfaces.Add(Moved(p)); swapped = true; }
            foreach (var b in r.Boxes) if (Dead(b.Node)) { Boxes.Add(Moved(b)); swapped = true; }
            foreach (var b in r.MeshBounds) if (Dead(b.Node)) MeshBounds.Add(Moved(b));
            foreach (var b in r.Spheres) if (Dead(b.Node)) { Spheres.Add(Moved(b)); swapped = true; }
        }
        if (swapped) OrderSurfaces();
        Collapsed = swapped;
        Revision++;
        // the collider's sphere is rebuilt round what is left (measured: the grain hopper's
        // 11.84 about its marker before, 12.24 about (1549.4, 31.8, 49738.8) with its bin gone)
        var pts = Polys.Concat(Surfaces).SelectMany(p => p.V)
            .Concat(Boxes.SelectMany(b => new[] { b.Origin + b.Rot.ToWorld(b.Min), b.Origin + b.Rot.ToWorld(b.Max) }))
            .Concat(Spheres.SelectMany(b => new[] { b.Centre - new Vector3(b.Radius), b.Centre + new Vector3(b.Radius) })).ToList();
        if (_intact.Value.Polys.All(p => Alive(p.Node)) && _intact.Value.Surfaces.All(p => Alive(p.Node)) && _intact.Value.Boxes.All(b => Alive(b.Node)) && _intact.Value.Spheres.All(b => Alive(b.Node)))
        {
            (Centre, Radius, BoundRadius) = (_intact.Value.Centre, _intact.Value.Radius, _intact.Value.BoundRadius);
            // a gate slid past the placement's circle still meets cars there (the circle is only the port's broad test)
            if (_gates) foreach (var q in pts) Radius = System.Math.Max(Radius, new Vector2(q.X - Centre.X, q.Z - Centre.Z).Length());
        }
        else if (pts.Count > 0)
        {
            var min = pts.Aggregate(DetMath.Min); var max = pts.Aggregate(DetMath.Max);
            Centre = (min + max) * 0.5f;
            Radius = pts.Max(q => new Vector2(q.X - Centre.X, q.Z - Centre.Z).Length());
            BoundRadius = pts.Max(q => Vector3.Distance(q, Centre));
        }
        BoundsChanged();
    }

    private bool _gates;

    /// <summary>A node's gate shift, or zero.</summary>
    private Vector3 ShiftOf(int node) => node >= 0 && node < Nodes.Count && Nodes[node].Gate is { } g ? g.Shift : Vector3.Zero;
    private Poly Moved(Poly p)
    {
        var d = ShiftOf(p.Node);
        return d == Vector3.Zero ? p : new Poly(p.N, p.D - Vector3.Dot(p.N, d), [.. p.V.Select(v => v + d)]) { Node = p.Node };
    }
    private NodeBox Moved(NodeBox b)
    {
        var d = ShiftOf(b.Node);
        return d == Vector3.Zero ? b : b with { Origin = b.Origin + d };
    }
    private NodeSphere Moved(NodeSphere b)
    {
        var d = ShiftOf(b.Node);
        return d == Vector3.Zero ? b : b with { Centre = b.Centre + d, Origin = b.Origin + d };
    }

    /// <summary>
    /// triggerGate (FSM opcode 63): the object itself if it is type 7, else its first type-7
    /// descendant, starts sliding. False without one.
    /// </summary>
    public bool TriggerGate()
    {
        // a Gate-class root slides itself: its block is its first type-7 node's
        if (GateRoot >= 0 && Nodes[GateRoot].Gate is { } rg) { rg.Trigger(); return true; }
        foreach (var n in Nodes)
            if (n.Type == 7 && n.Gate is { } g) { g.Trigger(); return true; }
        return false;
    }

    /// <summary>Its gates' pass-A tick; the colliders follow. True when one moved.</summary>
    public bool TickGates(float dt)
    {
        bool moved = false;
        foreach (var n in Nodes) if (n.Gate is { } g) moved |= g.Tick(dt);
        if (moved) { _gates = true; Refresh(); }
        return moved;
    }

    /// <summary>Its gates were set from outside (a network mirror): the colliders follow.</summary>
    public void GatesMoved() { _gates = true; Refresh(); }

    /// <summary>
    /// A Gate-class root (class id 7) takes its first type-7 descendant's block, in the walk's order: its hit points (T12's
    /// Autowerks gate: 40000, not the root's 400) and its slide; that node is stripped of its slot. Without one the root
    /// keeps 400.
    /// </summary>
    public void InitGateRoot()
    {
        if (Type != 7) return;
        int g = -1;
        for (int i = 0; i < Nodes.Count; i++)
            if (Nodes[i].Type == 7 && (g < 0 || Nodes[i].Walk < Nodes[g].Walk)) g = i;
        if (g < 0) return;
        Hp = MaxHp = Nodes[g].MaxHp;
        Nodes[g].Stripped = true;
        GateRoot = g;
    }

    /// <summary>
    /// What a script's hpLesser reads of a structure (the original's object health percentage): for a structure root
    /// (class 2, 3, 0xb, 0xc) the least HP / max, in percent, of the root's direct children that are structures (types
    /// 2, 3, 4, 0xb, 0xc, 0x5c) with a collider (class above 0x1000): a dead one counts 0 while its wreck stands and no
    /// longer counts once its collider is gone (no wreck); with no such child, a huge value that nothing is less than.
    /// The root's own HP (splash) is not part of it. Any other class id: 100. One made without nodes: its root's share.
    /// </summary>
    public float HealthPercent()
    {
        if (Nodes.Count == 0) return Destroyed ? 0 : 100f * Hp / System.Math.Max(1, MaxHp);
        if (Type is not (2 or 3 or 0xb or 0xc)) return 100f;
        float min = float.MaxValue;
        foreach (var n in Nodes)
        {
            if (n.Parent != -1 || n.Type is not (2 or 3 or 4 or 0xb or 0xc or 0x5c) || (n.Flags & 0xf000) == 0x1000 || n.Destroyed && !n.Wreck) continue;
            min = System.Math.Min(min, n.Destroyed ? 0f : 100f * n.Hp / System.Math.Max(1, n.MaxHp));
        }
        return min;
    }

    /// <summary>The node a Gate-class root took its block from (<see cref="InitGateRoot"/>), −1 for none.</summary>
    public int GateRoot { get; private set; } = -1;

    /// <summary>Where a Gate-class root stands now: where it was placed, moved by its slide.</summary>
    public Vector3 GateRootAt => Origin + ShiftOf(GateRoot);

    /// <summary>Whether the node is a <see cref="StructureNode.Sign"/> (−1, the root, is not).</summary>
    public bool SignNode(int node) => node >= 0 && node < Nodes.Count && Nodes[node].Sign;

    /// <summary>
    /// The type of what a contact or a round touched: a node's own (its SGEO record's), or for −1 the root's, which is the
    /// placement's. The original's collide callbacks and damage dispatch go by it, not by the placement's type: a building
    /// placed as type 3 is still made of type-2 nodes.
    /// </summary>
    public uint TypeAt(int node) => node >= 0 && node < Nodes.Count ? Nodes[node].Type : Type;

    /// <summary>
    /// Puts the drive-on surfaces in the original's order, which decides which one the ground query stands on (it takes
    /// the first polygon of a structure that holds the point): the original prepends each node's polygons as it walks the
    /// tree (<see cref="StructureNode.Walk"/>), so the last node walked comes first, each node's faces in their own order.
    /// An Autowerks garage whose floor hangs under its walls (bcaik_s3, bcaik_s8) lists the floor before the roof, and a
    /// car on the roof falls through; one whose parts are all top-level (bcaik_s7) lists the roof first.
    /// </summary>
    public void OrderSurfaces()
    {
        if (Nodes.Count == 0 || Surfaces.Count < 2) return;
        var ordered = Surfaces.Select((p, i) => (p, i)).OrderByDescending(x => WalkRank(x.p.Node)).ThenBy(x => x.i).Select(x => x.p).ToList();
        Surfaces.Clear();
        Surfaces.AddRange(ordered);
    }

    /// <summary>
    /// A node's place in the original's walk of the placement's tree for a car's contact (<see cref="StructureNode.Walk"/>;
    /// the root, −1, is first). The car meets the first node in this order that any of its rays reach, not the nearest.
    /// </summary>
    public int WalkRank(int node) => node >= 0 && node < Nodes.Count ? Nodes[node].Walk : 0;

    /// <summary>
    /// A dead type-3 node (or a dead type-3 root): the car's collide callback gives it no response, so a car drives
    /// through its remains (a saguaro's stump). A type-2 node's remains stay solid whatever the placement's type
    /// (measured in the original: T15's barn, placed as type 3, stops the car as a wreck).
    /// </summary>
    public bool Unfelt(int node) => TypeAt(node) == 3 && (node >= 0 && node < Nodes.Count ? Nodes[node].Destroyed : Destroyed);

    /// <summary>
    /// The sign slot's throw on the node's root: the root's HP to 0 and the whole placement out of the collision world as
    /// one piece (<see cref="Thrown"/>), whatever its destroyed flag, which it leaves alone. True if it was still there.
    /// </summary>
    public bool Knock()
    {
        if (Thrown) return false;
        Hp = 0;
        Thrown = true;
        return true;
    }

    /// <summary>The destroyed state on the wire: bit 0 the root, bit n + 1 node n, bit count + 1 <see cref="Thrown"/>.</summary>
    public byte[] DestroyedMask()
    {
        var m = new byte[(Nodes.Count + 9) / 8];
        if (Destroyed) m[0] |= 1;
        for (int i = 0; i < Nodes.Count; i++) if (Nodes[i].Destroyed) m[(i + 1) >> 3] |= (byte)(1 << ((i + 1) & 7));
        if (Thrown) m[(Nodes.Count + 1) >> 3] |= (byte)(1 << ((Nodes.Count + 1) & 7));
        return m;
    }

    /// <summary>Takes a destroyed state from the wire (a network mirror): what it marks dies, quietly. True when anything changed.</summary>
    public bool ApplyDestroyedMask(ReadOnlySpan<byte> m)
    {
        var bits = m.ToArray();
        bool Bit(int i) => (i >> 3) < bits.Length && (bits[i >> 3] & (1 << (i & 7))) != 0;
        bool changed = false;
        if (Bit(0) && !Destroyed) { Destroyed = true; Hp = 0; changed = true; }
        for (int i = 0; i < Nodes.Count; i++)
            if (Bit(i + 1) && !Nodes[i].Destroyed) { Nodes[i].Destroyed = true; Nodes[i].Hp = 0; changed = true; }
        if (Bit(Nodes.Count + 1) && !Thrown) { Thrown = true; Hp = 0; changed = true; }
        if (changed) Refresh();
        return changed;
    }

    /// <summary>Class 0x2000 nodes: a box each, in the node's own frame.</summary>
    public List<NodeBox> Boxes { get; } = [];
    /// <summary>Class 0x3000 nodes: the bounds of each one's mesh, in the node's own frame (the AI's sight test grows them by 3).</summary>
    public List<NodeBox> MeshBounds { get; } = [];
    /// <summary>Class 0x4000 / 0x5000 nodes: a sphere each, the part's SGEO radius x 1 (0x4000) or 0.75 (0x5000, the default of type 4's parts).</summary>
    public List<NodeSphere> Spheres { get; } = [];
    /// <summary>Type 0xc: the first type-0xd node (the deck) in the node walk, for the bridge tree.</summary>
    public NodeFrame? Deck { get; set; }
}

/// <summary>A node's world frame and its geometry's bounds in that frame (taken as the vertex bounds).</summary>
public sealed record NodeFrame(Rows Rot, Vector3 Origin, Vector3 Min, Vector3 Max);

/// <summary>A class-0x2000 node's collider: its geometry's bounds in the node frame, placed in the world.</summary>
public sealed record NodeBox(Rows Rot, Vector3 Origin, Vector3 Min, Vector3 Max, float Radius)
{
    public Vector3 Centre => Origin + Rot.ToWorld((Min + Max) * 0.5f);
    /// <summary>
    /// The node's own radius: its geometry's farthest vertex from the middle of its bounds (the half diagonal when not
    /// given). A car's pre-test for the node is a sphere this large about the node's origin (<see cref="Origin"/>), not
    /// about its geometry: a destroyed node's 'A' geometry laid away from the node's pivot (a fallen water tank) is out
    /// of a car's reach there.
    /// </summary>
    public float Reach { get => _reach >= 0 ? _reach : (Max - Min).Length() * 0.5f; init => _reach = value; }
    private readonly float _reach = -1;
    /// <summary>The structure node it belongs to, or −1 for the root.</summary>
    public int Node { get; init; } = -1;
}

/// <summary>
/// A class-0x4000 (radius x 1) or 0x5000 (x 0.75) node's collider: its SGEO sphere, placed in the world. Rounds meet it
/// as a sphere; a car meets its centre as a point against the car's own box grown by <see cref="Radius"/>.
/// </summary>
public sealed record NodeSphere(Vector3 Centre, float Radius)
{
    /// <summary>The structure node it belongs to, or -1 for the root.</summary>
    public int Node { get; init; } = -1;
    /// <summary>The node's own origin in the world (its centre when not given): a car's pre-test is about it.</summary>
    public Vector3 Origin { get => _origin ?? Centre; init => _origin = value; }
    private readonly Vector3? _origin;
    /// <summary>The SGEO radius before the class's scale (<see cref="Radius"/> when not given): the car's pre-test reach.</summary>
    public float Reach { get => _reach >= 0 ? _reach : Radius; init => _reach = value; }
    private readonly float _reach = -1;
}

/// <summary>
/// The mission's static colliders and drive-on surfaces, built from the
/// placements (registration meshes,
/// Surface lists). Nodes collide by class: polygon meshes
/// (0x3000), boxes (0x2000, taken as the geometry's bounds in the node
/// frame) and type 4's
/// sphere.
/// </summary>
public sealed class StaticWorld
{
    public List<StaticObject> Objects { get; } = [];

    private readonly ObjectIndex _index = new();
    /// <summary>The indices into <see cref="Objects"/>, ascending, of the objects whose XZ bounds meet the box (<see cref="ObjectIndex"/>); the count.</summary>
    internal int Near(float minX, float maxX, float minZ, float maxZ, ref int[] into) => _index.Near(Objects, minX, maxX, minZ, maxZ, ref into);

    private List<StaticObject>? _gated;
    /// <summary>The placements with a gate (type-7 node).</summary>
    public IReadOnlyList<StaticObject> Gated => _gated ??= [.. Objects.Where(o => o.Nodes.Any(n => n.Gate is not null))];

    /// <summary>Every gate's pass-A tick, once a frame.</summary>
    public void TickGates(float dt)
    {
        foreach (var o in Gated) o.TickGates(dt);
    }

    public static bool Collides(uint type) => type is 2 or 3 or 4 or 7 or 8 or 10 or 0xb or 0xc;

    /// <summary>Node class default by object type: 0x2000 box, 0x3000 mesh, 0x5000 sphere.</summary>
    public static uint DefaultClass(uint type) => type switch { 2 or 7 or 8 or 10 => 0x2000, 4 => 0x5000, _ => 0x3000 };

    /// <summary>The SGEO node type of a lot, the paved ground round a building (50 of the stock structures have one).</summary>
    public const uint Lot = 0x51;

    /// <summary>
    /// Registers a placement. <paramref name="nodeClass"/> gives a node's own
    /// class (the SGEO flags &amp; 0xf000, 0 for none), which wins over the type's
    /// default; 0x1000 nodes do not collide.
    /// </summary>
    public StaticObject? Add(string name, uint type, float[] engineRotation, Vector3 position, AssembledModel model, Func<string, uint>? nodeClass = null, Func<string, uint>? nodeType = null,
        Func<string, int>? nodeIndex = null, Action<int, Vector3>? nodeBase = null, Func<string, (Vector3 Centre, float Radius)?>? nodeSphere = null, Func<string, bool>? signPart = null)
    {
        if (Build(name, type, engineRotation, position, model, nodeClass, nodeType, nodeIndex, nodeBase, nodeSphere, signPart) is not { } o) return null;
        Objects.Add(o);
        return o;
    }

    /// <summary>
    /// A placement's colliders, not registered (a destroyed structure's remains).
    /// <paramref name="nodeType"/> gives a node's own type (from the SGEO record; the
    /// root's is the placement's type, so give 0 for it): a bridge's (0xc) drive-on surfaces
    /// come from its type-0xd nodes only, and the first of them
    /// is its <see cref="StaticObject.Deck"/>. Without it every node of a bridge counts.
    /// </summary>
    /// <param name="nodeIndex">A part's structure node (<see cref="StaticObject.Nodes"/>) by part name, −1 for none: its polygons and boxes carry it.</param>
    /// <param name="nodeBase">Told each node's <see cref="StructureNode.Base"/>, from its part's geometry.</param>
    /// <param name="nodeSphere">A part's SGEO sphere (centre in part space, radius), for its class-0x4000 / 0x5000 collider; null takes the geometry's bounds.</param>
    /// <param name="signPart">
    /// Of a type-4 placement: whether a part's node is a sign (its own type 4). Null takes every part as one, as for a
    /// road sign. Any other part is the structure's own: a box or a sphere like any other placement's.
    /// </param>
    public static StaticObject? Build(string name, uint type, float[] engineRotation, Vector3 position, AssembledModel model, Func<string, uint>? nodeClass = null, Func<string, uint>? nodeType = null,
        Func<string, int>? nodeIndex = null, Action<int, Vector3>? nodeBase = null, Func<string, (Vector3 Centre, float Radius)?>? nodeSphere = null, Func<string, bool>? signPart = null)
    {
        if (!Collides(type)) return null;
        var place = Affine.FromEngine(engineRotation, position);
        var o = new StaticObject { Name = name, Type = type, Origin = position };
        var all = new List<Vector3>();
        var surfaces = new List<List<Poly>>();
        foreach (var part in model.Parts)
        {
            var g = part.Mesh;
            if (g.Vertices.Length <= 2) continue;
            // a lot (the flat paved ground round a building) leaves the placement when it loads and is drawn with the
            // ground: it is no part of the structure, neither in its bounds (whose centre the AI aims at: with its lot in,
            // T02's school's centre was 4 m beside the building) nor among its colliders
            if (nodeType?.Invoke(part.NodeName) == Lot) continue;
            var world = g.Vertices.Select(v => place.Apply(part.ToModel.Apply(v))).ToArray();
            all.AddRange(world);
            Rows Frame() => new(Vector3.Normalize(place.Rotate(part.ToModel.Rotate(Vector3.UnitX))),
                                Vector3.Normalize(place.Rotate(part.ToModel.Rotate(Vector3.UnitY))),
                                Vector3.Normalize(place.Rotate(part.ToModel.Rotate(Vector3.UnitZ))));
            bool deck = type == 0xc && nodeType?.Invoke(part.NodeName) == 0xd;
            if (deck && o.Deck is null)
                o.Deck = new NodeFrame(Frame(), place.Apply(part.ToModel.Apply(Vector3.Zero)), g.Vertices.Aggregate(DetMath.Min), g.Vertices.Aggregate(DetMath.Max));
            int node = nodeIndex?.Invoke(part.NodeName) ?? -1;
            if (node >= 0 && nodeBase is not null)
            {
                // The four bottom corners of the node's bounds box, averaged in the world
                var lo = g.Vertices.Aggregate(DetMath.Min); var hi = g.Vertices.Aggregate(DetMath.Max);
                nodeBase(node, place.Apply(part.ToModel.Apply(new Vector3((lo.X + hi.X) * 0.5f, lo.Y, (lo.Z + hi.Z) * 0.5f))));
            }
            uint cls = nodeClass?.Invoke(part.NodeName) ?? 0;
            bool sign = type == 4 && (signPart?.Invoke(part.NodeName) ?? true);
            if (cls == 0) cls = DefaultClass(type);
            if (cls == 0x1000) continue;
            // a CTF flag's parts (the pole and pennant, type 0x5a, and the base, 0x5b): the car's collide slot ignores them
            // whatever their collider class, so a car drives through the flag; the CTF game's base contact takes it (CtfGame.MeetsBase)
            if (type != 4 && nodeType?.Invoke(part.NodeName) is 0x5a or 0x5b) continue;
            if (cls is 0x4000 or 0x5000)
            {
                // a sphere: the part's SGEO centre and radius, x 1.0 (0x4000) or 0.75 (0x5000); a breakable (type 4) has
                // one per part
                var (sc, sr) = nodeSphere?.Invoke(part.NodeName) ?? BoundSphere(g.Vertices);
                var sw = place.Apply(part.ToModel.Apply(sc));
                o.Spheres.Add(new NodeSphere(sw, sr * (cls == 0x4000 ? 1f : 0.75f)) { Node = node, Origin = place.Apply(part.ToModel.Apply(Vector3.Zero)), Reach = sr });
                // a breakable's bounds stay its vertices' (the spawn spacing's sphere)
                if (!sign) { all.Add(sw - new Vector3(sr)); all.Add(sw + new Vector3(sr)); }
                continue;
            }
            if (cls == 0x2000 && !sign)
            {
                var rot = Frame();
                var bmin = g.Vertices.Aggregate(DetMath.Min); var bmax = g.Vertices.Aggregate(DetMath.Max);
                o.Boxes.Add(new NodeBox(rot, place.Apply(part.ToModel.Apply(Vector3.Zero)), bmin, bmax, g.Vertices.Max(v => v.Length())) { Node = node, Reach = Reach(g.Vertices) });
                continue;   // a box is solid only, a structure's too (aaramp5's rails): the original walks polygon meshes alone
            }
            if (cls == 0x3000)
                o.MeshBounds.Add(new NodeBox(Frame(), place.Apply(part.ToModel.Apply(Vector3.Zero)), g.Vertices.Aggregate(DetMath.Min), g.Vertices.Aggregate(DetMath.Max), g.Vertices.Max(v => v.Length())) { Node = node, Reach = Reach(g.Vertices) });
            // A bridge's surfaces are its deck nodes' only (not its trusses and spans); only a mesh part's faces are walkable
            bool drive = cls == 0x3000 && o.IsStructure && (type != 0xc || nodeType is null || deck);
            var mine = new List<Poly>();
            surfaces.Add(mine);
            foreach (var f in g.Faces)
            {
                if (f.Vertices.Length < 3) continue;
                var pts = f.Vertices.Select(fv => (uint)fv.Index < world.Length ? world[fv.Index] : world[0]).ToArray();
                // the plane from the polygon itself, outward (GEO winds and points normals inward)
                var n = DetMath.Neg(Vector3.Normalize(Vector3.Cross(pts[1] - pts[0], pts[2] - pts[0])));
                if (float.IsNaN(n.X)) continue;
                var fn = new Vector3(f.Plane.X, f.Plane.Y, f.Plane.Z);
                var fw = place.Rotate(part.ToModel.Rotate(fn));
                if (fw.LengthSquared() > 0.5f) n = DetMath.Neg(Vector3.Normalize(fw));   // n = −(R·faceNormal)
                var poly = new Poly(n, -Vector3.Dot(n, pts[0]), pts) { Node = node };
                if (cls == 0x3000) o.Polys.Add(poly);
                if (drive && n.Y > 0.4f) mine.Add(poly);
            }
        }
        // the list is built by prepending a node's mesh polygons, which the original itself
        // prepended: the nodes come last first, each one's faces in their own order (the parts' order here;
        // StaticObject.OrderSurfaces puts them in the walk's once the structure's nodes are known)
        for (int k = surfaces.Count - 1; k >= 0; k--) o.Surfaces.AddRange(surfaces[k]);
        if (all.Count == 0) return null;
        var min = all.Aggregate(DetMath.Min); var max = all.Aggregate(DetMath.Max);
        o.Centre = (min + max) * 0.5f;
        // type 4: 0.75 × the whole object's bounding radius, for the spawn spacing (its parts collide by their own spheres)
        o.BoundRadius = all.Max(p => Vector3.Distance(p, o.Centre));
        o.SphereRadius = 0.75f * o.BoundRadius;
        o.Radius = all.Max(p => new Vector2(p.X - o.Centre.X, p.Z - o.Centre.Z).Length());
        StaticObject.BoundsChanged();
        return o;
    }

    /// <summary>The farthest vertex from the middle of the vertices' bounds.</summary>
    private static float Reach(Vector3[] v)
    {
        var c = (v.Aggregate(DetMath.Min) + v.Aggregate(DetMath.Max)) * 0.5f;
        return v.Max(p => Vector3.Distance(p, c));
    }

    private static (Vector3, float) BoundSphere(Vector3[] v)
    {
        var c = (v.Aggregate(DetMath.Min) + v.Aggregate(DetMath.Max)) * 0.5f;
        return (c, v.Max(p => Vector3.Distance(p, c)));
    }

    /// <summary>A segment p + v t, t in [0, maxT], against spheres: the earliest entry, its outward normal and the sphere.</summary>
    public static (float T, Vector3 N, NodeSphere Sphere)? RaySpheres(IReadOnlyList<NodeSphere> spheres, Vector3 p, Vector3 v, float maxT)
    {
        (float T, Vector3 N, NodeSphere Sphere)? best = null;
        float a = v.LengthSquared();
        if (a < 1e-12f) return null;
        foreach (var s in spheres)
        {
            var m = p - s.Centre;
            float b = Vector3.Dot(m, v), c = m.LengthSquared() - s.Radius * s.Radius;
            float disc = b * b - a * c;
            if (disc < 0) continue;
            float t = (-b - MathF.Sqrt(disc)) / a;
            if (t < 0) t = c <= 0 ? 0 : float.MaxValue;   // from inside: at once; behind: none
            if (t > maxT || (best is { } bb && t >= bb.T)) continue;
            var n = p + v * t - s.Centre;
            best = (t, n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY, s);
        }
        return best;
    }

    /// <summary>An axis-aligned box collider (tests, and objects without a model).</summary>
    public StaticObject AddBox(string name, uint type, Vector3 min, Vector3 max)
    {
        var o = new StaticObject { Name = name, Type = type, Origin = (min + max) / 2, Centre = (min + max) / 2, Radius = new Vector2(max.X - min.X, max.Z - min.Z).Length() / 2, BoundRadius = (max - min).Length() / 2 };
        Vector3 P(int i) => new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
        void Face(Vector3 n, params int[] idx)
        {
            var v = idx.Select(P).ToArray();
            var poly = new Poly(n, -Vector3.Dot(n, v[0]), v);
            o.Polys.Add(poly);
            if (o.IsStructure && n.Y > 0.4f) o.Surfaces.Add(poly);
        }
        Face(DetMath.Neg(Vector3.UnitX), 0, 2, 6, 4); Face(Vector3.UnitX, 1, 3, 7, 5);
        Face(DetMath.Neg(Vector3.UnitY), 0, 1, 5, 4); Face(Vector3.UnitY, 2, 3, 7, 6);
        Face(DetMath.Neg(Vector3.UnitZ), 0, 1, 3, 2); Face(Vector3.UnitZ, 4, 5, 7, 6);
        Objects.Add(o);
        StaticObject.BoundsChanged();
        return o;
    }

    /// <summary>Inside a convex polygon in the XZ plane (edges count as inside).</summary>
    public static bool InsideXZ(Poly p, float x, float z)
    {
        int n = p.V.Length;
        bool? side = null;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = p.V[j]; var b = p.V[i];
            float cross = (b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X);
            if (MathF.Abs(cross) < 1e-6f) continue;
            bool s = cross > 0;
            if (side is null) side = s; else if (side != s) return false;
        }
        return true;
    }

    /// <summary>Point in polygon, projected on the normal's dominant axis plane.</summary>
    public static bool Inside(Poly p, Vector3 q)
    {
        var a = Vector3.Abs(p.N);
        Func<Vector3, Vector2> proj = a.Y >= a.X && a.Y >= a.Z ? v => new(v.X, v.Z) : a.Z >= a.X ? v => new(v.X, v.Y) : v => new(v.Y, v.Z);
        var pq = proj(q);
        int n = p.V.Length;
        bool? side = null;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a2 = proj(p.V[j]); var b2 = proj(p.V[i]);
            float cross = (b2.X - a2.X) * (pq.Y - a2.Y) - (b2.Y - a2.Y) * (pq.X - a2.X);
            if (MathF.Abs(cross) < 1e-7f) continue;
            bool s = cross > 0;
            if (side is null) side = s; else if (side != s) return false;
        }
        return true;
    }

    /// <summary>For a segment p + v·t, t in [0, maxT], against class-0x2000 node boxes: the earliest entry and its face normal.</summary>
    public static (float T, Vector3 N, NodeBox Box)? RayBoxes(IReadOnlyList<NodeBox> boxes, Vector3 p, Vector3 v, float maxT)
    {
        (float T, Vector3 N, NodeBox Box)? best = null;
        foreach (var b in boxes)
        {
            var lp = b.Rot.ToLocal(p - b.Origin); var lv = b.Rot.ToLocal(v);
            float tIn = float.MinValue, tOut = float.MaxValue; Vector3 n = default;
            bool miss = false;
            for (int a = 0; a < 3 && !miss; a++)
            {
                float pa = lp[a], va = lv[a], lo = b.Min[a], hi = b.Max[a];
                if (MathF.Abs(va) < 1e-8f) { miss = pa < lo || pa > hi; continue; }
                float t0 = (lo - pa) / va, t1 = (hi - pa) / va;
                if (t0 > t1) (t0, t1) = (t1, t0);
                if (t0 > tIn) { tIn = t0; n = Vector3.Zero; n[a] = va > 0 ? -1 : 1; }
                tOut = MathF.Min(tOut, t1);
            }
            if (miss || tIn > tOut || tIn < 0 || tIn > maxT) continue;
            if (best is null || tIn < best.Value.T) best = (tIn, b.Rot.ToWorld(n), b);
        }
        return best;
    }

    /// <summary>
    /// For a segment p + v·t, t in [0, maxT], against a sphere (type 4's): the entry and its normal. A segment that
    /// starts inside meets nothing, as with the boxes.
    /// </summary>
    public static (float T, Vector3 N)? RaySphere(Vector3 c, float r, Vector3 p, Vector3 v, float maxT)
    {
        var m = p - c;
        float a = Vector3.Dot(v, v), b = Vector3.Dot(m, v), k = Vector3.Dot(m, m) - r * r;
        if (r <= 0 || a < 1e-12f || k <= 0 || b >= 0) return null;
        float disc = b * b - a * k;
        if (disc < 0) return null;
        float t = (-b - MathF.Sqrt(disc)) / a;
        if (t > maxT) return null;
        return (t, Vector3.Normalize(m + v * t));
    }

    /// <summary>
    /// The earliest polygon a point moving at v meets within dt.
    /// Polygons facing the motion (n·v ≤ −1e-4) with the point in front of them.
    /// With <paramref name="rank"/>, the earliest of the first node in that order with any (<see cref="StaticObject.WalkRank"/>).
    /// </summary>
    public static (float T, Poly? Hit) RayMesh(IReadOnlyList<Poly> polys, Vector3 p, Vector3 v, float dt, Func<int, int>? rank = null)
    {
        float best = float.MaxValue; Poly? hit = null;
        int bestRank = int.MaxValue;
        foreach (var poly in polys)
        {
            int r = rank?.Invoke(poly.Node) ?? 0;
            if (r > bestRank) continue;
            float nv = Vector3.Dot(poly.N, v);
            if (nv > -1e-4f) continue;
            float dist = Vector3.Dot(poly.N, p) + poly.D;
            if (dist <= 0) continue;
            float t = -dist / nv;
            if (t < 0 || t > dt || (r == bestRank && t >= best)) continue;
            if (!Inside(poly, p + v * t)) continue;
            best = t; hit = poly; bestRank = r;
        }
        return (best, hit);
    }
}

/// <summary>
/// Drive-on structure surfaces first (within ±3 of the query
/// height the highest wins; else the highest below), then the terrain.
/// </summary>
public interface IHasStatics
{
    StaticWorld World { get; }
}

public sealed class WorldGround(TerrainGround terrain, StaticWorld world) : IGround, IHasStatics
{
    public (float Height, Vector3 Normal) Query(double x, double y, double z)
    {
        float near = -1e30f, below = -1e30f;
        Vector3 nn = Vector3.UnitY, nb = Vector3.UnitY;
        float fx = (float)x, fy = (float)y, fz = (float)z;
        // the structures whose bounds hold the point (a unit's margin over the test below), in the list's order: no other one
        // can pass it
        var objects = world.Objects;
        var under = _under ??= new int[64];
        int count = world.Near(fx - 1f, fx + 1f, fz - 1f, fz + 1f, ref under);
        _under = under;
        for (int k = 0; k < count; k++)
        {
            var s = objects[under[k]];
            if (s.Surfaces.Count == 0 || !s.Solid) continue;
            float dx = fx - s.Centre.X, dz = fz - s.Centre.Z;
            if (dx * dx + dz * dz > s.Radius * s.Radius) continue;
            foreach (var p in s.Surfaces)
            {
                if (!StaticWorld.InsideXZ(p, fx, fz)) continue;
                float hp = -(p.N.X * fx + p.N.Z * fz + p.D) / p.N.Y;
                if (near == -1e30f && hp < fy && hp > below) { below = hp; nb = p.N; }
                if (hp > fy - 3 && hp < fy + 3 && hp > near) { near = hp; nn = p.N; }
                break;      // only the first containing polygon of each structure
            }
        }
        if (near > -1e30f) return (near, nn);
        if (below > -1e30f) return (below, nb);
        return terrain.Query(x, y, z);
    }

    /// <summary>The query's list of nearby structures, one per thread (the game's threads ask the ground too).</summary>
    [ThreadStatic] private static int[]? _under;

    public int SurfaceId(double x, double z) => terrain.SurfaceId(x, z);
    public bool Impassable(double x, double z) => terrain.Impassable(x, z);
    public Surface Surface(int id) => terrain.Surface(id);
    public float BareHeight(double x, double z) => terrain.Height(x, z);
    public Vector3 BareNormal(double x, double z) => terrain.Normal(x, z);
    public StaticWorld World => world;
    /// <summary>The heightfield under the structures.</summary>
    public TerrainGround Terrain => terrain;
}
