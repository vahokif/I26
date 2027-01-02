using Godot;
using I76.Formats.Assembly;
using I76.Formats.Tests;
using I76.Formats.Vfs;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The turned door-mirror glass reaches the corners of its housing's open end (GlassRound.Reach, TurnedGlass): for every car of the
/// install with a door mirror, every corner of the art-placed housing's end as the driver sees it lies inside the ring's outer edge,
/// and the face grows by no more than a small share for it. Without the engine: the glass placed as Cockpit places it (TurnedGlass),
/// from the car's interior model.
/// </summary>
public class MirrorReachTests
{
    /// <summary>The most a face's area (inside its ring's outer edge) may grow to reach its housing's corners.</summary>
    private const float MostGrowth = 0.07f;

    private static IEnumerable<AssetVfs> Installs()
    {
        if (TestInstall.Dir is not null) yield return TestInstall.Vfs;
        if (System.Environment.GetEnvironmentVariable("I76_NITRO_INSTALL") is { Length: > 0 } n && Directory.Exists(n)) yield return new AssetVfs(new GameInstall(n));
    }

    /// <summary>One door mirror's turned glass as Cockpit places it at the default settings, and the corners its ring must reach.</summary>
    private sealed record Placed(string Car, bool Left, List<Vector2> Hull, List<Vector2> Cover, List<Vector2> Corners, float Scale);

    private static IEnumerable<Placed> Place(AssetVfs vfs, string car)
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
            var head = part.Mesh.Faces.Where(f => !MirrorGlass.IsGlass(f)).SelectMany(f => f.Vertices).Select(v => Coords.ToGodot(part.ToModel.Apply(part.Mesh.Vertices[v.Index]))).Distinct().ToList();
            var paint = pane.Faces.SelectMany(f => f).Select(Coords.ToGodot).Distinct().ToList();
            if (head.Count == 0) continue;   // a glass with no housing: the head is the painted glass itself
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
            var hull = seen.Hull; float scale = 1;
            if (TurnedGlass.Fit(hull, cover, plane, near, back, art, paint, share, grow) is { } fit) { hull = fit.Hull; cover = fit.Cover; scale = fit.Scale; }
            yield return new Placed(car, pane.Left, hull, cover, TurnedGlass.Corners(paint, head, plane, near, back), scale);
        }
    }

    [InstallFact]
    public void EveryCornerOfTheHousingsEndLiesInsideTheFaceAndTheFaceGrowsLittle()
    {
        int share = GlassRound.DefaultShare;
        float grow = TurnedGlass.Grow(null, GlassRound.DefaultRimOut);
        int mirrors = 0, reached = 0;
        var wrong = new List<string>();
        var lines = new List<string>();
        foreach (var vfs in Installs())
            foreach (var car in vfs.Names.Where(n => n.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase)).Order())
                foreach (var p in Place(vfs, car))
                {
                    if (TurnedGlass.Ring(p.Hull, p.Cover, null, share, grow) is not { } before || TurnedGlass.Ring(p.Hull, p.Cover, p.Corners, share, grow) is not { } after) continue;
                    mirrors++;
                    string name = $"{p.Car} {(p.Left ? "left" : "right")}";
                    float worstBefore = p.Corners.Max(c => GlassRound.Distance(before.Core, c) - before.Radius);
                    float worstAfter = p.Corners.Max(c => GlassRound.Distance(after.Core, c) - after.Radius);
                    float a0 = TurnedGlass.Area(before.Core, before.Radius), a1 = TurnedGlass.Area(after.Core, after.Radius);
                    if (worstBefore > 0) reached++;
                    lines.Add(FormattableString.Invariant($"{name}: fit scale {p.Scale:0.000}; corners {p.Corners.Count}, worst past the ring before {worstBefore:+0.0000;-0.0000} after {worstAfter:+0.0000;-0.0000} (glass heights); area {a0:0.0000} to {a1:0.0000} ({(a1 / a0 - 1) * 100:0.00} %); core {before.Core.Count} to {after.Core.Count} corners, radius {after.Radius:0.0000}, band {after.Band:0.0000}"));
                    // every corner inside the outer edge, the margin in (less a hair of arithmetic)
                    if (worstAfter > -TurnedGlass.PointMargin + 1e-4f) wrong.Add($"{name}: a corner {worstAfter} past the ring");
                    if (a1 / a0 - 1 > MostGrowth) wrong.Add($"{name}: the face grew {(a1 / a0 - 1) * 100:0.0} %");
                    if (a1 < a0 - 1e-5f) wrong.Add($"{name}: the face shrank");
                    if (after.Core.Count > GlassRound.MaxCorners) wrong.Add($"{name}: {after.Core.Count} corners");
                    // the edge moves only where a corner was outside: every point of the old edge is still inside the new
                    foreach (var e in GlassRound.Around(before.Core, before.Radius, 24))
                        if (GlassRound.Distance(after.Core, e) - after.Radius > 0.02f) { wrong.Add($"{name}: the old edge at {e} is outside the new"); break; }
                }
        // I76_MIRROR_REACH_DUMP=FILE: each mirror's numbers written there (the report's table)
        if (System.Environment.GetEnvironmentVariable("I76_MIRROR_REACH_DUMP") is { Length: > 0 } dump) File.WriteAllLines(dump, lines);
        Assert.True(mirrors >= 3, $"only {mirrors} door mirrors placed");
        Assert.True(reached >= 1, "no ring left a corner outside before the reach: the test places nothing the fix changes");
        Assert.Empty(wrong);
    }

    private static List<Vector2> Box(float w, float h) => [new(0, 0), new(w, 0), new(w, h), new(0, h)];

    [Fact]
    public void ACornerOutsideTheRingIsReachedAndTheRestOfTheEdgeStays()
    {
        var core = Box(1, 0.6f);
        const float radius = 0.2f, margin = 0.004f;
        var corner = new Vector2(1.19f, 0.79f);   // past the rounded corner (the arc there is 0.2 from (1, 0.6): this is 0.269)
        Assert.True(GlassRound.Distance(core, corner) > radius);
        var reached = GlassRound.Reach(core, radius, [corner], margin);
        Assert.Equal(-margin, GlassRound.Distance(reached, corner) - radius, 4);
        // the far corners' arcs are where they were; nothing of the old shape is lost
        foreach (var e in GlassRound.Around(core, radius, 24)) Assert.True(GlassRound.Distance(reached, e) <= radius + 0.02f);
        Assert.Equal(radius, GlassRound.Distance(reached, new Vector2(-0.2f, 0.3f)), 4);
        Assert.Equal(radius, GlassRound.Distance(reached, new Vector2(0.5f, -0.2f)), 4);
        // little growth: under a quarter of what widening the whole ring to the corner would add
        float a0 = TurnedGlass.Area(core, radius), a1 = TurnedGlass.Area(reached, radius), all = TurnedGlass.Area(core, GlassRound.Distance(core, corner) + margin);
        Assert.InRange(a1 - a0, 1e-5f, (all - a0) * 0.25f);
    }

    [Fact]
    public void AGlassPastItsPicturesBoxGrowsTheBoxEvenly()
    {
        var box = (Min: new Vector2(0, 0), Max: new Vector2(1, 1));
        // inside the box: the picture as it was
        Assert.Equal(box, GlassRound.Holding(box, (new Vector2(0.1f, 0.05f), new Vector2(0.9f, 1f))));
        // 4 % past its top: the box 8 % larger both ways about its middle (the view's proportions kept), holding the glass
        var grown = GlassRound.Holding(box, (new Vector2(0.1f, 0.05f), new Vector2(0.9f, 1.04f)));
        Assert.Equal(1.04f, grown.Max.Y, 4);
        Assert.Equal(grown.Max.X - grown.Min.X, grown.Max.Y - grown.Min.Y, 4);
        Assert.Equal(new Vector2(0.5f, 0.5f), (grown.Min + grown.Max) / 2);
    }

    [Fact]
    public void CornersAlreadyInsideChangeNothingAndTheCoreKeepsTheShadersCornerCount()
    {
        var core = Box(1, 0.6f);
        Assert.Equal(core, GlassRound.Reach(core, 0.2f, [new(0.5f, 0.3f), new(1.1f, 0.7f), new(-0.19f, 0.3f)], 0.004f));
        // a ring of many corners outside: the core holds them all in at most the shader's corners
        var many = Enumerable.Range(0, 20).Select(i => new Vector2(0.5f + 0.9f * MathF.Cos(i * MathF.PI / 10), 0.3f + 0.7f * MathF.Sin(i * MathF.PI / 10))).ToList();
        var reached = GlassRound.Reach(core, 0.2f, many, 0.004f);
        Assert.InRange(reached.Count, 3, GlassRound.MaxCorners);
        foreach (var c in many) Assert.True(GlassRound.Distance(reached, c) <= 0.2f - 0.004f + 1e-4f);
    }
}
