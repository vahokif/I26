using System.Numerics;
using I76.Sim.Weapons;

namespace I76.Game.Sim;

/// <summary>
/// The arm frames of the port's hand-held weapons (docs/deviations.md "Cut weapons: hand-helds"), made from the install's own .45 strip when
/// the cockpit loads: the original's arm and hand are kept as they are, the .45 is taken out of each frame and the hand-held drawn in its
/// place from a small model of boxes and prisms, posed as that frame's .45 lies (its axis, its length foreshortened against the strip's
/// longest, the end at the hand) and lit flat from above, left and in front as the originals are. The 1997 look's frames are drawn at the
/// strip's own size in 16-bit colour, the metal in the colours the .45 had there; the modern look's at the frame's resolution (a pack's
/// upscale's too) with each pixel the average of 3 x 3 samples. Nothing here touches the engine: plain RGBA in and out.
/// </summary>
public static class HandArt
{
    /// <summary>An RGBA8 picture.</summary>
    public sealed class Img(int w, int h, byte[] px)
    {
        public int W { get; } = w;
        public int H { get; } = h;
        public byte[] Px { get; } = px;
        public Img Clone() => new(W, H, (byte[])Px.Clone());
        public bool Opaque(int x, int y) => Px[(y * W + x) * 4 + 3] >= 128;
        public (int R, int G, int B) At(int x, int y) { int i = (y * W + x) * 4; return (Px[i], Px[i + 1], Px[i + 2]); }
    }

    /// <summary>Where a frame's .45 lies: its pixels, the end at the hand, its axis on the picture (from the hand), length and thickness there.</summary>
    public sealed record Pose(bool[] Mask, Vector2 Grip, Vector2 Dir, float Extent, float Width, List<(int R, int G, int B)> Colours)
    {
        /// <summary>The middle of its pixels.</summary>
        public Vector2 Centre { get; init; }
    }

    private static bool Skin(int r, int g, int b) => r >= 80 && g >= 35 && r - g > 35 && g >= b - 4;
    private static bool Dark(int r, int g, int b) => Math.Max(r, Math.Max(g, b)) < 100 && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 45;
    private static bool Grey(int r, int g, int b) => Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 85;
    /// <summary>The shot's glow on the sleeves' and hands' edges (bright cream, the same for every driver): never the gun's.</summary>
    private static bool Glow(int r, int g, int b) => r > 190 && g > 170 && r - b > 40;

    /// <summary>
    /// The frame's .45: of the dark, unsaturated pieces (the gun is black; variant 5's cuff is too), the one reaching lowest, its rows
    /// filled across (the sights' and the edges' light grey and cream inside it) and grown by a pixel over grey; its axis the pieces'
    /// main direction, turned to run from the end nearer the hand. Null when the frame has none.
    /// </summary>
    public static Pose? FindGun(Img f, IReadOnlyList<Img>? others = null)
    {
        int w = f.W, h = f.H;
        // the strip is drawn once per driver (5 shirts, their hands): the gun is the same in each, so with the others' same frame the
        // pixels that do not change are the gun's (the sleeves, the hands and the flash's light on them all do)
        var same = others is { Count: > 0 } && others.All(o => o.W == w && o.H == h) ? Invariant(f, others) : null;
        var dark = new bool[w * h];
        float sx = 0, sy = 0; int sn = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!f.Opaque(x, y)) continue;
                var (r, g, b) = f.At(x, y);
                if (Dark(r, g, b)) dark[y * w + x] = true;
                else if (Skin(r, g, b)) { sx += x; sy += y; sn++; }
            }
        // the pieces, 8-connected; the one whose lowest pixel is lowest (ties: the bigger)
        var label = new int[w * h];
        int best = 0, bestBottom = -1, bestSize = 0, n = 0;
        var stack = new Stack<int>();
        for (int i = 0; i < w * h; i++)
        {
            if (!dark[i] || label[i] != 0) continue;
            n++;
            int size = 0, bottom = 0;
            label[i] = n; stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(); size++;
                int px = p % w, py = p / w;
                bottom = Math.Max(bottom, py);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = px + dx, qy = py + dy;
                        if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                        int q = qy * w + qx;
                        if (dark[q] && label[q] == 0) { label[q] = n; stack.Push(q); }
                    }
            }
            int minSize = Math.Max(12, w * h / 2000);
            if (size < minSize) continue;
            if (bottom > bestBottom || bottom == bestBottom && size > bestSize) { best = n; bestBottom = bottom; bestSize = size; }
        }
        if (best == 0 && same is null) return null;
        if (best == 0) best = -1;      // no dark piece: the unchanging pixels alone
        // the gun's pieces split by its light bands (the slide's back from the barrel): grown from the lowest over dark and grey
        // pixels that are not the hand's
        {
            var grow = new Stack<int>();
            for (int i = 0; i < w * h; i++) if (label[i] == best) grow.Push(i);
            while (grow.Count > 0)
            {
                int p = grow.Pop(), px = p % w, py = p / w;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = px + dx, qy = py + dy;
                        if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                        int q = qy * w + qx;
                        if (label[q] == best || !f.Opaque(qx, qy)) continue;
                        var (r, g, b) = f.At(qx, qy);
                        if (Skin(r, g, b) || !(Dark(r, g, b) || Grey(r, g, b) && Math.Max(r, Math.Max(g, b)) < 235)) continue;
                        label[q] = best; grow.Push(q);
                    }
            }
        }
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            int x0 = int.MaxValue, x1 = -1;
            for (int x = 0; x < w; x++) if (label[y * w + x] == best) { x0 = Math.Min(x0, x); x1 = x; }
            for (int x = x0; x <= x1; x++)
            {
                if (!f.Opaque(x, y)) continue;
                var (r, g, b) = f.At(x, y);
                if (label[y * w + x] == best || (!Skin(r, g, b) && Grey(r, g, b))) mask[y * w + x] = true;
            }
        }
        // a pixel's growth over the grey edges it is lit with
        var grown = (bool[])mask.Clone();
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                if (mask[y * w + x] || !f.Opaque(x, y)) continue;
                var (r, g, b) = f.At(x, y);
                if (Skin(r, g, b) || !Grey(r, g, b)) continue;
                if (mask[y * w + x - 1] || mask[y * w + x + 1] || mask[(y - 1) * w + x] || mask[(y + 1) * w + x]) grown[y * w + x] = true;
            }
        mask = grown;
        // with the other drivers' frames, what does not change between them too (the gun lit bright where it is near the eye), and
        // two pixels more over the gun-coloured (dark or grey, not the hand's) round it all
        if (same is not null)
        {
            for (int i = 0; i < w * h; i++) mask[i] |= same[i];
            for (int pass = 0; pass < 2; pass++)
            {
                var more = (bool[])mask.Clone();
                for (int y = 1; y < h - 1; y++)
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = y * w + x;
                        if (mask[i] || !f.Opaque(x, y)) continue;
                        var (r, g, b) = f.At(x, y);
                        if (Skin(r, g, b) || Glow(r, g, b) || !(Dark(r, g, b) || Grey(r, g, b))) continue;
                        if (mask[i - 1] || mask[i + 1] || mask[i - w] || mask[i + w]) more[i] = true;
                    }
                mask = more;
            }
        }
        var gun = Gun(mask, w, h);
        GlowOnGun(f, gun);
        return Measure(f, gun, sn > 0 ? new Vector2(sx / sn, sy / sn) : new Vector2(w / 2f, 0));
    }

    /// <summary>
    /// The shot's flash as the .45's strip draws it, its light on the gun's tip (the shot frames' cream at the muzzle): a glow pixel
    /// that touches the gun and no skin (or lies in among the gun's pixels) is the gun's, taken out with it, so it is not left lying over the hand-held drawn there (the
    /// hand-held draws its own at its muzzle). The glow on the sleeve's and hand's edges stays.
    /// </summary>
    private static void GlowOnGun(Img f, bool[] gun)
    {
        int w = f.W, h = f.H;
        for (int pass = 0; pass < 3; pass++)
        {
            var add = new List<int>();
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x;
                    if (gun[i] || !f.Opaque(x, y) || !(Glow(f.At(x, y).R, f.At(x, y).G, f.At(x, y).B) || Grey(f.At(x, y).R, f.At(x, y).G, f.At(x, y).B))) continue;
                    int byGun = 0; bool bySkin = false;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int q = i + dy * w + dx;
                            if (gun[q]) byGun++;
                            var (r, g, b) = f.At(x + dx, y + dy);
                            bySkin |= f.Opaque(x + dx, y + dy) && Skin(r, g, b);
                        }
                    // beside the gun and not the hand's edge; or in among the gun's pixels (its sights' cream, on the hand's side)
                    if (byGun > 0 && !bySkin || byGun >= 4) add.Add(i);
                }
            if (add.Count == 0) break;
            foreach (int i in add) gun[i] = true;
        }
    }

    /// <summary>
    /// The gun among the pieces found: the biggest, and any other within a few pixels of its box (a sight or band cut off from it);
    /// a stray patch elsewhere (a fold of a sleeve the same for every driver) would pull the axis askew.
    /// </summary>
    private static bool[] Gun(bool[] mask, int w, int h)
    {
        var label = new int[w * h];
        var pieces = new List<(int Size, int X0, int Y0, int X1, int Y1)> { default };
        var stack = new Stack<int>();
        for (int i = 0; i < w * h; i++)
        {
            if (!mask[i] || label[i] != 0) continue;
            int id = pieces.Count, size = 0, x0 = w, y0 = h, x1 = 0, y1 = 0;
            label[i] = id; stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), px = p % w, py = p / w;
                size++; x0 = Math.Min(x0, px); x1 = Math.Max(x1, px); y0 = Math.Min(y0, py); y1 = Math.Max(y1, py);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = px + dx, qy = py + dy;
                        if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                        int q = qy * w + qx;
                        if (mask[q] && label[q] == 0) { label[q] = id; stack.Push(q); }
                    }
            }
            pieces.Add((size, x0, y0, x1, y1));
        }
        if (pieces.Count <= 2) return mask;
        int big = 1;
        for (int k = 2; k < pieces.Count; k++) if (pieces[k].Size > pieces[big].Size) big = k;
        int m = Math.Max(4, w / 64);
        var b = pieces[big];
        var keep = new bool[pieces.Count];
        for (int k = 1; k < pieces.Count; k++)
        {
            var q = pieces[k];
            keep[k] = k == big || q.X1 >= b.X0 - m && q.X0 <= b.X1 + m && q.Y1 >= b.Y0 - m && q.Y0 <= b.Y1 + m;
        }
        var o = new bool[w * h];
        for (int i = 0; i < w * h; i++) o[i] = label[i] != 0 && keep[label[i]];
        return o;
    }

    private static bool[] Invariant(Img f, IReadOnlyList<Img> others)
    {
        int w = f.W, h = f.H;
        var same = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!f.Opaque(x, y)) continue;
                var (r, g, b) = f.At(x, y);
                if (Skin(r, g, b) || Glow(r, g, b)) continue;      // two drivers' hands can be alike
                bool ok = true;
                foreach (var o in others)
                {
                    if (!o.Opaque(x, y)) { ok = false; break; }
                    var (r2, g2, b2) = o.At(x, y);
                    if (Math.Abs(r - r2) + Math.Abs(g - g2) + Math.Abs(b - b2) > 24) { ok = false; break; }
                }
                same[y * w + x] = ok;
            }
        // its pieces big enough to be more than a stray pixel, a hole of a pixel closed
        var mask = new bool[w * h];
        var label = new bool[w * h];
        var stack = new Stack<int>(); var piece = new List<int>();
        int min = Math.Max(6, w * h / 4000);
        for (int i = 0; i < w * h; i++)
        {
            if (!same[i] || label[i]) continue;
            piece.Clear(); label[i] = true; stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(); piece.Add(p);
                int px = p % w, py = p / w;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = px + dx, qy = py + dy;
                        if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                        int q = qy * w + qx;
                        if (same[q] && !label[q]) { label[q] = true; stack.Push(q); }
                    }
            }
            if (piece.Count >= min) foreach (int p in piece) mask[p] = true;
        }
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
                if (!mask[y * w + x] && f.Opaque(x, y) && (mask[y * w + x - 1] && mask[y * w + x + 1] || mask[(y - 1) * w + x] && mask[(y + 1) * w + x])) mask[y * w + x] = true;
        return mask;
    }

    /// <summary>The gun's axis (its pixels' main direction, from the end nearer the arm), length and thickness on the picture.</summary>
    private static Pose? Measure(Img f, bool[] mask, Vector2 arm)
    {
        int w = f.W, h = f.H;
        double mx = 0, my = 0; int cnt = 0;
        for (int i = 0; i < w * h; i++) if (mask[i]) { mx += i % w; my += i / w; cnt++; }
        if (cnt == 0) return null;
        mx /= cnt; my /= cnt;
        double cxx = 0, cyy = 0, cxy = 0;
        for (int i = 0; i < w * h; i++)
            if (mask[i]) { double dx = i % w - mx, dy = i / w - my; cxx += dx * dx; cyy += dy * dy; cxy += dx * dy; }
        double ang = 0.5 * Math.Atan2(2 * cxy, cxx - cyy);
        var d = new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang));
        var perp = new Vector2(-d.Y, d.X);
        float t0 = float.MaxValue, t1 = float.MinValue, p0 = float.MaxValue, p1 = float.MinValue;
        var colours = new HashSet<(int, int, int)>();
        for (int i = 0; i < w * h; i++)
        {
            if (!mask[i]) continue;
            var v = new Vector2((float)(i % w - mx), (float)(i / w - my));
            float t = Vector2.Dot(v, d), q = Vector2.Dot(v, perp);
            t0 = MathF.Min(t0, t); t1 = MathF.Max(t1, t); p0 = MathF.Min(p0, q); p1 = MathF.Max(p1, q);
            colours.Add(f.At(i % w, i / w));
        }
        var m = new Vector2((float)mx, (float)my);
        var e0 = m + d * t0; var e1 = m + d * t1;
        if (Vector2.Distance(e1, arm) < Vector2.Distance(e0, arm)) { (e0, e1) = (e1, e0); d = -d; }
        return new Pose(mask, e0, d, t1 - t0 + 1, p1 - p0 + 1, [.. colours]) { Centre = m };
    }

    // ---- the models: boxes and prisms in metres, x right, y up, z along the bore from the hand ----

    private enum Mat { Metal, Wood, Olive, Rubber, Glass, Rag, Flame, Flash, FlashCore, Silver, Bore, Chrome }

    private readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, Mat M);

    private static readonly (int R, int G, int B)[] Base =
    [
        (34, 34, 40),      // blued steel
        (122, 66, 32),     // walnut
        (70, 74, 52),      // olive drab
        (176, 140, 92),    // tan rubber
        (46, 120, 66),     // green glass
        (226, 214, 180),   // a rag
        (255, 170, 40),    // flame
        (255, 196, 64),    // the shot's flash
        (255, 246, 200),   // its core
        (168, 170, 176),   // bright steel (the Sawed-Off's, as the prerelease screenshots show it)
        (22, 22, 26),      // a muzzle's mouth, the hammer
        (214, 216, 220),   // polished bands
    ];

    /// <summary>A square-sectioned beam from <paramref name="a"/> to <paramref name="b"/>, <paramref name="w"/> wide and <paramref name="h"/> deep.</summary>
    private static void Beam(List<Tri> o, Mat m, Vector3 a, Vector3 b, float w, float h)
    {
        var d = Vector3.Normalize(b - a);
        var u = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, d));
        var v = Vector3.Cross(d, u);
        Vector3 P(int i) => ((i & 4) != 0 ? b : a) + u * ((i & 1) != 0 ? w / 2 : -w / 2) + v * ((i & 2) != 0 ? h / 2 : -h / 2);
        int[][] faces = [[0, 2, 6, 4], [1, 5, 7, 3], [0, 4, 5, 1], [2, 3, 7, 6], [0, 1, 3, 2], [4, 6, 7, 5]];
        foreach (var f in faces) { o.Add(new(P(f[0]), P(f[1]), P(f[2]), m)); o.Add(new(P(f[0]), P(f[2]), P(f[3]), m)); }
    }

    private static void Box(List<Tri> o, Mat m, float x0, float x1, float y0, float y1, float z0, float z1)
    {
        Vector3 P(int i) => new((i & 1) != 0 ? x1 : x0, (i & 2) != 0 ? y1 : y0, (i & 4) != 0 ? z1 : z0);
        int[][] faces = [[0, 2, 6, 4], [1, 5, 7, 3], [0, 4, 5, 1], [2, 3, 7, 6], [0, 1, 3, 2], [4, 6, 7, 5]];
        foreach (var f in faces) { o.Add(new(P(f[0]), P(f[1]), P(f[2]), m)); o.Add(new(P(f[0]), P(f[2]), P(f[3]), m)); }
    }

    /// <summary>A prism of <paramref name="sides"/> along z, about (cx, cy), radius r.</summary>
    private static void Cyl(List<Tri> o, Mat m, float cx, float cy, float r, float z0, float z1, int sides = 10)
    {
        Vector3 Q(int k, float z) { float a = 2 * MathF.PI * k / sides; return new(cx + r * MathF.Cos(a), cy + r * MathF.Sin(a), z); }
        var c0 = new Vector3(cx, cy, z0); var c1 = new Vector3(cx, cy, z1);
        for (int k = 0; k < sides; k++)
        {
            o.Add(new(Q(k, z0), Q(k + 1, z0), Q(k + 1, z1), m)); o.Add(new(Q(k, z0), Q(k + 1, z1), Q(k, z1), m));
            o.Add(new(c0, Q(k + 1, z0), Q(k, z0), m)); o.Add(new(c1, Q(k, z1), Q(k + 1, z1), m));
        }
    }

    /// <summary>Where a hand-held's shots leave it (model metres): the Sawed-Off's two barrels, the Ingram's one; the lobbed two have no flash.</summary>
    private static Vector3[] Muzzles(HandKind kind) => kind switch
    {
        HandKind.SawedOff => [new(-0.0095f, 0.024f, 0.16f), new(0.0095f, 0.024f, 0.16f)],
        HandKind.Ingram => [new(0, 0, 0.2f)],
        _ => [],
    };

    /// <summary>The shot frame the flash is drawn on: the shot's first (the .45's strip lights the arm on it).</summary>
    public const int FlashFrame = 6;

    /// <summary>
    /// The shot's flash at each muzzle, a little past it along the bore: a star of spikes facing the eye at the muzzle's depth, so the
    /// gun's own body hides what lies behind it (seen from behind, the flash shows round the gun's back, never over it).
    /// </summary>
    private static IEnumerable<(Vector3 A, Vector3 B, Vector3 C, Mat M)> Flash(HandKind kind, Func<Vector3, Vector3> toPic, float px)
    {
        foreach (var m in Muzzles(kind))
        {
            var c = toPic(m + new Vector3(0, 0, 0.012f));
            float r = (kind == HandKind.SawedOff ? 0.032f : 0.042f) * px, core = r * 0.4f;
            const int spikes = 7;
            for (int k = 0; k < spikes; k++)
            {
                float a0 = 2 * MathF.PI * k / spikes, a1 = a0 + MathF.PI / spikes, a2 = a0 + 2 * MathF.PI / spikes;
                float len = k % 2 == 0 ? r : r * 0.7f;
                Vector3 P(float a, float d) => new(c.X + d * MathF.Cos(a), c.Y + d * MathF.Sin(a), c.Z);
                yield return (P(a0, core), P(a1, len), P(a2, core), Mat.Flash);
                yield return (c, P(a0, core), P(a2, core), Mat.FlashCore);
            }
        }
    }

    /// <summary>The .45 these frames show is about this long (metres): the scale the strip's longest .45 gives.</summary>
    public const float PistolLength = 0.21f;
    /// <summary>And this thick (its slide and frame, as any frame shows it).</summary>
    public const float PistolThickness = 0.034f;

    private static List<Tri> Model(HandKind kind)
    {
        var o = new List<Tri>();
        switch (kind)
        {
            case HandKind.SawedOff:
                // short and chunky in bright steel, as the prerelease screenshots draw it (seen from behind: a round action with the
                // hammer dark in its back, polished bands above and below it, the barrels' dark rib and mouths on top), two stubby
                // barrels, and a thick walnut grip cut down from the stock, running back under the hand
                Cyl(o, Mat.Silver, 0, 0.016f, 0.019f, -0.03f, 0.07f, 10);
                Box(o, Mat.Bore, -0.0045f, 0.0045f, 0.014f, 0.028f, -0.036f, -0.028f);
                Box(o, Mat.Chrome, -0.015f, 0.015f, 0.034f, 0.04f, -0.028f, 0.07f);
                Box(o, Mat.Chrome, -0.015f, 0.015f, -0.007f, -0.001f, -0.028f, 0.06f);
                Box(o, Mat.Silver, -0.012f, 0.012f, -0.026f, -0.004f, -0.02f, 0.06f);
                Cyl(o, Mat.Silver, -0.0095f, 0.024f, 0.0095f, 0.07f, 0.16f, 8); Cyl(o, Mat.Silver, 0.0095f, 0.024f, 0.0095f, 0.07f, 0.16f, 8);
                Cyl(o, Mat.Bore, -0.0095f, 0.024f, 0.007f, 0.16f, 0.163f, 8); Cyl(o, Mat.Bore, 0.0095f, 0.024f, 0.007f, 0.16f, 0.163f, 8);
                Box(o, Mat.Metal, -0.012f, 0.012f, 0.04f, 0.05f, 0.05f, 0.16f);
                // the cut-down walnut stock, back from the action and down past the hand toward the eye, on the thumb's side (where the
                // prerelease screenshots show it, beside the sleeve)
                Beam(o, Mat.Wood, new Vector3(0, -0.012f, -0.02f), new Vector3(-0.034f, -0.12f, -0.17f), 0.026f, 0.034f);
                break;
            case HandKind.Ingram:
                // a squat box of a machine pistol, its magazine down through the grip, a stub of a barrel
                Box(o, Mat.Metal, -0.017f, 0.017f, -0.03f, 0.022f, -0.01f, 0.17f);
                Cyl(o, Mat.Metal, 0, 0, 0.0075f, 0.17f, 0.2f, 8);
                Box(o, Mat.Metal, -0.013f, 0.013f, -0.16f, -0.03f, 0.03f, 0.065f);
                Box(o, Mat.Metal, -0.002f, 0.002f, 0.022f, 0.032f, -0.01f, 0.06f);
                break;
            case HandKind.M79:
                // the "pirate" M79: the fat 40 mm tube, its break-open action, a walnut pistol grip, the leaf sight up
                Cyl(o, Mat.Olive, 0, 0, 0.026f, -0.01f, 0.24f, 12);
                Cyl(o, Mat.Metal, 0, 0, 0.012f, -0.012f, 0.0f, 10);
                Box(o, Mat.Olive, -0.016f, 0.016f, -0.04f, -0.012f, -0.03f, 0.05f);
                Box(o, Mat.Wood, -0.016f, 0.016f, -0.13f, -0.025f, -0.08f, -0.02f);
                Box(o, Mat.Metal, -0.01f, 0.01f, 0.024f, 0.036f, 0.06f, 0.075f);
                break;
            case HandKind.Molotov:
                // a wrist-rocket: the handle, a low fork, its bands, and the bottle laid in them, its rag alight, all kept low over the
                // hand (the strips' frames end not far past the .45's top: Fit)
                Box(o, Mat.Metal, -0.012f, 0.012f, -0.11f, 0.0f, -0.01f, 0.02f);
                Box(o, Mat.Metal, -0.036f, 0.036f, -0.006f, 0.006f, 0.0f, 0.02f);
                Box(o, Mat.Metal, -0.036f, -0.027f, 0.0f, 0.036f, 0.0f, 0.02f);
                Box(o, Mat.Metal, 0.027f, 0.036f, 0.0f, 0.036f, 0.0f, 0.02f);
                Box(o, Mat.Rubber, -0.034f, -0.029f, 0.03f, 0.035f, -0.05f, 0.02f);
                Box(o, Mat.Rubber, 0.029f, 0.034f, 0.03f, 0.035f, -0.05f, 0.02f);
                Cyl(o, Mat.Glass, 0, 0.016f, 0.02f, -0.05f, 0.08f, 10);
                Cyl(o, Mat.Glass, 0, 0.016f, 0.009f, 0.08f, 0.11f, 8);
                Box(o, Mat.Rag, -0.011f, 0.011f, 0.005f, 0.027f, 0.11f, 0.13f);
                Box(o, Mat.Flame, -0.008f, 0.008f, 0.018f, 0.036f, 0.115f, 0.13f);
                Box(o, Mat.Flame, -0.004f, 0.004f, 0.03f, 0.039f, 0.118f, 0.126f);
                break;
        }
        return o;
    }

    /// <summary>Toward the light, in the stored picture's frame (x right, y down, z away; shown upside down): from above, left and in front.</summary>
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.35f, 0.75f, -0.55f));

    /// <summary>
    /// The frame with <paramref name="kind"/> in its .45's place (the pose found in it, the strip's longest .45 <paramref name="length"/>
    /// pixels); the frame as it is for the .45 or one without a gun. <paramref name="left"/> mirrors the model; <paramref name="retro"/> is
    /// the 1997 look's drawing.
    /// </summary>
    public static Img Compose(Img f, Pose? pose, HandKind kind, float length, bool left, bool retro, Seat? seat = null, bool flash = false)
    {
        if (kind == HandKind.Pistol || pose is null || length <= 0) return f;
        int w = f.W, h = f.H;
        var o = f.Clone();
        for (int i = 0; i < w * h; i++) if (pose.Mask[i]) { o.Px[i * 4 + 3] = 0; }
        var at = seat ?? Seat.Whole;
        var toPic = Placement(pose, length, left, at);
        // the metal in the .45's own colours (the 1997 look): its darkest to its lightest by brightness
        var metal = pose.Colours.OrderBy(Luma).ToList();
        int ss = retro ? 1 : 3;
        int sw = w * ss, sh = h * ss;
        var col = new (int R, int G, int B)[sw * sh];
        var zb = new float[sw * sh];
        Array.Fill(zb, float.MaxValue);
        var cover = new bool[sw * sh];
        foreach (var t in Model(kind))
        {
            var a = toPic(left ? t.A with { X = -t.A.X } : t.A);
            var b = toPic(left ? t.B with { X = -t.B.X } : t.B);
            var cc = toPic(left ? t.C with { X = -t.C.X } : t.C);
            var n = Vector3.Cross(b - a, cc - a);
            if (n.LengthSquared() < 1e-12f) continue;
            n = Vector3.Normalize(n);
            if (n.Z > 0) n = -n;   // both sides lit as the side that faces the eye
            var shade = Shade(t.M, n, metal, retro);
            Raster(a * ss, b * ss, cc * ss, sw, sh, zb, cover, col, shade, grain: t.M == Mat.Wood && !retro ? ss : 0);
        }
        if (flash)
            foreach (var (a, b, cc, m) in Flash(kind, toPic, length / PistolLength * at.Scale))
                Raster(a * ss, b * ss, cc * ss, sw, sh, zb, cover, col, Shade(m, default, metal, retro));
        return Finish(o, f, pose, ss, sw, col, cover);
    }

    /// <summary>
    /// Where a point of the model (metres) lands on the frame: the pose in 3D (the axis foreshortened by the length the .45 shows,
    /// less its thickness, against the strip's longest), the .45's middle where its pixels' middle is, the model scaled by
    /// <paramref name="fit"/> about that place (<see cref="Fit"/>).
    /// </summary>
    private static Func<Vector3, Vector3> Placement(Pose pose, float length, bool left, Seat seat)
    {
        // the pose in 3D: the axis foreshortened by the length it shows (less its thickness) against the strip's longest
        float c = Math.Clamp((pose.Extent - pose.Width) / MathF.Max(1, length - pose.Width), 0f, 1f);
        var axis = Vector3.Normalize(new Vector3(pose.Dir.X * c, pose.Dir.Y * c, MathF.Sqrt(MathF.Max(0, 1 - c * c))));
        // the strips are stored upside down (the card shows them the other way up): the gun's top is down the picture
        var u0 = Vector3.Normalize(new Vector3(0, 0.5f, -1f));
        var up = u0 - axis * Vector3.Dot(u0, axis);
        up = up.LengthSquared() < 1e-6f ? new Vector3(0, -1, 0) : Vector3.Normalize(up);
        var right = Vector3.Cross(up, axis);
        if (left) right = -right;
        float k = length / PistolLength;
        // the .45's middle where its pixels' middle is (seen end-on, the gun's back; from the side, half way along)
        var half = axis * (k * PistolLength * 0.5f);
        // let down into the hand by the seat's lift, along the gun's own up as the picture shows it
        var down = up * (seat.Lift * k);
        var origin = new Vector3(pose.Centre.X - half.X + down.X, pose.Centre.Y - half.Y + down.Y, 0);
        float ks = k * seat.Scale;
        return p => origin + (right * p.X + up * p.Y + axis * p.Z) * ks;
    }

    /// <summary>
    /// How a hand-held sits in a strip's hand: how far it is moved down into the hand (<see cref="Lift"/>, metres along the gun's own
    /// up; 0 or less) and how much smaller than life it is drawn (<see cref="Scale"/>, at most 1).
    /// </summary>
    public readonly record struct Seat(float Scale, float Lift)
    {
        public static readonly Seat Whole = new(1f, 0f);
    }

    /// <summary>The farthest a hand-held is let down into the hand to stay in the frame (the .45's own slide is about this tall).</summary>
    public const float MaxLift = 0.02f;

    /// <summary>
    /// How the model sits so that it stays inside the frame (a texture of its own size on the card: what reaches past its edge is cut
    /// off), at its full size where it can: every corner of the model inside the frame's sides and its foot (the strips are stored
    /// upside down: the foot is the top of the picture on screen, beyond the gun) on every frame but the raise's first two (the arm
    /// coming in over the frame's edge, the .45 cut by it too) and the shot's kick, with a pixel to spare. The left arm's strip is half
    /// as tall as the right's, its gun near the foot: there the gun is first let down into the hand, up to <see cref="MaxLift"/>, so
    /// that it is drawn as thick as at the right window; only what is left over is made up by drawing it smaller.
    /// </summary>
    public static Seat Fit(Img?[] frames, Pose?[] poses, HandKind kind, float length, bool left)
    {
        var points = Model(kind).SelectMany(t => (Vector3[])[t.A, t.B, t.C]).Select(p => left ? p with { X = -p.X } : p).ToList();
        float ScaleAt(float lift)
        {
            float s = 1f;
            for (int i = 0; i < frames.Length; i++)
            {
                // the shot's middle frame (the kick, a tenth of a second) may lose a tip: held to it, the strip's gun would be half size;
                // and the first two of the raise bring the arm in over the frame's edge, the .45 cut by it too
                if (i < 2 || i == Kick || frames[i] is not { } f || poses[i] is not { } pose) continue;
                var at = Placement(pose, length, left, new Seat(1f, lift));
                var o = at(Vector3.Zero);
                float x0 = 1, y0 = 1, x1 = f.W - 2, y1 = f.H - 2;
                if (o.X < x0 || o.X > x1 || o.Y < y0 || o.Y > y1) continue;
                foreach (var p in points)
                {
                    var d = at(p) - o;
                    if (d.X > 0) s = MathF.Min(s, (x1 - o.X) / d.X); else if (d.X < 0) s = MathF.Min(s, (x0 - o.X) / d.X);
                    // not the frame's top: the arm comes in over it, and what reaches past it there is behind the sleeve
                    if (d.Y > 0) s = MathF.Min(s, (y1 - o.Y) / d.Y);
                }
            }
            return Math.Clamp(s, 0.4f, 1f);
        }
        var best = Seat.Whole with { Scale = ScaleAt(0) };
        for (float lift = -0.002f; best.Scale < 0.98f && lift >= -MaxLift - 1e-6f; lift -= 0.002f)
        {
            float s = ScaleAt(lift);
            if (s > best.Scale + 1e-4f) best = new Seat(s, lift);
        }
        return best;
    }

    /// <summary>The strip's frames from which the arm is wholly in view: the last of the raise (the arm up) and the shot's.</summary>
    public const int RaisedFrom = 5;
    /// <summary>The shot's middle frame: the gun kicked up toward the eye.</summary>
    public const int Kick = 7;

    /// <summary>The model's pixels over the frame behind the arm and hand, each the mean of its samples; the gap the .45 leaves closed.</summary>
    private static Img Finish(Img o, Img f, Pose pose, int ss, int sw, (int R, int G, int B)[] col, bool[] cover)
    {
        int w = f.W, h = f.H;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (f.Opaque(x, y) && !pose.Mask[i]) continue;      // the arm and hand stay in front
                int r = 0, g = 0, bl = 0, hit = 0;
                for (int sy = 0; sy < ss; sy++)
                    for (int sx = 0; sx < ss; sx++)
                    {
                        int s = (y * ss + sy) * sw + x * ss + sx;
                        if (!cover[s]) continue;
                        r += col[s].R; g += col[s].G; bl += col[s].B; hit++;
                    }
                if (hit * 2 < ss * ss) continue;
                o.Px[i * 4] = (byte)(r / hit); o.Px[i * 4 + 1] = (byte)(g / hit); o.Px[i * 4 + 2] = (byte)(bl / hit); o.Px[i * 4 + 3] = 255;
            }
        FillHand(o, f, pose.Mask);
        return o;
    }

    private static float Luma((int R, int G, int B) c) => 0.3f * c.R + 0.59f * c.G + 0.11f * c.B;

    private static (int R, int G, int B) Shade(Mat m, Vector3 n, List<(int R, int G, int B)> metal, bool retro)
    {
        var b = Base[(int)m];
        if (m is Mat.Flame or Mat.Flash or Mat.FlashCore) return Q(b, retro);
        float lit = MathF.Max(0, Vector3.Dot(n, Light));
        float k = 0.3f + 0.8f * lit;
        var h = Vector3.Normalize(Light + new Vector3(0, 0, -1));
        float spec = m is Mat.Metal or Mat.Olive or Mat.Glass or Mat.Silver or Mat.Chrome ? MathF.Pow(MathF.Max(0, Vector3.Dot(n, h)), 12) : 0;
        int C(int v) => Math.Clamp((int)(v * k + 170 * spec), 0, 255);
        var c = (C(b.R), C(b.G), C(b.B));
        // the 1997 look's steel in the .45's own colours, nearest in brightness
        if (retro && m is Mat.Metal or Mat.Silver or Mat.Bore or Mat.Chrome && metal.Count > 0)
        {
            float l = Luma(c);
            // the bright steel in the .45's greys only (its highlights run to cream)
            var from = m is Mat.Silver or Mat.Chrome ? metal.Where(x => Math.Max(x.R, Math.Max(x.G, x.B)) - Math.Min(x.R, Math.Min(x.G, x.B)) < 24).ToList() : metal;
            if (from.Count > 0) return from.OrderBy(x => MathF.Abs(Luma(x) - l)).First();
        }
        return Q(c, retro);
    }

    /// <summary>16-bit colour (5-6-5), as the strips are stored, for the 1997 look.</summary>
    private static (int, int, int) Q((int R, int G, int B) c, bool retro) =>
        retro ? ((c.R >> 3) * 255 / 31, (c.G >> 2) * 255 / 63, (c.B >> 3) * 255 / 31) : c;

    /// <param name="grain">The modern look's wood: the samples' colour waved along the grain (fine lines, one every few pixels of the
    /// frame, <paramref name="grain"/> samples a pixel); 0 for a flat colour.</param>
    private static void Raster(Vector3 a, Vector3 b, Vector3 c, int w, int h, float[] zb, bool[] cover, (int, int, int)[] col, (int, int, int) shade, int grain = 0)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)))), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
        int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)))), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
        float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (MathF.Abs(area) < 1e-6f) return;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float w0 = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area;
                float w1 = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                float w2 = 1 - w0 - w1;
                if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                float z = w0 * a.Z + w1 * b.Z + w2 * c.Z;
                int i = y * w + x;
                if (z >= zb[i]) continue;
                zb[i] = z; cover[i] = true; col[i] = shade;
                if (grain > 0)
                {
                    float gx = px / grain, gy = py / grain;
                    float g = 1f + 0.12f * MathF.Sin(1.9f * gx + 1.6f * MathF.Sin(0.11f * gy + 0.3f * gx)) + 0.05f * MathF.Sin(0.7f * gy + 5.3f * gx);
                    var (r0, g0, b0) = shade;
                    col[i] = (Math.Clamp((int)(r0 * g), 0, 255), Math.Clamp((int)(g0 * g), 0, 255), Math.Clamp((int)(b0 * g), 0, 255));
                }
            }
    }

    /// <summary>
    /// Where the .45 lay over the hand and the hand-held does not reach, the hand is closed over the gap: a pixel left clear between
    /// skin on both sides of its row (within a few pixels) takes the nearer skin's colour.
    /// </summary>
    private static void FillHand(Img o, Img f, bool[] mask)
    {
        int w = f.W, h = f.H, reach = Math.Max(3, w / 40);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (!mask[i] || o.Px[i * 4 + 3] != 0) continue;
                int l = -1, r = -1;
                for (int d = 1; d <= reach && (l < 0 || r < 0); d++)
                {
                    if (l < 0 && x - d >= 0 && !mask[i - d] && f.Opaque(x - d, y) && Skin(f.At(x - d, y).R, f.At(x - d, y).G, f.At(x - d, y).B)) l = d;
                    if (r < 0 && x + d < w && !mask[i + d] && f.Opaque(x + d, y) && Skin(f.At(x + d, y).R, f.At(x + d, y).G, f.At(x + d, y).B)) r = d;
                }
                if (l < 0 || r < 0) continue;
                var (cr, cg, cb) = l <= r ? f.At(x - l, y) : f.At(x + r, y);
                o.Px[i * 4] = (byte)cr; o.Px[i * 4 + 1] = (byte)cg; o.Px[i * 4 + 2] = (byte)cb; o.Px[i * 4 + 3] = 255;
            }
    }

    /// <summary>
    /// One arm's strip (the raise's six frames, then the shot's three) with <paramref name="kind"/> in the hand: every frame's .45 found,
    /// the strip's longest giving the scale. Frames without a gun come back as they were.
    /// </summary>
    public static Img?[] Strip(Img?[] frames, HandKind kind, bool left, bool retro, IReadOnlyList<Img?[]>? others = null)
    {
        if (kind == HandKind.Pistol) return frames;
        var (poses, length) = Poses(frames, others);
        var fit = Fit(frames, poses, kind, length, left);
        return [.. frames.Select((f, i) => f is null ? null : Compose(f, poses[i], kind, length, left, retro, fit, flash: i == FlashFrame))];
    }

    /// <summary>
    /// Each frame's .45 (<see cref="FindGun"/>, the other drivers' same frame telling it apart), and the strip's scale: the .45's length
    /// in pixels, from its thickness, about the same seen from any side (its length depends on how it is turned), the median frame's
    /// taken as the .45's 34 mm.
    /// </summary>
    public static (Pose?[] Poses, float Length) Poses(Img?[] frames, IReadOnlyList<Img?[]>? others = null)
    {
        var poses = frames.Select((f, i) => f is null ? null
            : FindGun(f, others?.Select(o => i < o.Length ? o[i] : null).OfType<Img>().ToList())).ToArray();
        var widths = poses.Where(p => p is not null).Select(p => p!.Width).Order().ToList();
        return (poses, widths.Count == 0 ? 0 : widths[widths.Count / 2] / PistolThickness * PistolLength);
    }
}
