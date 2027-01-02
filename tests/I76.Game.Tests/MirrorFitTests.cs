using Godot;
using I76.Formats.Assembly;
using I76.Formats.Tests;
using I76.Formats.Vfs;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The door-mirror face's rule (MirrorFit; docs/deviations.md, Door-mirror face): as the driver sees it, the face's highest point
/// stands on the housing end's highest and its lowest on the end's lowest, never past either, and no corner of the end's painted
/// glass shows outside the face. Measured without the engine for every door mirror of the installs, from the seat and with the
/// head moved (the head tracker's position), for the face as it is and each version side_mirror_fit (MirrorTuning) offers: the face's
/// outline placed as Cockpit places it (the turned glass on its holder, scaled about the seat's eye by TurnedClear's share; the
/// art's own end; or e's face on the end's plane, scaled about the eye by DrawnClear's share), seen by a level camera looking at the mirror.
/// </summary>
public class MirrorFitTests
{
    /// <summary>How far the face's top or bottom may stand from the housing end's, in the end's heights as seen (about 3 px of the Piranha's left at 3440x1440).</summary>
    private const float Line = 0.02f;
    /// <summary>How far outside the face a corner of the end's painted glass may lie, in the end's heights (about 1 px).</summary>
    private const float Corner = 0.006f;

    /// <summary>The head's places: the seat, and the eye moved (metres: right, up, forward) as a head tracker's position moves it.</summary>
    private static readonly (string Name, Vector3 By)[] Heads =
    [
        ("seat", Vector3.Zero), ("5 cm right", new(0.05f, 0, 0)), ("5 cm left", new(-0.05f, 0, 0)), ("4 cm up", new(0, 0.04f, 0)),
        ("3 cm down", new(0, -0.03f, 0)), ("6 cm forward", new(0, 0, -0.06f)), ("4 cm back", new(0, 0, 0.04f)),
    ];

    private static IEnumerable<AssetVfs> Installs()
    {
        if (TestInstall.Dir is not null) yield return TestInstall.Vfs;
        if (System.Environment.GetEnvironmentVariable("I76_NITRO_INSTALL") is { Length: > 0 } n && Directory.Exists(n)) yield return new AssetVfs(new GameInstall(n));
    }

    /// <summary>One door mirror as the cockpit has it: the seat's eye, the art's painted end, its housing end's points and triangles, and the turned glass placed on it (Godot axes, the cockpit's frame).</summary>
    private sealed record Mirror(string Car, bool Left, Vector3 Eye, List<Vector3> Paint, List<Vector3> End, List<(Vector3 A, Vector3 B, Vector3 C)> Housing,
        Transform3D Turn, (Vector3 O, Vector3 A, Vector3 B) Plane, List<Vector2> Hull, List<Vector2> Cover, List<Vector2> Corners, (MirrorFit.Line Top, MirrorFit.Line Bottom)? Rows,
        (Vector3 O, Vector3 A, Vector3 B) ArtPlane, List<Vector2> ArtCorners)
    {
        public string Name => $"{Car} {(Left ? "left" : "right")}";
        public Vector3 Mid => Paint.Aggregate(Vector3.Zero, (a, b) => a + b) / Paint.Count;
        /// <summary>For the far mirror of a pair (further from the eye), the near one, whose finished face e's far face takes the proportions of.</summary>
        public Mirror? Near { get; init; }
    }

    /// <summary>A car's door mirrors as the cockpit places them, the far one of a pair knowing the near one.</summary>
    private static IEnumerable<Mirror> Place(AssetVfs vfs, string car)
    {
        var all = PlaceEach(vfs, car).ToList();
        foreach (var m in all)
            yield return all.FirstOrDefault(o => o != m) is { } other && (m.Mid - m.Eye).Length() > (other.Mid - other.Eye).Length() ? m with { Near = other } : m;
    }

    private static IEnumerable<Mirror> PlaceEach(AssetVfs vfs, string car)
    {
        var interior = new ModelAssembler(vfs) { Detail = '5' }.Assemble(car);
        var model = new ModelAssembler(vfs) { Detail = '1' }.Assemble(car);
        if (interior is null || model is null) yield break;
        var panes = MirrorGlass.Find(interior);
        if (panes.Count == 0) yield break;
        // the eye and the body's sides as Main and Cockpit.Aim read them
        var vloc = model.Locations.FirstOrDefault(l => l.Tag == "VLOC" && l.Index == 40) ?? model.Locations.FirstOrDefault(l => l.Tag == "VLOC");
        var gameEye = vloc is null ? new System.Numerics.Vector3(-0.4f, 1.25f, 0) : new System.Numerics.Vector3(vloc.Transform.Translation[0], vloc.Transform.Translation[1], vloc.Transform.Translation[2]);
        var eye = Coords.ToGodot(gameEye);
        var body = model.Parts.SelectMany(p => p.Mesh.Vertices.Select(v => p.ToModel.Apply(v))).ToList();
        if (body.Count == 0) yield break;
        float minX = body.Min(p => p.X), maxX = body.Max(p => p.X), rearZ = body.Min(p => p.Z);
        int share = GlassRound.DefaultShare;
        float grow = TurnedGlass.Grow(null, GlassRound.DefaultRimOut);
        foreach (var pane in panes)
        {
            var part = interior.Parts.First(p => p.NodeName == pane.Part);
            Vector3 At(int index) => Coords.ToGodot(part.ToModel.Apply(part.Mesh.Vertices[index]));
            var head = part.Mesh.Faces.Where(f => !MirrorGlass.IsGlass(f)).SelectMany(f => f.Vertices).Select(v => At(v.Index)).Distinct().ToList();
            var paint = pane.Faces.SelectMany(f => f).Select(Coords.ToGodot).Distinct().ToList();
            if (head.Count == 0) continue;   // a glass with no housing
            var tris = new List<(Vector3, Vector3, Vector3)>();
            foreach (var f in part.Mesh.Faces)
                for (int k = 1; k + 1 < f.Vertices.Length; k++) tris.Add((At(f.Vertices[0].Index), At(f.Vertices[k].Index), At(f.Vertices[k + 1].Index)));
            var all = pane.Faces.SelectMany(f => f).ToArray();
            var centre = all.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b) / all.Length;
            float s = pane.Left ? -1 : 1;
            var cam = new System.Numerics.Vector3(centre.X + s * OwnCamera.OutboardMetres, centre.Y, centre.Z);
            float yaw = MirrorAim.YawDegrees(pane.Left, cam, pane.Left ? -minX : maxX, rearZ, OwnCamera.FovDegrees);
            var q = MirrorAim.Turn(gameEye, centre, pane.Normal, centre, MirrorAim.Axis(pane.Left, yaw, OwnCamera.PitchDegrees));
            var pivot = Coords.ToGodot(centre);
            var basis = new Basis(MirrorAim.ToGodot(q));
            var turn = new Transform3D(basis, pivot - basis * pivot);
            var back = turn.AffineInverse();
            var near = back * eye;
            var seen = TurnedGlass.See(pane, q, centre, gameEye, near);
            if (seen.Plane is not { } plane) continue;
            var cover = GlassRound.Housing(seen.Hull, head.Select(p => GlassRound.Seen(near, plane, p)).Where(p => p.HasValue).Select(p => p!.Value));
            var art = head.Concat(paint).Distinct().ToList();
            cover = TurnedGlass.Cover(seen.Hull, cover, TurnedGlass.OnPlane(art, plane, near, back), share, grow);
            var hull = seen.Hull;
            if (TurnedGlass.Fit(hull, cover, plane, near, back, art, paint, share, grow) is { } fit) { hull = fit.Hull; cover = fit.Cover; }
            var corners = TurnedGlass.Corners(paint, head, plane, near, back);
            // e's: the pane's own plane, the head where the art puts it, and the end's corners on it (Cockpit.MakeGlass)
            if (TurnedGlass.See(pane, System.Numerics.Quaternion.Identity, centre, gameEye, eye).Plane is not { } artPlane) continue;
            yield return new Mirror(car, pane.Left, eye, paint, TurnedGlass.End(paint, head), tris, turn, plane, hull, cover, corners,
                MirrorFit.Rows(plane, near, back.Basis * Vector3.Up, corners), artPlane, TurnedGlass.Corners(paint, head, artPlane, eye, Transform3D.Identity));
        }
    }

    /// <summary>The turned glass's ring for a kind (its core and radius on the glass's plane), as RoundGlass sets it; null where it cannot be made.</summary>
    private static (List<Vector2> Core, float Radius)? Ring(Mirror m, MirrorFit.Kind kind)
    {
        int share = GlassRound.DefaultShare;
        float grow = TurnedGlass.Grow(null, GlassRound.DefaultRimOut);
        if (TurnedGlass.Ring(m.Hull, m.Cover, null, share, grow) is not { } even) return null;
        if (kind is MirrorFit.Kind.Slab or MirrorFit.Kind.Live)
            return m.Rows is { } rows && MirrorFit.Slab(even.Core, even.Radius, m.Corners, rows.Top, rows.Bottom, TurnedGlass.PointMargin, kind == MirrorFit.Kind.Live ? MirrorFit.Slack : 0f, kind == MirrorFit.Kind.Live ? MirrorFit.Aside : 0f) is { } slab
                ? (slab.Core, even.Radius) : null;
        return TurnedGlass.Ring(m.Hull, m.Cover, m.Corners, share, grow) is { } reached ? (reached.Core, reached.Radius) : null;
    }

    /// <summary>The turned glass's outer edge in the cockpit's frame: on its plane, turned, and scaled about the seat's eye by the share that clears the housing (TurnedClear).</summary>
    private static List<Vector3> Turned(Mirror m, List<Vector2> core, float radius)
    {
        Vector3 On(Vector2 p) => m.Turn * (m.Plane.O + m.Plane.A * p.X + m.Plane.B * p.Y);
        var mesh = GlassRound.Hull(GlassRound.GrownOutline(m.Cover, core, radius, 0.02f)).Select(On).ToList();
        var glass = new List<(Vector3, Vector3, Vector3)>();
        for (int k = 1; k + 1 < mesh.Count; k++) glass.Add((mesh[0], mesh[k], mesh[k + 1]));
        float share = DoorFace.TurnedShare(m.Eye, glass, m.Housing, 0.003f);
        return [.. GlassRound.Around(core, radius, 24).Select(p => m.Eye + (On(p) - m.Eye) * share)];
    }

    /// <summary>
    /// e's face for the levers, its outline in the cockpit's frame as Cockpit draws it (MirrorFit.Face: the far mirror of a pair matched
    /// to the near one's face) on the end's plane, scaled about the seat's eye by the share that leaves it in front of the housing
    /// (DrawnClear); null where none is made.
    /// </summary>
    private static (List<Vector3> Outline, MirrorFit.DrawnFace Face)? Drawn(Mirror m, int width = MirrorFit.DefaultWidth, int round = MirrorFit.DefaultRound, float border = MirrorFit.DefaultBorder, int slant = MirrorFit.DefaultSlant, int far = MirrorFit.DefaultFar)
    {
        var near = m.Near is { } n ? MirrorFit.Face(n.ArtPlane, n.Eye, Vector3.Up, n.ArtCorners, n.Left, width, round, border, slant) : null;
        if (MirrorFit.Face(m.ArtPlane, m.Eye, Vector3.Up, m.ArtCorners, m.Left, width, round, border, slant, near, far) is not { } face) return null;
        var (plane, end) = (m.ArtPlane, m.ArtCorners);
        Vector3 On(Vector2 p) => plane.O + plane.A * p.X + plane.B * p.Y;
        var mesh = GlassRound.Hull([.. face.Outline(plane, 0.0005f), .. end]).Select(On).ToList();
        var glass = new List<(Vector3, Vector3, Vector3)>();
        for (int k = 1; k + 1 < mesh.Count; k++) glass.Add((mesh[0], mesh[k], mesh[k + 1]));
        float share = DoorFace.TurnedShare(m.Eye, glass, m.Housing, 0.003f);
        return ([.. face.Outline(plane, 0, 24).Select(p => m.Eye + (On(p) - m.Eye) * share)], face);
    }

    /// <summary>A face's outline on the screen of a level camera at <paramref name="eye"/> looking at the mirror, with its housing end's points and its painted glass's corners; null where the kind makes no face.</summary>
    private static (List<Vector2> Face, List<Vector2> End, List<Vector2> Paint)? Seen(Mirror m, MirrorFit.Kind kind, Vector3 eye)
    {
        var view = MirrorFit.View(eye, m.Mid, Vector3.Up);
        var end = m.End.Select(view).ToList();
        var paint = m.Paint.Select(view).ToList();
        // b and c: the face is the art's painted end itself (c's rounded glass and the rim's dark fill it to its edge)
        if (kind is MirrorFit.Kind.Art or MirrorFit.Kind.Outline) return (paint, end, paint);
        if (kind == MirrorFit.Kind.Drawn) return Drawn(m) is { } d ? (d.Outline.Select(view).ToList(), end, paint) : null;
        if (Ring(m, kind) is not { } ring) return null;
        var face = Turned(m, ring.Core, ring.Radius).Select(view).ToList();
        if (kind == MirrorFit.Kind.Live)
        {
            // the shader's cut: the ring between the end's rows as this eye sees them, the cut's corners rounded by the ring's radius on screen
            float top = end.Max(p => p.Y), bottom = end.Min(p => p.Y);
            var poly = GlassRound.Hull(face);
            var cut = MirrorFit.Clip(MirrorFit.Clip(poly, new MirrorFit.Line(new Vector2(0, 1), top)), new MirrorFit.Line(new Vector2(0, -1), -bottom));
            // the radius on screen: the ring's, at the outline's scale as seen
            float scale = MathF.Sqrt(Area(poly) / MathF.Max(TurnedGlass.Area(ring.Core, ring.Radius), 1e-9f));
            float r = ring.Radius * scale;
            var core = GlassRound.Erode(GlassRound.Hull(cut), r);
            face = core.Count >= 3 ? GlassRound.Around(core, r, 24) : cut;
        }
        return (face, end, paint);
    }

    private static float Area(IReadOnlyList<Vector2> poly)
    {
        float a = 0;
        for (int i = 0; i < poly.Count; i++) { var u = poly[i]; var v = poly[(i + 1) % poly.Count]; a += u.X * v.Y - u.Y * v.X; }
        return MathF.Abs(a) / 2;
    }

    [InstallFact]
    public void EachVersionsFaceAgainstItsHousingFromTheSeatAndWithTheHeadMoved()
    {
        var kinds = new[] { MirrorFit.Kind.Main, MirrorFit.Kind.Slab, MirrorFit.Kind.Art, MirrorFit.Kind.Outline, MirrorFit.Kind.Live, MirrorFit.Kind.Drawn };
        // the worst of each measure per kind, at the seat and over the moved heads
        var seat = kinds.ToDictionary(k => k, _ => (Top: 0f, Bottom: 0f, Corner: float.MinValue, Fails: 0));
        var moved = kinds.ToDictionary(k => k, _ => (Top: 0f, Bottom: 0f, Corner: float.MinValue, Fails: 0));
        var lines = new List<string>();
        var done = new HashSet<string>();
        int mirrors = 0;
        foreach (var vfs in Installs())
            foreach (var car in vfs.Names.Where(n => n.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase)).Order())
                foreach (var m in Place(vfs, car))
                {
                    mirrors++;
                    // each model once in the table (the cars of a family share their mirrors)
                    bool first = done.Add(string.Join(' ', m.Paint.Select(p => $"{p.X:0.000},{p.Y:0.000},{p.Z:0.000}")) + m.Left);
                    foreach (var kind in kinds)
                        foreach (var (name, by) in Heads)
                        {
                            Assert.True(Seen(m, kind, m.Eye + by) is { } s, $"{m.Name}: no face for {kind}");
                            var (face, end, paint) = Seen(m, kind, m.Eye + by)!.Value;
                            var r = MirrorFit.Measure(face, end, paint);
                            bool ok = MathF.Abs(r.Top) <= Line && MathF.Abs(r.Bottom) <= Line && r.Corner <= Corner;
                            var into = by == Vector3.Zero ? seat : moved;
                            var w = into[kind];
                            into[kind] = (MathF.Abs(r.Top) > MathF.Abs(w.Top) ? r.Top : w.Top, MathF.Abs(r.Bottom) > MathF.Abs(w.Bottom) ? r.Bottom : w.Bottom, MathF.Max(w.Corner, r.Corner), w.Fails + (ok ? 0 : 1));
                            if (first) lines.Add(FormattableString.Invariant($"{m.Name}; {MirrorFit.Word(kind),1}{(kind == MirrorFit.Kind.Main ? "main" : "")}; {name}; top {r.Top * 100:+0.0;-0.0} %; bottom {r.Bottom * 100:+0.0;-0.0} %; corner {r.Corner * 100:+0.0;-0.0} %; {(ok ? "meets" : "FAILS")}"));
                        }
                }
        foreach (var kind in kinds)
            foreach (var (where, w) in new[] { ("seat", seat[kind]), ("moved", moved[kind]) })
                lines.Add(FormattableString.Invariant($"ALL {mirrors} mirrors; {(kind == MirrorFit.Kind.Main ? "main" : MirrorFit.Word(kind))}; {where}; worst top {w.Top * 100:+0.0;-0.0} %; worst bottom {w.Bottom * 100:+0.0;-0.0} %; worst corner {w.Corner * 100:+0.0;-0.0} %; {w.Fails} fail"));
        // I76_MIRROR_FIT_DUMP=FILE: each mirror's numbers written there (the report's table)
        if (System.Environment.GetEnvironmentVariable("I76_MIRROR_FIT_DUMP") is { Length: > 0 } dump) File.WriteAllLines(dump, lines);
        Assert.True(mirrors >= 3, $"only {mirrors} door mirrors placed");
        // the face as it is stands above its housing from the seat (what the versions are for)
        Assert.True(seat[MirrorFit.Kind.Main].Fails > 0, "the face as it is already meets the rule: the test measures nothing the versions change");
        // from the seat every version meets the rule on every mirror
        foreach (var kind in kinds.Skip(1)) Assert.True(seat[kind].Fails == 0, $"{kind} from the seat: {seat[kind]}");
        // with the head moved: the art's own end (b, c), the cut made each frame (d) and the drawn face on the end's plane (e) still meet it
        foreach (var kind in new[] { MirrorFit.Kind.Art, MirrorFit.Kind.Outline, MirrorFit.Kind.Live, MirrorFit.Kind.Drawn }) Assert.True(moved[kind].Fails == 0, $"{kind} with the head moved: {moved[kind]}");
        // a is fitted from the seat alone: with the head moved it is documented as failing (docs/deviations.md), by no more than this
        Assert.True(moved[MirrorFit.Kind.Slab].Fails > 0 && MathF.Max(MathF.Abs(moved[MirrorFit.Kind.Slab].Top), MathF.Abs(moved[MirrorFit.Kind.Slab].Bottom)) < 0.12f, $"a with the head moved: {moved[MirrorFit.Kind.Slab]}");
    }

    private static List<Vector2> Box(float w, float h) => [new(0, 0), new(w, 0), new(w, h), new(0, h)];

    [Fact]
    public void ARingCutAtTheRowsHoldsACornerOnARowByReachingSideways()
    {
        // a ring 1 wide and 1 tall (its core a box, radius 0.2) round an end whose highest corner is a point at the middle of its top
        var core = Box(0.6f, 0.6f).Select(p => p + new Vector2(0.2f, 0.2f)).ToList();
        const float radius = 0.2f, margin = 0.004f;
        var corners = new List<Vector2> { new(0.5f, 0.9f), new(0.95f, 0.5f), new(0.5f, 0.1f), new(0.05f, 0.5f) };
        var top = new MirrorFit.Line(new Vector2(0, 1), 0.9f); var bottom = new MirrorFit.Line(new Vector2(0, -1), -0.1f);
        var slab = MirrorFit.Slab(core, radius, corners, top, bottom, margin);
        Assert.NotNull(slab);
        var edge = GlassRound.Around(slab!.Value.Core, radius, 32);
        // the face's top on the end's top and its bottom on its bottom; nothing past either
        Assert.Equal(0.9f, slab.Value.Core.Max(p => p.Y) + radius, 3);
        Assert.Equal(0.1f, slab.Value.Core.Min(p => p.Y) - radius, 3);
        // every corner held
        foreach (var c in corners) Assert.True(GlassRound.Distance(slab.Value.Core, c) - radius <= 1e-3f, $"{c}");
        // no wider than it was: the corners on the rows lay under the old ring's flat runs already
        Assert.InRange(edge.Max(p => p.X), 0.99f, 1.02f);
        Assert.Equal(0f, slab.Value.Wide, 3);
    }

    [Fact]
    public void ACornerOnARowNearTheRingsRoundedCornerTakesTheRingAlongTheRow()
    {
        var core = Box(0.6f, 0.6f).Select(p => p + new Vector2(0.2f, 0.2f)).ToList();
        const float radius = 0.2f, margin = 0.004f;
        // the end's highest corner at the ring's left: the rounded corner there would leave it outside once the ring is cut at its row
        var corners = new List<Vector2> { new(0.02f, 0.9f), new(0.95f, 0.5f), new(0.5f, 0.1f), new(0.05f, 0.3f) };
        var top = new MirrorFit.Line(new Vector2(0, 1), 0.9f); var bottom = new MirrorFit.Line(new Vector2(0, -1), -0.1f);
        var slab = MirrorFit.Slab(core, radius, corners, top, bottom, margin)!.Value;
        foreach (var c in corners) Assert.True(GlassRound.Distance(slab.Core, c) - radius <= 1e-3f, $"{c}");
        var edge = GlassRound.Around(slab.Core, radius, 32);
        Assert.InRange(edge.Max(p => p.Y), 0.899f, 0.901f + 0.01f);
        Assert.InRange(edge.Min(p => p.Y), 0.09f, 0.101f);
        // it reached to the left, by about the ring's radius, and not to the right
        Assert.InRange(slab.Wide, 0.01f, 0.3f);
        Assert.True(edge.Min(p => p.X) < -0.01f);
        Assert.InRange(edge.Max(p => p.X), 0.99f, 1.02f);
    }

    [InstallFact]
    public void TheDrawnFaceIsAsWideAsAskedAndKeepsTheEndsHeightForEachLever()
    {
        int mirrors = 0, level = 0;
        foreach (var vfs in Installs())
            foreach (var car in vfs.Names.Where(n => n.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase)).Order())
                foreach (var m in Place(vfs, car))
                {
                    mirrors++;
                    var view = MirrorFit.View(m.Eye, m.Mid, Vector3.Up);
                    var end = m.End.Select(view).ToList();
                    var paint = m.Paint.Select(view).ToList();
                    foreach (var (width, round, border, slant) in new[] { (MirrorFit.DefaultWidth, MirrorFit.DefaultRound, MirrorFit.DefaultBorder, MirrorFit.DefaultSlant), (120, 0, 1f, 0), (175, 20, 4f, MirrorFit.MaxSlant), (100, 5, 2f, 100), (160, 5, 2f, 100) })
                    {
                        Assert.True(Drawn(m, width, round, border, slant) is { } d, $"{m.Name}: no face for {width} {round} {border} {slant}");
                        var (outline, face) = Drawn(m, width, round, border, slant)!.Value;
                        var r = MirrorFit.Measure(outline.Select(view).ToList(), end, paint);
                        // from the seat: its top on the end's top, its foot on the end's foot, every corner of the end inside it
                        Assert.True(MathF.Abs(r.Top) <= Line && MathF.Abs(r.Bottom) <= Line && r.Corner <= Corner, $"{m.Name} {width} {round} {border}: {r}");
                        // with the levers short of their far ends, within a pixel (a radius of a fifth of the height can take a corner held by
                        // its rounding a little past a row: within the rule's tolerance, above)
                        if (width > 100 && round <= 10) Assert.True(MathF.Abs(r.Top) < 0.004f && MathF.Abs(r.Bottom) < 0.004f, $"{m.Name} {width} {round} {border}: top and bottom {r.Top:0.0000} {r.Bottom:0.0000}");
                        // its corners as wide as asked where the end's leftmost and rightmost corners are side corners (they move by the
                        // whole of their distance from the middle); wider than the end and no wider than asked otherwise (a top or foot
                        // corner furthest out stays)
                        var seen = GlassRound.Hull(m.ArtCorners.Select(q => face.See(m.ArtPlane.O + m.ArtPlane.A * q.X + m.ArtPlane.B * q.Y)));
                        float top = seen.Max(p => p.Y), foot = seen.Min(p => p.Y), h = top - foot;
                        bool side(Vector2 v) => v.Y < top - MirrorFit.OnRow * h && v.Y > foot + MirrorFit.OnRow * h;
                        // (the far mirror of a pair spreads further, to the near face's proportions: TheFarMirrorLooksLikeTheNearOnesFaceFurtherAway)
                        if (m.Near is not null) Assert.True(face.Wide >= width / 100f - 0.01f, $"{m.Name}: {face.Wide:0.000} wide for {width} %");
                        else if (side(seen.MinBy(p => p.X)) && side(seen.MaxBy(p => p.X)) && slant <= 100)
                        {
                            Assert.InRange(face.Wide, width / 100f - 0.01f, width / 100f + 0.005f);
                            level++;
                        }
                        else Assert.InRange(face.Wide, 1f, width / 100f + 0.005f);
                        // its radius and border the asked shares of the end's height on the seat's screen
                        Assert.Equal(round / 100f, face.Radius / h, 3);
                        Assert.Equal(border / 100f, face.Border / h, 3);
                    }
                }
        Assert.True(mirrors >= 3 && level > 0, $"only {mirrors} door mirrors placed, {level} with side corners furthest out");
    }

    [InstallFact]
    public void TheFarMirrorLooksLikeTheNearOnesFaceFurtherAway()
    {
        int pairs = 0;
        foreach (var vfs in Installs())
            foreach (var car in vfs.Names.Where(n => n.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase)).Order())
                foreach (var m in Place(vfs, car).Where(m => m.Near is not null))
                {
                    pairs++;
                    var near = Drawn(m.Near!)!.Value.Face;
                    var (outline, face) = Drawn(m)!.Value;
                    var today = Drawn(m, far: 0)!.Value.Face;
                    // as wide for its height as the near face (the far end being narrower), its corners and border the same share of its own height
                    Assert.True(MirrorFit.Ratio(today) < MirrorFit.Ratio(near), $"{m.Name}: the far end is as wide already");
                    Assert.Equal(MirrorFit.Ratio(near), MirrorFit.Ratio(face), 2);
                    float h(MirrorFit.DrawnFace f, Mirror x) { var e = x.End.Select(f.See).ToList(); return e.Max(p => p.Y) - e.Min(p => p.Y); }
                    float k = h(face, m) / h(near, m.Near!);
                    Assert.Equal(MirrorFit.DefaultRound / 100f, face.Radius / h(face, m), 2);
                    Assert.Equal(MirrorFit.DefaultBorder / 100f, face.Border / h(face, m), 3);
                    // its area about k squared times the near face's (the two rounded outlines' areas on their seats' screens)
                    float area = TurnedGlass.Area(face.Core, face.Radius) / TurnedGlass.Area(near.Core, near.Radius);
                    Assert.InRange(area / (k * k), 0.9f, 1.15f);
                    // the far lever at 0 is the near rule's face; halfway, halfway between
                    Assert.Equal(today.Wide, Drawn(m, far: 0)!.Value.Face.Wide, 3);
                    float half = MirrorFit.Ratio(Drawn(m, far: 50)!.Value.Face);
                    Assert.InRange(half, (MirrorFit.Ratio(today) + MirrorFit.Ratio(near)) / 2 - 0.01f, (MirrorFit.Ratio(today) + MirrorFit.Ratio(near)) / 2 + 0.01f);
                    // in front of the housing as it is: nothing of it nearer the eye along the face's rays
                    var mesh = outline.ToList();
                    var glass = new List<(Vector3, Vector3, Vector3)>();
                    for (int i = 1; i + 1 < mesh.Count; i++) glass.Add((mesh[0], mesh[i], mesh[i + 1]));
                    Assert.Equal(1f, DoorFace.TurnedShare(m.Eye, glass, m.Housing, 0.003f), 3);
                }
        Assert.True(pairs >= 2, $"only {pairs} pairs of door mirrors");
    }

    /// <summary>A six-sided end standing on a corner, leaning (the Piranha's left as the driver sees it), far from a level eye: its screen is its plane.</summary>
    private static ((Vector3 O, Vector3 A, Vector3 B) Plane, Vector3 Eye, List<Vector2> End) Hexagon() =>
        ((Vector3.Zero, Vector3.Right, Vector3.Up), new Vector3(0.35f, 0.5f, 50f),
         [new(0.13f, 1f), new(0f, 0.68f), new(0.19f, 0.27f), new(0.55f, 0f), new(0.69f, 0.2f), new(0.53f, 0.75f)]);

    [Fact]
    public void TheDrawnFacesTopAndFootStayAndItsOtherCornersMoveOutTheWayTheSlantTurns()
    {
        var (plane, eye, end) = Hexagon();
        foreach (bool left in new[] { true, false })
        {
            // the right mirror's end is the left's mirrored
            var e = left ? end : [.. end.Select(q => new Vector2(0.7f - q.X, q.Y))];
            float Rise(MirrorFit.DrawnFace f, Vector2 v, Vector2 moved) => moved.Y - v.Y;
            foreach (int slant in new[] { 0, 100, MirrorFit.DefaultSlant })
            {
                var face = MirrorFit.Drawn(plane, eye, Vector3.Up, e, left, 143, 0, 2, slant)!;
                var seen = e.Select(q => face.See(new Vector3(q.X, q.Y, 0))).ToList();
                float h = seen.Max(p => p.Y) - seen.Min(p => p.Y), w = seen.Max(p => p.X) - seen.Min(p => p.X), mid = (seen.Max(p => p.X) + seen.Min(p => p.X)) / 2;
                var top = seen.MaxBy(p => p.Y); var foot = seen.MinBy(p => p.Y);
                var spine = (top - foot).Normalized();
                // sharp corners: the top and the foot exactly where the model has them, corners of the face
                Assert.Contains(face.Core, p => (p - top).Length() < 1e-4f * h);
                Assert.Contains(face.Core, p => (p - foot).Length() < 1e-4f * h);
                // every other corner out from the middle, the two sides' together by 43 % of the end's width across, the inboard side's
                // (the left mirror's housing to the right) 55 % of that, the outboard's 45 %; level at 0, square to the top-to-foot line at
                // 100, and past that higher on the side the line leans away from (the housing's, on both mirrors)
                float housing = 0;
                foreach (var v in seen.Where(v => v != top && v != foot))
                {
                    bool right = v.X > mid, inboard = right == left;
                    float across = 0.43f * w * (inboard ? MirrorFit.Inboard : 1 - MirrorFit.Inboard) * (right ? 1 : -1);
                    var moved = face.Core.MinBy(p => (p - v - new Vector2(across, (p - v).Y)).Length() + MathF.Abs((p - v).Y) * 0.01f);
                    Assert.True(MathF.Abs(moved.X - v.X - across) < 1e-3f * w, $"{v} moved {moved.X - v.X:0.0000} across, not {across:0.0000}");
                    var by = moved - v;
                    if (slant == 0) Assert.True(MathF.Abs(by.Y) < 1e-4f * h, $"{v} moved {by} at slant 0");
                    if (slant == 100) Assert.True(MathF.Abs(by.Normalized().Dot(spine)) < 1e-3f, $"{v} moved {by}, not square to {spine}");
                    if (inboard) housing += by.Y;
                }
                if (slant > 100) Assert.True(housing > 0, $"{(left ? "left" : "right")} at {slant}: the housing's side moved {housing}");
                Assert.Equal(1.43f, face.Wide, 3);
            }
        }
        // a flat top and foot (two corners on each row, a box): those corners stay, the box keeps its width
        var box = MirrorFit.Drawn(plane, eye, Vector3.Up, [new(0, 0), new(0.8f, 0), new(0.8f, 1), new(0, 1)], true, 143, 0, 2)!;
        Assert.Equal(1f, box.Wide, 3);
        // a flat top over a widening body: the top's and the foot's corners stay, the corners between the rows move out level (the
        // line from the top's middle to the foot's is upright)
        var cup = MirrorFit.Drawn(plane, eye, Vector3.Up, [new(0.2f, 0), new(0.6f, 0), new(0.8f, 0.5f), new(0.6f, 1), new(0.2f, 1), new(0f, 0.5f)], true, 143, 0, 2)!;
        var cupSeen = new[] { new Vector2(0.2f, 1), new Vector2(0.6f, 1), new Vector2(0.2f, 0), new Vector2(0.6f, 0) }.Select(q => cup.See(new Vector3(q.X, q.Y, 0)));
        foreach (var v in cupSeen) Assert.Contains(cup.Core, p => (p - v).Length() < 1e-4f);
        Assert.Equal(1.43f, cup.Wide, 3);
        // the corners never past the top's row or the foot's, however far the slant turns them
        var steep = MirrorFit.Drawn(plane, eye, Vector3.Up, end, true, 250, 0, 2, MirrorFit.MaxSlant)!;
        var hs = end.Select(q => steep.See(new Vector3(q.X, q.Y, 0))).ToList();
        Assert.InRange(steep.Core.Max(p => p.Y), hs.Max(p => p.Y) - 1e-5f, hs.Max(p => p.Y) + 1e-5f);
        Assert.InRange(steep.Core.Min(p => p.Y), hs.Min(p => p.Y) - 1e-5f, hs.Min(p => p.Y) + 1e-5f);
    }

    [Fact]
    public void TheDrawnFacesRoundedTopAndFootStayOnTheEndsAndHoldItsCorners()
    {
        var (plane, eye, end) = Hexagon();
        var face = MirrorFit.Drawn(plane, eye, Vector3.Up, end, true, 143, 10, 2)!;
        var seen = end.Select(q => face.See(new Vector3(q.X, q.Y, 0))).ToList();
        float h = seen.Max(p => p.Y) - seen.Min(p => p.Y);
        var outline = GlassRound.Around(face.Core, face.Radius, 256);
        // the rounded corner's top is the end's top corner itself, its foot the end's foot: no higher, no lower
        Assert.InRange(outline.Max(p => p.Y) - seen.Max(p => p.Y), -0.001f * h, 0.001f * h);
        Assert.InRange(seen.Min(p => p.Y) - outline.Min(p => p.Y), -0.001f * h, 0.001f * h);
        foreach (var v in seen) Assert.True(GlassRound.Distance(face.Core, v) <= face.Radius + 1e-4f * h, $"{v} outside the face");
        Assert.Equal(0.1f * h, face.Radius, 4);
        Assert.Equal(0.02f * h, face.Border, 4);
        Assert.Equal(1.43f, face.Wide, 3);
        // a face as narrow as the end still holds its corners, the rounding taken out to them
        var narrow = MirrorFit.Drawn(plane, eye, Vector3.Up, end, true, 100, 10, 2)!;
        foreach (var v in seen) Assert.True(GlassRound.Distance(narrow.Core, v) <= narrow.Radius + 1e-4f * h, $"{v} outside the narrow face");
        // the outline on the plane, seen again from the seat, is the face
        foreach (var q in face.Outline(plane, 0, 16).Select(p => face.See(new Vector3(p.X, p.Y, 0))))
            Assert.InRange(GlassRound.Distance(face.Core, q) - face.Radius, -0.02f * h, 0.02f * h);
    }

}
