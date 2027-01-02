using Godot;

namespace I76.Game.Sim;

/// <summary>
/// The door-mirror face fitted to its housing as the driver sees it (side_mirror_fit (MirrorTuning), I76_SIDE_MIRROR_FIT; docs/deviations.md,
/// Door-mirror face): the rule is that the face (glass and rim) stands no higher on screen than the housing's open end and no lower,
/// its top on the end's top and its bottom on the end's bottom, and that no corner of the end shows past it; to cover a corner it may
/// reach sideways. The versions offered for review beside the face as it is (Main):
/// Slab (a), the turned glass's ring cut at the end's top and bottom rows as seen from the seat and widened along them until its
/// rounded corners hold the end's; Art (b), the view on the housing's own painted end with a thin rim inside its edge; Outline (c),
/// that end with the glass's corners a little round and the rim's dark out to its edge; Live (d), Slab with the cut made again every
/// frame from the eye where it is (the head tracker's position), in the shader; Drawn (e, the default), as it was drawn on a capture: the
/// art's end widened with straight edges, its corners rounded and a dark border of even width round it (<see cref="Drawn"/>).
/// </summary>
public static class MirrorFit
{
    public enum Kind { Main, Slab, Art, Outline, Live, Drawn }

    /// <summary>The modern look's face: e, the one chosen.</summary>
    public const Kind Default = Kind.Drawn;

    /// <summary>The setting's and the hook's words: a to e (or the names), none for the face as it is; anything else (no word) the default.</summary>
    public static Kind Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "a" or "slab" => Kind.Slab, "b" or "art" => Kind.Art, "c" or "outline" => Kind.Outline, "d" or "live" => Kind.Live, "e" or "drawn" => Kind.Drawn,
        "none" or "main" or "off" => Kind.Main, _ => Default,
    };

    /// <summary>The word shell.cfg keeps for a kind: none for the face as it is.</summary>
    public static string Word(Kind kind) => kind switch { Kind.Slab => "a", Kind.Art => "b", Kind.Outline => "c", Kind.Live => "d", Kind.Drawn => "e", _ => "none" };

    /// <summary>
    /// e's levers (side_mirror_fit_width (MirrorTuning), _slant, _round, _border): how far the side corners move out (the face's width as
    /// seen, percent of the end's) and which way (Slant); its corners' radius and its border's width, percent of its height. The width
    /// and border are measured on the drawing (1.43 times as wide; a border 2.2 % of the height between its half-tone edges,
    /// which the shader's edges, blended in linear light, draw at 2.5: the border's inner edge reads a third of a pixel in); the
    /// corners twice the drawing's 5 %, asked for at its review.
    /// </summary>
    public const int DefaultWidth = 115, DefaultRound = 10, DefaultSlant = 125;
    public const float DefaultBorder = 2.5f;
    public const int MinWidth = 100, MaxWidth = 250, MaxRound = 40, MaxBorder = 20, MaxSlant = 150;

    /// <summary>side_mirror_fit_far (MirrorTuning)'s default and most: the far door mirror's face as wide for its height as the near one's finished face (100), or as the near one's rule leaves it (0).</summary>
    public const int DefaultFar = 100, MaxFar = 100;

    /// <summary>The widest a face is made, percent of its end's width: the far mirror's matched face (the Piranha's right end is a third as wide as it is tall as the seat sees it).</summary>
    public const int MaxSpread = 800;

    /// <summary>A face's width over its height as the seat sees it (its rounded outline).</summary>
    public static float Ratio(DrawnFace face)
    {
        var o = GlassRound.Around(face.Core, face.Radius, 64);
        return (o.Max(q => q.X) - o.Min(q => q.X)) / MathF.Max(o.Max(q => q.Y) - o.Min(q => q.Y), 1e-9f);
    }

    /// <summary>
    /// The far door mirror's width for e (percent of its end's, as Drawn takes it): the far mirror (the one further from the eye) is
    /// to look like the near one's finished face seen from further away, so its side corners are spread (by the same rule, its top
    /// and foot pinned) until its width over its height as the seat sees it is the near face's (<paramref name="near"/>), its area so
    /// about k squared times the near face's (k its end's height over the near end's, as seen); its corners' radius and border the same
    /// share of its own height as the near face's. <paramref name="far"/> percent of the way from the near rule's
    /// <paramref name="width"/> to that; the near rule's width where the far end is already as wide.
    /// </summary>
    public static float FarWidth(DrawnFace near, (Vector3 O, Vector3 A, Vector3 B) plane, Vector3 eye, Vector3 up, IReadOnlyList<Vector2> end, bool left, int width, int round, float border, int slant, int far)
    {
        float Of(float w) => Drawn(plane, eye, up, end, left, w, round, border, slant) is { } f ? Ratio(f) : 0f;
        float from = Of(width), to = Ratio(near);
        if (far <= 0 || from <= 0 || from >= to) return width;
        float want = from + (to - from) * Math.Clamp(far, 0, MaxFar) / 100f, lo = width, hi = MaxSpread;
        if (Of(hi) <= want) return hi;
        for (int i = 0; i < 30; i++) { float m = (lo + hi) / 2; if (Of(m) < want) lo = m; else hi = m; }
        return hi;
    }

    /// <summary>
    /// e's side corners' way out, percent of the turn from level (0) to square to the line from the face's top to its foot (100): the
    /// drawing's corners lie square to that line (within 7 pixels at 3440x1440, against 14 moved level), and its review asked for
    /// them a little higher still on the housing's side (125: on the Piranha's left 4 pixels higher than at 100, the outboard side's 3
    /// lower), at most <see cref="MaxSlant"/>. The turn follows the line's lean, so a right mirror's is the left's mirrored.
    /// </summary>
    public static float SlantAngle(Vector2 square, int slant) =>
        Math.Clamp(MathF.Atan2(square.Y, square.X) * Math.Clamp(slant, 0, MaxSlant) / 100f, -MaxTurn, MaxTurn);

    /// <summary>How far inside the top's row and the foot's a side corner stays when the slant turns it toward one, in the end's heights: a corner taken onto a row made a flat top that an eye off the seat sees stand above the housing (the CC cars' left, 6 % with the eye 3 cm down).</summary>
    public const float RowRoom = 0.1f;

    /// <summary>The steepest a side corner's way out may run, radians (75 degrees from level).</summary>
    private const float MaxTurn = 75f * MathF.PI / 180f;

    /// <summary>
    /// e's share of the widening on the inboard side (the housing's body: the driver's right for the left mirror, left for the right):
    /// the drawing moves its right side's corners about 30 pixels and its left's 24 on an end 126 wide (3440x1440), so the glass reaches
    /// over the housing's wall beside the end and stands a little past the housing's outline outboard.
    /// </summary>
    public const float Inboard = 0.55f;

    /// <summary>Outline's corner radius, percent of the end's shorter side as seen (GlassRound's share).</summary>
    public const int OutlineShare = 12;

    /// <summary>How far past the seat's top and bottom rows Live's ring is left standing for the shader to cut, in the glass's heights (the head 10 cm off the seat moves the rows about half of it).</summary>
    public const float Slack = 0.08f;

    /// <summary>How much further along the rows Live's ring holds each corner than the seat needs, in the glass's heights: the end's corners move about that far across the glass with the head 5 cm off the seat.</summary>
    public const float Aside = 0.03f;

    /// <summary>How near a row a corner of the end is one of the row's own, in the glass's heights.</summary>
    public const float OnRow = 0.004f;

    /// <summary>A half-plane of the glass's plane, picture units: inside where N.q is at most C.</summary>
    public readonly record struct Line(Vector2 N, float C)
    {
        /// <summary>How far past the line a point lies (negative inside), picture units.</summary>
        public float Past(Vector2 q) => (N.Dot(q) - C) / N.Length();
        /// <summary>The line moved outward by <paramref name="d"/>.</summary>
        public Line Out(float d) => new(N, C + d * N.Length());
    }

    /// <summary>
    /// The screen rows of the end's highest and lowest corners as lines on the glass's plane: a level camera at <paramref name="eye"/>
    /// (<paramref name="up"/> the car's up; all in the plane's frame) looking at the corners' middle; a screen row is a plane through
    /// the eye, so a straight line on the glass. Top's inside is below it, Bottom's above it.
    /// </summary>
    public static (Line Top, Line Bottom)? Rows((Vector3 O, Vector3 A, Vector3 B) plane, Vector3 eye, Vector3 up, IReadOnlyList<Vector2> corners)
    {
        if (corners.Count < 3) return null;
        var c = corners.Aggregate(Vector2.Zero, (a, b) => a + b) / corners.Count;
        var f = plane.O + plane.A * c.X + plane.B * c.Y - eye;
        if (f.LengthSquared() < 1e-10f) return null;
        f = f.Normalized();
        var camUp = up - f * up.Dot(f);
        if (camUp.LengthSquared() < 1e-10f) return null;
        camUp = camUp.Normalized();
        float Row(Vector2 q) { var w = plane.O + plane.A * q.X + plane.B * q.Y - eye; return w.Dot(camUp) / MathF.Max(w.Dot(f), 1e-5f); }
        float top = corners.Max(Row), bottom = corners.Min(Row);
        // row(q) <= y is w.(camUp - y f) <= 0, with w = O - eye + A u + B v
        Line Below(float y) { var g = camUp - f * y; return new Line(new Vector2(plane.A.Dot(g), plane.B.Dot(g)), -(plane.O - eye).Dot(g)); }
        var t = Below(top); var b = Below(bottom);
        if (t.N.LengthSquared() < 1e-12f || b.N.LengthSquared() < 1e-12f) return null;
        return (t, new Line(-b.N, -b.C));
    }

    /// <summary>A convex polygon cut to a line's inside.</summary>
    public static List<Vector2> Clip(List<Vector2> poly, Line line)
    {
        var o = new List<Vector2>();
        for (int k = 0; k < poly.Count; k++)
        {
            var p = poly[k]; var q = poly[(k + 1) % poly.Count];
            float fp = -line.Past(p), fq = -line.Past(q);
            if (fp >= 0) o.Add(p);
            if ((fp >= 0) != (fq >= 0)) o.Add(p + (q - p) * (fp / (fp - fq)));
        }
        return o;
    }

    /// <summary>
    /// The ring's outer edge (a convex core widened by <paramref name="radius"/>, as the shader draws it) kept between the end's top
    /// and bottom rows and holding every corner of the end: the ring's own outline (its core's sides moved out by the radius) and the
    /// end's <paramref name="corners"/>, cut at the two rows, and its corners rounded by the radius again (eroded: the new core). A
    /// corner lying on a row is held only by the flat run of that row, so the outline is taken along the row past it, each way, by
    /// the least that leaves it on the flat run: the face grows sideways there, never up or down. Null where no such outline holds
    /// the corners. Wide: the furthest it was taken along a row (glass heights). With <paramref name="slack"/> the core is left that
    /// far past both rows (Live: the shader cuts it at the rows as the eye sees them each frame, with the same corner radius), and with
    /// <paramref name="aside"/> it holds every corner that much further along the rows each way (the head moved shifts the end across the glass).
    /// </summary>
    public static (List<Vector2> Core, float Wide)? Slab(IReadOnlyList<Vector2> core, float radius, IReadOnlyList<Vector2> corners, Line top, Line bottom, float margin, float slack = 0, float aside = 0)
    {
        if (core.Count < 3 || corners.Count == 0 || radius <= 0) return null;
        var ring = DoorFace.Offset(core, radius);
        var along = new Vector2(-top.N.Y, top.N.X).Normalized();
        var reach = new List<(Vector2 From, Vector2 Dir)>();
        foreach (var v in corners)
            if (top.Past(v) > -OnRow || bottom.Past(v) > -OnRow) { reach.Add((v, along)); reach.Add((v, -along)); }
        var by = new float[reach.Count];
        List<Vector2> Cut(float wider)
        {
            IEnumerable<Vector2> pts = [.. ring, .. corners, .. reach.Select((r, i) => r.From + r.Dir * (by[i] + wider))];
            if (wider > 0) pts = pts.Concat(corners.SelectMany(v => new[] { v + along * wider, v - along * wider }));
            return Clip(Clip(GlassRound.Hull(pts), top), bottom);
        }
        List<Vector2> Rounded(List<Vector2> poly)
        {
            var c = poly.Count >= 3 ? GlassRound.Erode(GlassRound.Hull(poly), radius) : [];
            // at most the shader's corners: the corner whose loss takes least from the core goes (the core only shrinks: still inside the rows)
            while (c.Count > GlassRound.MaxCorners)
            {
                int drop = 0; float least = float.MaxValue;
                for (int i = 0; i < c.Count; i++)
                {
                    Vector2 a = c[(i + c.Count - 1) % c.Count], b = c[i], d = c[(i + 1) % c.Count];
                    float area = MathF.Abs((b.X - a.X) * (d.Y - a.Y) - (b.Y - a.Y) * (d.X - a.X));
                    if (area < least) { least = area; drop = i; }
                }
                c.RemoveAt(drop);
            }
            return c;
        }
        bool Covers()
        {
            var c = Rounded(Cut(0));
            if (c.Count < 3) return false;
            foreach (var v in corners)
            {
                // a corner on a row lies on the edge itself; one further in, the margin inside
                float room = MathF.Max(0f, -MathF.Max(top.Past(v), bottom.Past(v)));
                if (GlassRound.Distance(c, v) - radius > 1e-4f - MathF.Min(margin, room)) return false;
            }
            return true;
        }
        // the least reach that holds every corner with all the reaches equal, then each brought in as far as the others allow
        const float Most = 1.5f;
        if (!Covers())
        {
            float lo = 0, hi = Most;
            Array.Fill(by, hi);
            if (!Covers()) return null;
            for (int k = 0; k < 22; k++) { Array.Fill(by, (lo + hi) / 2); if (Covers()) hi = (lo + hi) / 2; else lo = (lo + hi) / 2; }
            Array.Fill(by, hi);
            for (int i = 0; i < by.Length; i++)
            {
                float was = by[i];
                by[i] = 0;
                if (Covers()) continue;
                lo = 0; hi = was;
                for (int k = 0; k < 22; k++) { by[i] = (lo + hi) / 2; if (Covers()) hi = by[i]; else lo = by[i]; }
                by[i] = hi;
            }
        }
        var poly = Cut(aside);
        if (slack > 0)
        {
            // the flat runs carried past their rows, square to them: the shader's cut finds the same width wherever the eye puts the rows
            var nt = top.N.Normalized(); var nb = bottom.N.Normalized();
            poly = GlassRound.Hull([.. poly, .. poly.Where(v => top.Past(v) > -1e-4f).Select(v => v + nt * slack), .. poly.Where(v => bottom.Past(v) > -1e-4f).Select(v => v + nb * slack)]);
        }
        var made = Rounded(poly);
        return made.Count >= 3 ? (made, by.Length == 0 ? 0f : by.Max()) : null;
    }

    /// <summary>
    /// e's face, made on the seat's screen as it was drawn on a capture: a level camera at the seat's eye looking at the end's middle (View),
    /// its forward, right and up (the glass's frame); in its units (tangents across and up) the face's core, its corners' radius (its
    /// outline is the core widened by it) and the border's width inside that outline, and the width the face came to over the end's.
    /// The shader finds each pixel's place on this screen from its point on the glass's plane, so the face is fixed to the housing and
    /// exactly as drawn from the seat (on the glass's own plane the inboard side, nearer the eye, is half as large again as the outboard).
    /// </summary>
    public sealed record DrawnFace(List<Vector2> Core, float Radius, float Border, float Wide, Vector3 Eye, Vector3 Forward, Vector3 Right, Vector3 Up)
    {
        /// <summary>A point (the glass's frame) on the seat's screen.</summary>
        public Vector2 See(Vector3 p) { var w = p - Eye; float z = MathF.Max(w.Dot(Forward), 1e-5f); return new Vector2(w.Dot(Right) / z, w.Dot(Up) / z); }

        /// <summary>Where the seat's ray through a point of its screen meets the glass's plane, picture units; null along the plane.</summary>
        public Vector2? OnPlane((Vector3 O, Vector3 A, Vector3 B) plane, Vector2 q) => GlassRound.Seen(Eye, plane, Eye + Forward + Right * q.X + Up * q.Y)?.Uv;

        /// <summary>The face's outline widened by <paramref name="grow"/> (screen units), on the glass's plane in picture units: the points a mesh holding it is the hull of.</summary>
        public List<Vector2> Outline((Vector3 O, Vector3 A, Vector3 B) plane, float grow = 0, int steps = 16) =>
            [.. GlassRound.Around(Core, Math.Max(Radius + grow, 1e-6f), steps).Select(q => OnPlane(plane, q)).Where(q => q.HasValue).Select(q => q!.Value)];
    }

    /// <summary>
    /// e: the art's end widened as it was drawn on a capture. <paramref name="end"/> is the housing end's corners as the eye sees them on the
    /// glass's plane (picture units), made on the seat's screen (DrawnFace). Its top corner and its foot corner (every corner on its
    /// highest row and on its lowest, a flat top's two) stay exactly where the model has them, so the model's edges still meet there;
    /// each other corner moves out, away from the vertical line through the end's middle, the two sides' together by
    /// <paramref name="width"/> percent less 100 of the end's width across, the inboard side's corners <paramref name="inboard"/> of that
    /// and the outboard side's the rest (each side's alike, as the drawing moves them), along a way turned from level toward square to
    /// the line from the top to the foot by <paramref name="slant"/> percent (SlantAngle: up on the side that line leans away from, down
    /// on the other), none taken nearer the top's row or the foot's than RowRoom; straight edges join the moved corners and the fixed
    /// ones. Its corners are then rounded by <paramref name="round"/> percent of the end's height, a corner on a row being the top
    /// (or foot) of its rounded corner, so the face neither stands past the rows nor leaves that corner out; <paramref name="border"/>
    /// percent of the height is the dark border drawn inside its outline. Wide is the corners' width over the end's. Null where the end
    /// gives no face.
    /// </summary>
    public static DrawnFace? Drawn((Vector3 O, Vector3 A, Vector3 B) plane, Vector3 eye, Vector3 up, IReadOnlyList<Vector2> end, bool left, float width, int round, float border, int slant = DefaultSlant, float inboard = Inboard)
    {
        if (end.Count < 3) return null;
        var c = end.Aggregate(Vector2.Zero, (a, q) => a + q) / end.Count;
        var f = (plane.O + plane.A * c.X + plane.B * c.Y - eye).Normalized();
        var camUp = up - f * up.Dot(f);
        if (camUp.LengthSquared() < 1e-10f) return null;
        camUp = camUp.Normalized();
        var seat = new DrawnFace([], 0, 0, 0, eye, f, f.Cross(camUp), camUp);
        var hull = GlassRound.Hull(end.Select(q => seat.See(plane.O + plane.A * q.X + plane.B * q.Y)));
        if (hull.Count < 3) return null;
        float top = hull.Max(q => q.Y), foot = hull.Min(q => q.Y), h = top - foot;
        if (h < 1e-6f) return null;
        float r = Math.Clamp(round, 0, MaxRound) / 100f * h, b = Math.Clamp(border, 0f, MaxBorder) / 100f * h, onRow = OnRow * h;
        float x0 = hull.Min(q => q.X), x1 = hull.Max(q => q.X), mid = (x0 + x1) / 2;
        if (x1 - x0 < 1e-9f) return null;
        bool OnRows(Vector2 v) => v.Y > top - onRow || v.Y < foot + onRow;
        // the left mirror's housing lies to the driver's right of its end, the right one's to the left
        float grow = (Math.Clamp(width, MinWidth, MaxSpread) / 100f - 1) * (x1 - x0), right = grow * (left ? inboard : 1 - inboard);
        // the way out: from level toward square to the line from the top (the middle of a flat top's corners) to the foot
        Vector2 Middle(IEnumerable<Vector2> pts) => pts.Aggregate(Vector2.Zero, (a, q) => a + q) / pts.Count();
        var spine = Middle(hull.Where(v => v.Y > top - onRow)) - Middle(hull.Where(v => v.Y < foot + onRow));
        var square = new Vector2(spine.Y, -spine.X);
        if (square.X < 0) square = -square;
        float rise = MathF.Tan(SlantAngle(square, slant));
        // a side corner kept RowRoom of the height inside the top's row and the foot's (where it was not nearer already), so the top
        // and foot corners stay the face's top and foot from an eye off the seat too
        float room = RowRoom * h;
        Vector2 Out(Vector2 v)
        {
            var p = v + new Vector2(1, rise) * (v.X > mid ? right : right - grow);
            return new Vector2(p.X, Math.Clamp(p.Y, Math.Min(v.Y, foot + room), Math.Max(v.Y, top - room)));
        }
        var moved = hull.Select(v => OnRows(v) || v.X == mid ? v : Out(v)).ToList();
        var w = Clip(Clip(GlassRound.Hull([.. hull, .. moved]), new Line(new Vector2(0, 1), top)), new Line(new Vector2(0, -1), -foot));
        if (w.Count < 3) return null;
        // a corner on a row stays the top of its rounded corner: the corner's centre the radius below it
        var held = hull.Where(v => v.Y > top - onRow).Select(v => v - new Vector2(0, r)).Concat(hull.Where(v => v.Y < foot + onRow).Select(v => v + new Vector2(0, r)));
        var made = Fewest(r > 0 ? GlassRound.Hull([.. GlassRound.Erode(GlassRound.Hull(w), r), .. held]) : GlassRound.Hull(w));
        if (made.Count < 3) return null;
        // a corner off the rows that a rounded corner left outside (a width that moved nothing): the outline taken out to it
        var off = hull.Where(v => !OnRows(v)).ToList();
        float margin = TurnedGlass.PointMargin * h;
        if (r > 0 && off.Any(v => GlassRound.Distance(made, v) > r - margin)) made = GlassRound.Reach(made, r, off, margin);
        return seat with { Core = made, Radius = r, Border = b, Wide = (w.Max(q => q.X) - w.Min(q => q.X)) / (x1 - x0) };
    }

    /// <summary>
    /// e's face for one door mirror: the near rule's; or, for the far mirror of a pair (<paramref name="near"/>, the near one's
    /// finished face), spread to the near face's proportions (FarWidth, <paramref name="far"/> percent of the way). Both on their
    /// end's own plane: the far end runs nearly edge-on to the eye (the Piranha's right 79 degrees off its face), so its matched face
    /// reaches far along that plane (34 cm from the end's middle, 1.11 to 1.68 m from the eye), but a face on any plane turned toward
    /// the seat, even a tenth of the way, leaves a corner of the narrow end showing past it with the eye 4 cm up or down (0.6 % of its
    /// height, 1.5 % turned all the way), the end's corners lying up to 6 cm deep about the line between its top and foot.
    /// </summary>
    public static DrawnFace? Face((Vector3 O, Vector3 A, Vector3 B) plane, Vector3 eye, Vector3 up, IReadOnlyList<Vector2> end, bool left, int width, int round, float border, int slant, DrawnFace? near = null, int far = DefaultFar) =>
        Drawn(plane, eye, up, end, left, near is null ? width : FarWidth(near, plane, eye, up, end, left, width, round, border, slant, far), round, border, slant);

    /// <summary>A convex core cut to the shader's corners at most: the corner whose loss takes least from it goes, in turn.</summary>
    private static List<Vector2> Fewest(List<Vector2> c)
    {
        while (c.Count > GlassRound.MaxCorners)
        {
            int drop = 0; float least = float.MaxValue;
            for (int i = 0; i < c.Count; i++)
            {
                Vector2 a = c[(i + c.Count - 1) % c.Count], b = c[i], d = c[(i + 1) % c.Count];
                float area = MathF.Abs((b.X - a.X) * (d.Y - a.Y) - (b.Y - a.Y) * (d.X - a.X));
                if (area < least) { least = area; drop = i; }
            }
            c.RemoveAt(drop);
        }
        return c;
    }

    /// <summary>
    /// A level camera's view from <paramref name="eye"/> toward <paramref name="at"/> (<paramref name="up"/> the car's up): a point's
    /// place on its screen, across and up, in tangents. The rule's measure: a face's and its housing's heights are compared in it.
    /// </summary>
    public static Func<Vector3, Vector2> View(Vector3 eye, Vector3 at, Vector3 up)
    {
        var f = (at - eye).Normalized();
        var camUp = (up - f * up.Dot(f)).Normalized();
        var right = f.Cross(camUp);
        return p => { var w = p - eye; float z = MathF.Max(w.Dot(f), 1e-5f); return new Vector2(w.Dot(right) / z, w.Dot(camUp) / z); };
    }

    /// <summary>
    /// The rule measured in one view: a face's outline and its housing end's corners as screen points. Top and Bottom: how far the
    /// face's highest point stands above the end's highest and its lowest below the end's lowest (positive past the housing, negative
    /// short of it); Corner: how far the worst corner of the end lies outside the face's convex outline (0 or less: all inside); each
    /// in the end's heights on screen.
    /// </summary>
    public static (float Top, float Bottom, float Corner) Measure(IReadOnlyList<Vector2> face, IReadOnlyList<Vector2> end, IReadOnlyList<Vector2> corners)
    {
        float h = MathF.Max(end.Max(q => q.Y) - end.Min(q => q.Y), 1e-6f);
        var hull = GlassRound.Hull(face);
        float worst = float.MinValue;
        foreach (var v in corners)
        {
            float d = GlassRound.Distance(hull, v);
            if (d <= 0)
            {
                // inside: its depth, the least distance to a side
                d = float.MaxValue;
                for (int i = 0; i < hull.Count; i++)
                {
                    var a = hull[i]; var e = (hull[(i + 1) % hull.Count] - a).Normalized();
                    d = MathF.Min(d, e.X * (v.Y - a.Y) - e.Y * (v.X - a.X));
                }
                d = -MathF.Max(d, 0f);
            }
            worst = MathF.Max(worst, d);
        }
        return ((face.Max(q => q.Y) - end.Max(q => q.Y)) / h, (end.Min(q => q.Y) - face.Min(q => q.Y)) / h, worst / h);
    }
}
