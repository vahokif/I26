using Godot;

namespace I76.Game.Sim;

/// <summary>
/// The turned door-mirror glass's outline (side_mirror_face (MirrorTuning)=turned, the default; docs/deviations.md, Door-mirror face),
/// without the engine: the glass as the driver sees it (MirrorGlass.Picture), the plane its picture coordinates map onto, the
/// outline its ring covers (GlassRound.Housing, Cover's tucked corners), its fit within the art-placed housing's height
/// (DoorFace.FitTurned) and the corners of the housing's open end the ring must reach (Corners, GlassRound.Reach). Cockpit draws
/// what this places; a test places it for every car of an install.
/// </summary>
public static class TurnedGlass
{
    /// <summary>How far inside the ring's outer edge the outline's corners lie, in the glass's heights (about a pixel at 3440x1440).</summary>
    public const float PointMargin = 0.004f;
    /// <summary>How far past the ring's outer edge a corner of the art's housing end is taken under it by the outline itself (Cover), in the glass's heights.</summary>
    public const float Tuck = 0.05f;
    /// <summary>How far toward the eye the glass's mesh stands off the pane, metres.</summary>
    public const float Lift = 0.003f;

    /// <summary>A pane as seen: each face's corners lifted toward the eye (Godot axes, the glass's frame) with their picture coordinates (u, v: 0..1), the picture's width over its height, the plane the shader's units (u times Aspect, v) map onto, and the glass's convex outline in those units.</summary>
    public sealed record Seen(List<Vector3[]> Faces, System.Numerics.Vector2[][] Uv, float Aspect, (Vector3 O, Vector3 A, Vector3 B)? Plane, List<Vector2> Hull);

    /// <summary>
    /// A pane's glass as the driver sees it: <paramref name="pane"/> as the art places it (game axes), turned by <paramref name="turn"/>
    /// about <paramref name="pivot"/> for its picture coordinates (the eye's, <paramref name="gameEye"/>); <paramref name="near"/> the
    /// eye in the glass's own frame (Godot axes), toward which each corner is lifted.
    /// </summary>
    public static Seen See(I76.Formats.Assembly.MirrorGlass.Pane pane, System.Numerics.Quaternion turn, System.Numerics.Vector3 pivot, System.Numerics.Vector3 gameEye, Vector3 near)
    {
        var seen = pane with { Faces = pane.Faces.Select(f => f.Select(p => pivot + System.Numerics.Vector3.Transform(p - pivot, turn)).ToArray()).ToList() };
        var (uvs, aspect) = I76.Formats.Assembly.MirrorGlass.Picture(seen, gameEye);
        var faces = pane.Faces.Select(f => f.Select(q => { var g = Coords.ToGodot(q); return g + (near - g).Normalized() * Lift; }).ToArray()).ToList();
        var pts = new List<(Vector2, Vector3)>();
        for (int f = 0; f < faces.Count; f++)
            for (int k = 1; k + 1 < faces[f].Length; k++)
                foreach (var i in new[] { 0, k, k + 1, 0, k + 1, k })
                    pts.Add((new Vector2(uvs[f][i].X * aspect, uvs[f][i].Y), faces[f][i]));
        var hull = GlassRound.Hull(uvs.SelectMany(f => f).Select(q => new Vector2(q.X * aspect, q.Y)));
        return new Seen(faces, uvs, aspect, GlassRound.Plane(pts), hull);
    }

    /// <summary>The ring's reach past the outline it covers, in the glass's heights, for side_mirror_rim_out (MirrorTuning) (or its hook's value): the turned glass keeps at least GlassRound.RoundedRimOut of the moulding's widths.</summary>
    public static float Grow(string? hook, int setting) => GlassRound.Out(hook, Math.Max(setting, GlassRound.RoundedRimOut)).Widths * MirrorRim.OuterShare;

    /// <summary>Points of the art-placed housing (the head's frame) as the eye sees them on the turned glass's plane, picture units; <paramref name="back"/> takes the head's frame to the turned glass's.</summary>
    public static List<Vector2> OnPlane(IEnumerable<Vector3> pts, (Vector3 O, Vector3 A, Vector3 B) plane, Vector3 near, Transform3D back) =>
        [.. pts.Select(q => GlassRound.Seen(near, plane, back * q)).Where(q => q.HasValue).Select(q => q!.Value.Uv)];

    /// <summary>
    /// The turned glass's outline to cover: the turned head's (<paramref name="cover"/>, as side_mirror_head=turned has it) and the
    /// corners of the art-placed housing's end and painted glass (<paramref name="art"/>, as seen on the plane) that the eye sees just
    /// past the ring's outer edge (within Tuck of its heights), so no point of the housing's end shows past the ring; the housing's
    /// body, further out, shows behind the glass as the turned head's does.
    /// </summary>
    public static List<Vector2> Cover(List<Vector2> hull, List<Vector2> cover, IEnumerable<Vector2> art, int share, float grow)
    {
        // the ring's outer edge as RoundGlass draws it (GlassRound.EvenShape for the turned glass's reach)
        if (GlassRound.Shape(hull, share) is not { } shape) return cover;
        var outer = GlassRound.EvenShape(cover, shape.R, grow, PointMargin, MirrorRim.RingWidth(grow));
        var tucked = art.Where(uv => GlassRound.Distance(outer.Core, uv) - outer.E - outer.Over is > 0 and < Tuck).ToList();
        var h = GlassRound.Hull([.. cover, .. tucked]);
        return tucked.Count > 0 && h.Count <= GlassRound.MaxCorners ? h : cover;
    }

    /// <summary>
    /// The turned glass kept within the art-placed housing's height as the driver sees it (DoorFace.FitTurned): its ring's top no
    /// higher than the housing's top and its bottom no lower than its bottom, the glass shifted and, where it is taller, scaled; its
    /// sides still wrap the housing's end. The screen's up on the glass's plane is the cockpit's up through the cover's middle as the
    /// eye sees it. <paramref name="art"/> the housing's and its painted glass's points, <paramref name="paint"/> the painted glass's
    /// alone (the head's frame).
    /// </summary>
    public static (List<Vector2> Hull, List<Vector2> Cover, float Scale, float Wide, Vector2 Shift, float Top, float Bottom, float Left)? Fit(
        List<Vector2> hull, List<Vector2> cover, (Vector3 O, Vector3 A, Vector3 B) plane, Vector3 near, Transform3D back,
        IEnumerable<Vector3> art, IEnumerable<Vector3> paint, int share, float grow)
    {
        if (cover.Count < 3) return null;
        var artSeen = OnPlane(art, plane, near, back);
        if (artSeen.Count == 0) return null;
        // the end's painted glass: its corners must stay under the ring
        var paintSeen = OnPlane(paint, plane, near, back);
        var c = cover.Aggregate(Vector2.Zero, (a, b) => a + b) / cover.Count;
        var mid = plane.O + plane.A * c.X + plane.B * c.Y;
        if (GlassRound.Seen(near, plane, mid + back.Basis * Vector3.Up * 0.01f) is not { } above) return null;
        var up = above.Uv - c;
        if (up.LengthSquared() < 1e-12f) return null;
        // screen heights from the eye, looking ahead and looking at the glass: a pinhole camera's row (rise over run along its axis)
        Func<Vector2, Vector2> View(Vector3 fwd)
        {
            var f = fwd.Normalized();
            if ((mid - near).Dot(f) < 0) f = -f;   // the car's forward as the eye faces it (the glass ahead of the eye)
            var camUp = (back.Basis * Vector3.Up - f * (back.Basis * Vector3.Up).Dot(f)).Normalized();
            var camRight = f.Cross(camUp);
            return q => { var w = plane.O + plane.A * q.X + plane.B * q.Y - near; float z = MathF.Max(w.Dot(f), 1e-4f); return new Vector2(w.Dot(camRight) / z, w.Dot(camUp) / z); };
        }
        var views = new List<Func<Vector2, Vector2>> { View(back.Basis * Vector3.Forward), View(mid - near) };
        return DoorFace.FitTurned(hull, cover, artSeen, paintSeen, up, share, grow, PointMargin, MirrorRim.RingWidth(grow), Tuck, views);
    }

    /// <summary>
    /// The corners of the art-placed housing's open end the ring must reach, as the eye sees them on the turned glass's plane: the
    /// end's painted glass's corners (<paramref name="paint"/>, the head's frame) and the housing's own points on that end
    /// (<paramref name="head"/>'s within GlassRound.HousingDepth behind the painted glass's plane, its rim). The housing's body and
    /// arm, further back, are not the end: they show behind and beside the glass.
    /// </summary>
    public static List<Vector2> Corners(IReadOnlyList<Vector3> paint, IEnumerable<Vector3> head, (Vector3 O, Vector3 A, Vector3 B) plane, Vector3 near, Transform3D back)
    {
        if (paint.Count < 3) return [];
        return GlassRound.Hull(OnPlane(End(paint, head), plane, near, back));
    }

    /// <summary>The points of the art-placed housing's open end (the head's frame): its painted glass's corners and the housing's own points within GlassRound.HousingDepth of that glass's plane.</summary>
    public static List<Vector3> End(IReadOnlyList<Vector3> paint, IEnumerable<Vector3> head)
    {
        if (paint.Count < 3) return [.. paint];
        var mid = paint.Aggregate(Vector3.Zero, (a, b) => a + b) / paint.Count;
        // the end's plane: the painted glass's own (Newell's normal about its middle is order-dependent for a point soup: least squares by its thinnest extent)
        var n = Thinnest(paint, mid);
        return [.. paint.Concat(head.Where(q => MathF.Abs((q - mid).Dot(n)) <= GlassRound.HousingDepth)).Distinct()];
    }

    /// <summary>The direction a flat set of points is thinnest along (its plane's normal): of the cross products of its points' offsets from <paramref name="mid"/>, their sign-aligned sum.</summary>
    private static Vector3 Thinnest(IReadOnlyList<Vector3> pts, Vector3 mid)
    {
        var n = Vector3.Zero;
        for (int i = 0; i < pts.Count; i++)
            for (int j = i + 1; j < pts.Count; j++)
            {
                var c = (pts[i] - mid).Cross(pts[j] - mid);
                n += c.Dot(n) < 0 ? -c : c;
            }
        return n.LengthSquared() > 1e-20f ? n.Normalized() : Vector3.Up;
    }

    /// <summary>
    /// The ring a turned glass is drawn with, as RoundGlass sets the shader: the outer edge's core and radius (the edge is the core
    /// widened by Radius), and the band's width; the glass's own edge is the outer edge inset by Band. Before the reach: the even ring
    /// round <paramref name="cover"/> (GlassRound.EvenShape); with <paramref name="corners"/>, taken out to each it left outside
    /// (GlassRound.Reach). Null where the glass cannot be rounded (the pane's own faces are drawn).
    /// </summary>
    public static (List<Vector2> Core, float Radius, float Band, float E, float Over)? Ring(IReadOnlyList<Vector2> hull, IReadOnlyList<Vector2> cover, IReadOnlyList<Vector2>? corners, int share, float grow)
    {
        if (GlassRound.Shape(hull, share) is not { } shape) return null;
        float band = MirrorRim.RingWidth(grow);
        var es = GlassRound.EvenShape(cover, shape.R, grow, PointMargin, band);
        var core = corners is { Count: > 0 } ? GlassRound.Reach(es.Core, es.E + es.Over, corners, PointMargin) : es.Core;
        return (core, es.E + es.Over, band, es.E, es.Over);
    }

    /// <summary>The area inside a convex polygon widened by <paramref name="radius"/>: the polygon's, its sides' strips and the corners' circle.</summary>
    public static float Area(IReadOnlyList<Vector2> core, float radius)
    {
        float a = 0, p = 0;
        for (int i = 0; i < core.Count; i++)
        {
            var u = core[i]; var v = core[(i + 1) % core.Count];
            a += u.X * v.Y - u.Y * v.X; p += (v - u).Length();
        }
        return MathF.Abs(a) / 2 + p * radius + MathF.PI * radius * radius;
    }
}
