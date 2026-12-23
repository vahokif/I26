using System.Numerics;

namespace I76.Formats.Festive;

// The models, all drawn by code: the sleigh in its zones and their damage, its driver, load, team and lamps, the driver's view of it, the
// Snowball Cannon, its ball and the gift boxes. Flat colours a 1997 palette has near enough; the same shapes serve both looks.
public static partial class Christmas
{
    private static readonly Rgb Red = new(188, 18, 22), DeepRed = new(128, 12, 18), Lining = new(92, 14, 20), Gold = new(222, 170, 48), OldGold = new(168, 118, 30),
        White = new(240, 240, 236), Shade = new(206, 212, 222), Flesh = new(224, 164, 128), Black = new(24, 22, 24), Hide = new(122, 76, 42), Belly = new(176, 128, 84),
        DarkHide = new(84, 50, 30), Hoof = new(34, 26, 22), Antler = new(214, 184, 134), Strap = new(150, 16, 20), Burlap = new(164, 118, 66), DarkBurlap = new(130, 88, 46),
        Wood = new(104, 62, 32), Leather = new(58, 34, 22), Lamp = new(255, 226, 120), Green = new(22, 112, 48), Blue = new(34, 74, 170), Purple = new(116, 46, 148), Nosered = new(255, 24, 16);

    private static IEnumerable<(string Name, Func<MadeMesh> Make)> Models()
    {
        foreach (var (zone, make) in new (string, Func<MadeMesh>)[] { ("BDYM", Middle), ("BDYF", Front), ("BDYB", Back) })
        {
            yield return ("JY11" + zone, make);
            yield return ("JY12" + zone, () => make().Battered(0.03f, 0.35f));
            yield return ("JY13" + zone, () => make().Battered(0.075f, 0.65f));
        }
        yield return ("JY14BDYM", Wreck);
        yield return ("JY11DRVR", Santa);
        yield return ("JY11SACK", Sack);
        yield return ("JY11REIN", Harness);
        for (int d = 0; d < Deer.Length; d++)
        {
            int n = d;
            yield return ($"JY11R{n}BD", () => DeerBody(leader: n == 0));
            for (int l = 0; l < 4; l++) { int leg = l; yield return ($"JY11R{n}L{leg}", () => DeerLeg(front: leg < 2)); }
        }
        yield return ("JY11HLGT", () => Lamps(front: true, Lamp, 0.004f));
        yield return ("JY11TLGT", () => Lamps(front: false, new Rgb(214, 20, 16), 0.004f));
        yield return ("JY11BLGT", () => Lamps(front: false, new Rgb(255, 64, 48), 0.012f));
        yield return ("JY51BDYM", CabinInside);
        yield return ("JY51BDYF", CabinAhead);
        yield return ("JYSP11GN", () => Cannon(BarrelY, stand: true));
        yield return ("JYSS11GN", () => Cannon(BarrelY, stand: true));
        yield return ("JYST11GN", () => Cannon(0.04f, stand: false));
        yield return ("JYST11TU", TurretBase);
        yield return (SnowballModel, Snowball);
        for (int g = 0; g < Gifts; g++) { int n = g; yield return ($"JYGIFT{n + 1}", () => { var m = new MadeMesh(); Gift(m, default, new Vector3(GiftHalf, GiftHalf * 0.86f, GiftHalf), Wrapping(n), 0); return m; }); }
    }

    // ---- the hull ----

    /// <summary>The hull's stations, back to front: where, the bottom and the rim, half the width at each.</summary>
    private static readonly (float Z, float Low, float High, float Foot, float Wide)[] Hull =
    [
        (-2.50f, 1.02f, 1.90f, 0.58f, 0.74f), (-2.32f, 0.74f, 1.84f, 0.62f, 0.80f), (-1.95f, 0.56f, 1.66f, 0.66f, 0.85f), (-1.50f, 0.49f, 1.38f, 0.67f, 0.87f),
        (-1.10f, 0.47f, 1.18f, 0.67f, 0.88f), (-0.70f, 0.47f, 1.09f, 0.67f, 0.88f), (-0.30f, 0.49f, 1.13f, 0.65f, 0.86f), (0.02f, 0.56f, 1.29f, 0.61f, 0.83f),
        (0.24f, 0.72f, 1.45f, 0.57f, 0.79f), (0.38f, 0.98f, 1.54f, 0.55f, 0.75f), (0.46f, 1.30f, 1.58f, 0.54f, 0.73f),
    ];
    private const int BackEnd = 4, MiddleEnd = 6;

    private static Vector3[] Ring(int i, float inset = 0)
    {
        var (z, lo, hi, foot, wide) = Hull[i];
        float w = wide - inset, f = foot - inset, b = MathF.Min(lo + inset * 1.6f, hi - 0.02f), h = hi - b;
        (float X, float Y)[] half = [(w, hi), (w + 0.03f, b + h * 0.62f), (w - 0.01f, b + h * 0.34f), (f + 0.05f, b + h * 0.12f), (f * 0.78f, b)];
        return [.. half.Select(p => new Vector3(p.X, p.Y, z)), .. half.Reverse().Select(p => new Vector3(p.X * -1f, p.Y, z))];
    }

    /// <summary>The hull's half width at a point of its side.</summary>
    private static float Side(float z, float y)
    {
        int i = 0;
        while (i < Hull.Length - 2 && Hull[i + 1].Z < z) i++;
        float t = Math.Clamp((z - Hull[i].Z) / (Hull[i + 1].Z - Hull[i].Z), 0, 1);
        float At(int k)
        {
            var r = Ring(k);
            for (int j = 0; j < 4; j++) if (y >= r[j + 1].Y) return r[j + 1].X + (r[j].X - r[j + 1].X) * Math.Clamp((y - r[j + 1].Y) / (r[j].Y - r[j + 1].Y), 0, 1);
            return r[4].X;
        }
        return At(i) + (At(i + 1) - At(i)) * t;
    }

    private static void Skin(MadeMesh m, int from, int to, bool outside = true, bool inside = true)
    {
        Vector3 Core(int r) => new(0, (Hull[from + r].Low + Hull[from + r].High) * 0.5f + 0.1f, Hull[from + r].Z);
        if (outside) m.Sheet([.. Enumerable.Range(from, to - from + 1).Select(i => Ring(i))], (_, c) => c is 2 or 3 or 5 or 6 ? DeepRed : c == 4 ? DeepRed.Shade(0.7f) : Red, Core);
        if (inside) m.Sheet([.. Enumerable.Range(from, to - from + 1).Select(i => Ring(i, 0.05f))], (_, c) => c == 4 ? Wood : Lining, Core, inside: true);
    }

    private static Vector3[] Rail(int from, int to, float side) => [.. Enumerable.Range(from, to - from + 1).Select(i => new Vector3(Hull[i].Wide * side, Hull[i].High, Hull[i].Z))];

    /// <summary>A scroll in the plane across x: from radius r0 to r1 about (y, z), from angle a over so many turns (0 is forward, a quarter up).</summary>
    private static Vector3[] Scroll(Func<float, float, float> x, float y, float z, float r0, float r1, float a, float turns, int n) => [.. Enumerable.Range(0, n + 1).Select(i =>
    {
        float t = i / (float)n, r = r0 + (r1 - r0) * t;
        var (s, c) = DetMath.SinCos((a + turns * t) * 2 * MathF.PI);
        float py = y + r * s, pz = z + r * c;
        return new Vector3(x(pz, py), py, pz);
    })];

    private static readonly float[] Sides = [-1f, 1f];

    private static MadeMesh Middle()
    {
        var m = new MadeMesh();
        Skin(m, BackEnd, MiddleEnd);
        foreach (float s in Sides)
        {
            m.Tube(Gold, 0.034f, Rail(BackEnd, MiddleEnd, s));
            // the runner: along the ground and up into its curl
            Vector3[] run = [new(0, 0.10f, -2.50f), new(0, 0.045f, -2.32f), new(0, 0.03f, -1.6f), new(0, 0.03f, -0.4f), new(0, 0.05f, 0.05f), new(0, 0.14f, 0.32f), new(0, 0.32f, 0.50f), new(0, 0.54f, 0.54f),
                new(0, 0.70f, 0.42f), new(0, 0.71f, 0.26f), new(0, 0.61f, 0.18f), new(0, 0.52f, 0.24f), new(0, 0.53f, 0.33f)];
            m.Tube([.. run.Select(p => p with { X = 0.64f * s })], i => i < 7 ? 0.036f : 0.036f - 0.002f * (i - 6), _ => Gold);
            // its posts, each a bow
            foreach (float z in new[] { -2.02f, -1.22f, -0.42f })
            {
                m.Tube(Gold, 0.026f, new(0.64f * s, 0.04f, z - 0.16f), new(0.63f * s, 0.24f, z - 0.10f), new(0.60f * s, 0.46f, z), new(0.57f * s, 0.60f, z));
                m.Tube(Gold, 0.026f, new(0.64f * s, 0.04f, z + 0.16f), new(0.63f * s, 0.24f, z + 0.10f), new(0.60f * s, 0.46f, z));
            }
        }
        foreach (float z in new[] { -1.95f, -0.5f }) m.Tube(OldGold, 0.022f, new(-0.62f, 0.22f, z), new(0.62f, 0.22f, z));
        // the bench
        m.Box(DeepRed, new(0, 0.86f, -0.92f), new(0.78f, 0.12f, 0.24f), top: Red.Shade(0.85f));
        m.Box(DeepRed, new(0, 1.18f, -1.17f), new(0.78f, 0.30f, 0.05f), up: new Vector3(0, 1, -0.12f));
        // the ornaments: a scroll either side of the door and the line that joins them
        foreach (float s in Sides)
        {
            float X(float z, float y) => (Side(z, y) + 0.012f) * s;
            m.Tube([.. Scroll(X, 0.86f, -0.52f, 0.17f, 0.035f, 0.62f, -1.35f, 14)], _ => 0.017f, _ => Gold, 5);
            m.Tube([.. Scroll(X, 0.88f, -0.98f, 0.17f, 0.035f, 0.88f, 1.35f, 14)], _ => 0.017f, _ => Gold, 5);
        }
        return m;
    }

    private static MadeMesh Front()
    {
        var m = new MadeMesh();
        FrontHull(m);
        // the lanterns' cases on their brackets, dull panes; the lit ones are the lamps'
        foreach (float s in Sides)
        {
            m.Tube(Gold, 0.016f, new(0.74f * s, 1.20f, 0.34f), new(0.86f * s, 1.26f, 0.42f), new(0.87f * s, 1.16f, 0.46f));
            m.Box(Gold, new(0.87f * s, 1.14f, 0.46f), new(0.066f, 0.018f, 0.066f));
            m.Box(new Rgb(196, 150, 70), new(0.87f * s, 1.04f, 0.46f), new(0.05f, 0.09f, 0.05f));
            m.Box(Gold, new(0.87f * s, 0.94f, 0.46f), new(0.062f, 0.014f, 0.062f));
            // a wreath's worth of holly on the side
            float x = (Side(0.05f, 1.02f) + 0.02f) * s;
            for (int k = 0; k < 9; k++)
            {
                var (sn, cs) = DetMath.SinCos(2 * MathF.PI * k / 9);
                m.Ball(new(x, 1.0f + 0.14f * sn, 0.02f + 0.14f * cs), new(0.03f, 0.05f, 0.05f), k % 2 == 0 ? Green : Green.Shade(0.75f), 5, 3);
            }
            m.Ball(new(x + 0.02f * s, 0.86f, 0.02f), new(0.03f, 0.045f, 0.06f), Red.Shade(1.2f), 5, 3);
        }
        return m;
    }

    private static void FrontHull(MadeMesh m)
    {
        Skin(m, MiddleEnd, Hull.Length - 1);
        int e = Hull.Length - 1;
        m.Poly(DeepRed, Vector3.UnitZ, Ring(e));
        m.Poly(Lining, DetMath.Neg(Vector3.UnitZ), [.. Ring(e, 0.05f).Select(p => p - new Vector3(0, 0, 0.01f))]);
        foreach (float s in Sides)
        {
            Vector3[] curl = [.. Rail(MiddleEnd, e, s), .. Scroll((_, _) => Hull[e].Wide * s, 1.70f, 0.36f, 0.155f, 0.04f, 0.90f, 1.3f, 14)];
            m.Tube(curl, i => i <= e - MiddleEnd ? 0.034f : 0.034f - 0.0012f * (i - (e - MiddleEnd)), _ => Gold);
            m.Tube([.. Enumerable.Range(MiddleEnd, e - MiddleEnd + 1).Select(i => Ring(i)[3] with { X = (Ring(i)[3].X + 0.006f) * s })], _ => 0.018f, _ => Gold, 5);
        }
        m.Tube(Gold, 0.034f, new(-Hull[e].Wide, Hull[e].High, Hull[e].Z), new(Hull[e].Wide, Hull[e].High, Hull[e].Z));
        // the plates the guns stand on
        foreach (float s in Sides) m.Box(OldGold, new(0.72f * s, 1.375f, 0.10f), new(0.11f, 0.045f, 0.17f));
    }

    private static MadeMesh Back()
    {
        var m = new MadeMesh();
        Skin(m, 0, BackEnd);
        m.Poly(Red, DetMath.Neg(Vector3.UnitZ), Ring(0));
        m.Poly(Lining, Vector3.UnitZ, [.. Ring(0, 0.05f).Select(p => p + new Vector3(0, 0, 0.02f))]);
        foreach (float s in Sides)
        {
            Vector3[] curl = [.. Rail(0, BackEnd, s).Reverse(), .. Scroll((_, _) => Hull[0].Wide * s, 1.99f, -2.40f, 0.135f, 0.035f, 0.62f, -1.3f, 14)];
            m.Tube(curl, i => i <= BackEnd ? 0.034f : 0.034f - 0.0012f * (i - BackEnd), _ => Gold);
            m.Tube([.. Enumerable.Range(0, BackEnd + 1).Select(i => Ring(i)[3] with { X = (Ring(i)[3].X + 0.006f) * s })], _ => 0.018f, _ => Gold, 5);
            float X(float z, float y) => (Side(z, y) + 0.012f) * s;
            m.Tube([.. Scroll(X, 1.16f, -1.86f, 0.26f, 0.045f, 0.10f, 1.6f, 20)], _ => 0.02f, _ => Gold, 5);
            // the tail lamps' dull lenses in their rings
            m.Box(new Rgb(96, 14, 14), new(0.44f * s, 1.46f, -2.505f), new(0.09f, 0.07f, 0.012f));
        }
        m.Tube(Gold, 0.034f, new(-Hull[0].Wide, Hull[0].High, Hull[0].Z), new(Hull[0].Wide, Hull[0].High, Hull[0].Z));
        // a gold star on the back
        var pts = Enumerable.Range(0, 10).Select(i => { var (s, c) = DetMath.SinCos(2 * MathF.PI * i / 10); float r = i % 2 == 0 ? 0.17f : 0.07f; return new Vector3(r * s, 1.46f + r * c, -2.516f); }).ToArray();
        for (int i = 0; i < 10; i++) m.Poly(i % 2 == 0 ? Gold : OldGold, DetMath.Neg(Vector3.UnitZ), [new(0, 1.46f, -2.54f), pts[i], pts[(i + 1) % 10]]);
        return m;
    }

    /// <summary>The burnt shell: the bare hull, black, and its bent runners.</summary>
    private static MadeMesh Wreck()
    {
        Rgb char1 = new(38, 32, 30), char2 = new(24, 22, 22), rust = new(70, 48, 36);
        var m = new MadeMesh();
        Vector3 Core(int r) => new(0, (Hull[r].Low + Hull[r].High) * 0.5f, Hull[r].Z);
        Vector3[] Low(int i, float inset) => [.. Ring(i, inset).Select(p => p with { Y = p.Y * 0.82f - 0.05f })];
        m.Sheet([.. Enumerable.Range(0, Hull.Length).Select(i => Low(i, 0))], (r, c) => (r + c) % 3 == 0 ? rust : char1, Core, flat: true);
        m.Sheet([.. Enumerable.Range(0, Hull.Length).Select(i => Low(i, 0.05f))], (_, _) => char2, Core, inside: true, flat: true);
        m.Poly(char1, DetMath.Neg(Vector3.UnitZ), Low(0, 0));
        m.Poly(char1, Vector3.UnitZ, Low(Hull.Length - 1, 0));
        foreach (float s in Sides) m.Tube(rust, 0.036f, new(0.64f * s, 0.10f, -2.5f), new(0.66f * s, 0.03f, -1.6f), new(0.62f * s, 0.05f, -0.4f), new(0.66f * s, 0.16f, 0.32f), new(0.70f * s, 0.40f, 0.50f));
        return m.Battered(0.05f, 0.25f);
    }

    private static MadeMesh Lamps(bool front, Rgb c, float proud)
    {
        var m = new MadeMesh();
        foreach (float s in Sides)
        {
            if (front) m.Quad(c, Vector3.UnitZ, new(0.87f * s - 0.042f, 0.962f, 0.51f + proud), new(0.87f * s + 0.042f, 0.962f, 0.51f + proud), new(0.87f * s + 0.042f, 1.118f, 0.51f + proud), new(0.87f * s - 0.042f, 1.118f, 0.51f + proud));
            else m.Quad(c, DetMath.Neg(Vector3.UnitZ), new(0.44f * s - 0.075f, 1.40f, -2.517f - proud), new(0.44f * s + 0.075f, 1.40f, -2.517f - proud), new(0.44f * s + 0.075f, 1.52f, -2.517f - proud), new(0.44f * s - 0.075f, 1.52f, -2.517f - proud));
        }
        return m;
    }

    // ---- the driver and his load ----

    private static MadeMesh Santa()
    {
        var m = new MadeMesh();
        Vector3 At(float x, float y, float z) => new(-0.40f + x, y, -0.80f + z);
        var up = Vector3.UnitY;
        // the coat, its belt and white front
        m.Ball(At(0, 1.27f, 0), new(0.30f, 0.27f, 0.36f), (h, _) => h < -0.75f ? White : Red, 12, 8, up);
        m.Tube([At(0, 1.15f, 0.005f), At(0, 1.22f, 0.005f)], _ => 0.315f, _ => Black, 12, 0.92f, caps: false);
        m.Box(Gold, At(0, 1.185f, 0.292f), new(0.05f, 0.042f, 0.012f));
        m.Tube([At(0, 1.24f, 0.285f), At(0, 1.36f, 0.27f), At(0, 1.48f, 0.21f)], _ => 0.035f, _ => White, 5, 0.6f);
        m.Ball(At(0, 1.55f, 0), new(0.19f, 0.17f, 0.06f), White, 10, 4, up);
        // legs forward, boots
        foreach (float s in Sides)
        {
            m.Tube([At(0.13f * s, 1.02f, 0.10f), At(0.15f * s, 1.02f, 0.42f), At(0.15f * s, 0.78f, 0.52f)], i => i == 2 ? 0.085f : 0.105f, _ => Red, 7);
            m.Tube([At(0.15f * s, 0.80f, 0.52f), At(0.15f * s, 0.62f, 0.55f), At(0.15f * s, 0.60f, 0.68f)], _ => 0.085f, _ => Black, 7);
            // arms, out to the reins
            m.Tube([At(0.25f * s, 1.46f, 0.02f), At(0.35f * s, 1.26f, 0.18f), At(0.22f * s, 1.30f, 0.46f)], i => i == 0 ? 0.105f : 0.085f, _ => Red, 7);
            m.Ball(At(0.21f * s, 1.305f, 0.48f), new(0.10f, 0.10f, 0.05f), White, 8, 4);
            m.Ball(At(0.19f * s, 1.31f, 0.57f), new(0.065f, 0.07f, 0.08f), Black, 7, 4);
        }
        // the head: face, beard, moustache, hair, eyes
        m.Ball(At(0, 1.72f, 0.02f), new(0.135f, 0.145f, 0.15f), Flesh, 10, 7, up);
        m.Ball(At(0, 1.60f, 0.11f), new(0.155f, 0.10f, 0.19f), (_, _) => White, 9, 6, new Vector3(0, 1, -0.25f));
        m.Ball(At(0, 1.72f, -0.05f), new(0.155f, 0.12f, 0.13f), White, 9, 5, up);
        foreach (float s in Sides)
        {
            m.Ball(At(0.055f * s, 1.685f, 0.175f), new(0.03f, 0.028f, 0.065f), White, 6, 4, new Vector3(1, -0.25f * s, 0));
            m.Ball(At(0.05f * s, 1.755f, 0.152f), new(0.016f, 0.02f, 0.012f), Black, 5, 3);
            m.Ball(At(0.05f * s, 1.79f, 0.155f), new(0.035f, 0.012f, 0.012f), White, 5, 3);
        }
        m.Ball(At(0, 1.72f, 0.185f), new(0.03f, 0.03f, 0.03f), new Rgb(226, 120, 96), 6, 4);
        // the hat, flopped over to one side
        m.Tube([At(0, 1.80f, 0.0f), At(0, 1.865f, -0.01f)], _ => 0.175f, _ => White, 10);
        m.Tube([At(0, 1.86f, -0.01f), At(0.01f, 1.97f, -0.04f), At(0.06f, 2.05f, -0.10f), At(0.16f, 2.05f, -0.17f), At(0.23f, 1.95f, -0.20f)], i => new[] { 0.155f, 0.125f, 0.09f, 0.055f, 0.03f }[i], _ => Red, 9);
        m.Ball(At(0.25f, 1.91f, -0.21f), new(0.055f, 0.055f, 0.055f), White, 8, 5);
        // presents on the seat beside him
        Gift(m, new(0.40f, 1.18f, -0.90f), new(0.21f, 0.20f, 0.19f), Wrapping(1), 0.25f);
        Gift(m, new(0.37f, 1.49f, -0.92f), new(0.14f, 0.10f, 0.13f), Wrapping(4), -0.4f);
        return m;
    }

    private static MadeMesh Sack()
    {
        var m = new MadeMesh();
        var up = Vector3.UnitY;
        Vector3 c = new(0, 1.32f, -1.80f);
        m.Ball(c, new(0.66f, 0.50f, 0.62f), (h, s) => MathF.Abs(s) > 0.75f || h < -0.6f ? DarkBurlap : Burlap, 14, 9, up);
        // the open mouth: a collar, a rope round it and the dark inside
        m.Tube([new(0, 1.80f, -1.79f), new(0, 1.90f, -1.78f), new(0, 1.99f, -1.78f)], i => 0.36f + 0.05f * i, i => i == 1 ? Burlap : DarkBurlap, 12, 0.85f);
        m.Tube([new(0, 1.82f, -1.79f), new(0, 1.86f, -1.79f)], _ => 0.40f, _ => Gold, 12, 0.85f, caps: false);
        Gift(m, new(-0.17f, 2.04f, -1.70f), new(0.14f, 0.13f, 0.13f), Wrapping(0), 0.35f);
        Gift(m, new(0.16f, 2.02f, -1.74f), new(0.13f, 0.12f, 0.14f), Wrapping(2), -0.3f);
        Gift(m, new(0.0f, 2.06f, -1.96f), new(0.12f, 0.11f, 0.11f), Wrapping(3), 0.7f);
        // a candy cane
        Vector3[] cane = [new(0.30f, 1.95f, -1.93f), new(0.33f, 2.04f, -1.95f), new(0.35f, 2.13f, -1.96f), new(0.37f, 2.22f, -1.97f), new(0.42f, 2.28f, -1.97f), new(0.48f, 2.26f, -1.97f), new(0.50f, 2.19f, -1.97f)];
        m.Tube(cane, _ => 0.026f, i => i % 2 == 0 ? White : Red, 6);
        // more under the back rim
        Gift(m, new(-0.52f, 1.62f, -2.28f), new(0.15f, 0.15f, 0.12f), Wrapping(5), 0.1f);
        Gift(m, new(0.50f, 1.58f, -2.26f), new(0.16f, 0.13f, 0.13f), Wrapping(4), -0.15f);
        Gift(m, new(-0.60f, 1.22f, -1.42f), new(0.13f, 0.14f, 0.13f), Wrapping(2), 0.2f);
        Gift(m, new(0.60f, 1.24f, -1.42f), new(0.13f, 0.16f, 0.13f), Wrapping(0), -0.2f);
        return m;
    }

    private const float GiftHalf = 0.21f;

    private static (Rgb Paper, Rgb Ribbon) Wrapping(int n) => (n % Gifts) switch
    {
        0 => (Green, Gold), 1 => (new Rgb(204, 26, 34), White), 2 => (Blue, Shade), 3 => (Gold, Red), 4 => (Purple, new Rgb(240, 200, 70)), _ => (White, Red),
    };

    /// <summary>A wrapped box about <paramref name="c"/>: its ribbon both ways and a bow, turned by <paramref name="turn"/> radians.</summary>
    private static void Gift(MadeMesh m, Vector3 c, Vector3 h, (Rgb Paper, Rgb Ribbon) w, float turn)
    {
        var (s, k) = DetMath.SinCos(turn);
        Vector3 x = new(k, 0, s), z = new(s * -1f, 0, k), y = Vector3.UnitY;
        float band = MathF.Min(h.X, h.Z) * 0.2f, proud = 0.008f;
        m.Box(w.Paper, c, h, x, y);
        m.Box(w.Ribbon, c, new(band, h.Y + proud, h.Z + proud), x, y);
        m.Box(w.Ribbon, c, new(h.X + proud, h.Y + proud, band), x, y);
        var top = c + y * (h.Y + proud);
        float b = MathF.Min(h.X, h.Z) * 0.42f;
        foreach (float d in Sides)
        {
            m.Ball(top + x * (b * 0.95f * d) + y * (b * 0.45f), new(b * 0.42f, b * 0.34f, b), w.Ribbon, 6, 4, x * d + y * 0.45f);
            m.Ball(top + z * (b * 0.7f * d) + y * (b * 0.35f), new(b * 0.34f, b * 0.28f, b * 0.75f), w.Ribbon.Shade(0.85f), 6, 4, z * d + y * 0.4f);
        }
        m.Ball(top + y * (b * 0.35f), new(b * 0.36f, b * 0.36f, b * 0.36f), w.Ribbon.Shade(0.92f), 6, 4);
    }

    // ---- the team ----

    private static readonly Vector3[] Hips = [new(0.10f, 0.74f, 0.25f), new(-0.10f, 0.74f, 0.25f), new(0.10f, 0.74f, -0.29f), new(-0.10f, 0.74f, -0.29f)];
    private static readonly Vector3 NoseOnDeer = new(0, 1.225f, 0.815f);

    private static MadeMesh DeerBody(bool leader)
    {
        var m = new MadeMesh();
        Rgb Coat(float _, float h) => h < -0.55f ? Belly : Hide;
        m.Ball(new(0, 0.82f, -0.02f), new(0.165f, 0.18f, 0.42f), Coat, 10, 7);
        m.Ball(new(0, 0.85f, 0.22f), new(0.17f, 0.21f, 0.22f), Coat, 10, 6);
        m.Ball(new(0, 0.85f, -0.27f), new(0.165f, 0.19f, 0.20f), Coat, 10, 6);
        m.Tube([new(0, 0.90f, 0.28f), new(0, 1.05f, 0.42f), new(0, 1.22f, 0.50f)], i => 0.135f - 0.028f * i, _ => Hide, 8);
        m.Ball(new(0, 0.98f, 0.42f), new(0.10f, 0.15f, 0.09f), Belly, 8, 5);
        // the head
        m.Ball(new(0, 1.26f, 0.60f), new(0.085f, 0.09f, 0.16f), Hide, 9, 6, new Vector3(0, -0.28f, 1));
        m.Ball(new(0, 1.215f, 0.745f), new(0.055f, 0.055f, 0.075f), Belly, 8, 5);
        float nose = leader ? 0.062f : 0.032f;
        m.Ball(NoseOnDeer, new(nose, nose, nose), leader ? Nosered : Black, 8, 6);
        foreach (float s in Sides)
        {
            m.Ball(new(0.066f * s, 1.29f, 0.675f), new(0.018f, 0.022f, 0.018f), Black, 6, 4);
            m.Ball(new(0.115f * s, 1.33f, 0.50f), new(0.022f, 0.04f, 0.075f), Hide.Shade(0.85f), 6, 4, new Vector3(1 * s, 0.35f, -0.2f));
            // the antlers: a beam and three tines
            m.Tube([new(0.04f * s, 1.33f, 0.54f), new(0.12f * s, 1.45f, 0.48f), new(0.21f * s, 1.58f, 0.48f), new(0.22f * s, 1.74f, 0.56f)], i => 0.024f - 0.004f * i, _ => Antler, 5);
            m.Tube([new(0.11f * s, 1.44f, 0.485f), new(0.10f * s, 1.52f, 0.59f), new(0.08f * s, 1.58f, 0.66f)], i => 0.017f - 0.004f * i, _ => Antler, 4);
            m.Tube([new(0.19f * s, 1.55f, 0.48f), new(0.27f * s, 1.64f, 0.44f), new(0.29f * s, 1.73f, 0.45f)], i => 0.016f - 0.004f * i, _ => Antler, 4);
            m.Tube([new(0.21f * s, 1.62f, 0.50f), new(0.15f * s, 1.71f, 0.50f), new(0.13f * s, 1.79f, 0.52f)], i => 0.015f - 0.004f * i, _ => Antler, 4);
        }
        m.Ball(new(0, 0.96f, -0.46f), new(0.045f, 0.09f, 0.045f), White, 6, 4);
        // the harness: a collar with bells and a girth
        m.Tube([new(0, 0.94f, 0.33f), new(0, 0.965f, 0.36f)], _ => 0.155f, _ => Strap, 10, 1.05f, caps: false);
        for (int k = 0; k < 5; k++)
        {
            var (sn, cs) = DetMath.SinCos((0.6f + 0.2f * k) * MathF.PI * 2 * 0.5f + MathF.PI * 0.5f);
            m.Ball(new(0.16f * cs, 0.90f + 0.12f * sn, 0.44f), new(0.026f, 0.026f, 0.026f), Gold, 6, 4);
        }
        m.Tube([new(0, 0.82f, -0.05f), new(0, 0.82f, 0.02f)], _ => 0.192f, _ => Strap, 10, 1.06f, caps: false);
        return m;
    }

    /// <summary>A leg about its hip.</summary>
    private static MadeMesh DeerLeg(bool front)
    {
        var m = new MadeMesh();
        float knee = front ? 0.03f : -0.06f;
        m.Tube([new(0, 0.04f, 0), new(0, -0.18f, 0), new(0, -0.36f, knee), new(0, -0.60f, knee * 0.4f), new(0, -0.655f, knee * 0.4f)], i => new[] { 0.085f, 0.068f, 0.040f, 0.030f, 0.036f }[i],
            i => i < 2 ? Hide : DarkHide, 6);
        m.Tube([new(0, -0.65f, knee * 0.4f + 0.004f), new(0, -0.735f, knee * 0.4f + 0.022f)], i => 0.038f + 0.010f * i, _ => Hoof, 6);
        return m;
    }

    private static MadeMesh Harness()
    {
        var m = new MadeMesh();
        // the pole between the pair, and the traces to the leader
        m.Tube(OldGold, 0.022f, new(0, 0.36f, 0.30f), new(0, 0.62f, 0.62f), new(0, 0.66f, 1.55f));
        m.Tube(Strap, 0.012f, new(-0.38f, 0.72f, 1.34f), new(0.38f, 0.72f, 1.34f));
        foreach (float s in Sides)
        {
            m.Tube(Strap, 0.011f, new(0.60f * s, 0.62f, 0.34f), new(0.56f * s, 0.80f, 0.98f), new(0.54f * s, 0.84f, 1.32f));
            m.Tube(Strap, 0.011f, new(0, 0.66f, 1.55f), new(0.17f * s, 0.82f, 1.80f), new(0.175f * s, 0.84f, 2.30f));
            // the reins, from his mitts over the dash
            var hand = new Vector3(-0.40f + 0.19f * s, 1.31f, -0.22f);
            m.Tube(Leather, 0.006f, hand, new(-0.30f + 0.22f * s, 1.64f, 0.46f), new(0.38f * s, 1.08f, 1.36f));
            m.Tube(Leather, 0.006f, hand + new Vector3(0, 0.02f, 0), new(-0.20f + 0.14f * s, 1.64f, 0.46f), new(0.05f * s, 1.26f, 1.40f), new(0.13f * s, 1.04f, 2.34f));
        }
        return m;
    }

    // ---- the driver's view ----

    /// <summary>The sleigh round the driver: its inside, a bench beside him and a header of wood for the Stag's visor panels.</summary>
    private static MadeMesh CabinInside()
    {
        var m = new MadeMesh();
        Skin(m, 0, MiddleEnd);
        foreach (float s in Sides) m.Tube(Gold, 0.034f, Rail(0, MiddleEnd, s));
        m.Box(DeepRed, new(0.30f, 0.94f, -0.75f), new(0.50f, 0.10f, 0.22f), top: Red.Shade(0.8f));
        Gift(m, new(0.42f, 1.22f, -0.62f), new(0.19f, 0.17f, 0.17f), Wrapping(1), 0.25f);
        // the header over the dash and its posts: the panels hang from it
        m.Box(Wood, new(-0.02f, 1.955f, -0.37f), new(0.74f, 0.030f, 0.030f));
        foreach (float s in Sides) m.Tube(Wood, 0.022f, new(0.73f * s, 1.95f, -0.37f), new(0.76f * s, 1.55f, -0.10f), new(0.78f * s, 1.22f, 0.0f));
        // the shelf the dash panel stands in
        m.Box(Wood, new(0, 1.16f, 0.13f), new(0.77f, 0.06f, 0.09f));
        return m;
    }

    private static MadeMesh CabinAhead()
    {
        var m = new MadeMesh();
        FrontHull(m);
        return m;
    }

    // ---- the Snowball Cannon ----

    /// <summary>A candy-striped barrel along +Z, its axis at <paramref name="y"/>, a drum of snow on its breech and, fixed, a stand to the mount.</summary>
    private static MadeMesh Cannon(float y, bool stand)
    {
        var m = new MadeMesh();
        const int bands = 9;
        Vector3[] line = [.. Enumerable.Range(0, bands + 1).Select(i => new Vector3(0, y, -0.26f + i * 1.06f / bands))];
        m.Tube(line, i => i == 0 ? 0.105f : 0.098f - 0.002f * i, i => i % 2 == 0 ? White : Red, 10);
        m.Tube([new(0, y, 0.78f), new(0, y, 0.86f)], i => 0.10f + 0.03f * i, _ => Gold, 10, caps: false);
        m.Tube([new(0, y, 0.845f), new(0, y, 0.79f)], i => 0.085f, _ => Black, 10);
        m.Tube([new(0, y, 0.858f), new(0, y, 0.846f)], i => 0.128f, _ => Gold, 10);
        m.Tube([new(0, y, -0.34f), new(0, y, -0.24f)], i => 0.07f + 0.05f * i, _ => Gold, 10);
        // the hopper: a green pail heaped with snow
        m.Tube([new(0, y + 0.06f, -0.10f), new(0, y + 0.22f, -0.10f)], i => 0.09f + 0.045f * i, _ => Green, 10);
        m.Ball(new(0, y + 0.23f, -0.10f), new(0.135f, 0.135f, 0.095f), (h, _) => h > 0.4f ? White : Shade, 10, 6, Vector3.UnitY);
        if (stand)
        {
            m.Box(OldGold, new(0, 0.05f, 0), new(0.09f, 0.06f, 0.16f));
            m.Box(Gold, new(0, 0.012f, 0), new(0.12f, 0.012f, 0.20f));
        }
        return m;
    }

    private static MadeMesh TurretBase()
    {
        var m = new MadeMesh();
        m.Tube([new(0, -0.12f, 0), new(0, -0.05f, 0), new(0, 0.10f, 0), new(0, 0.31f, 0)], i => new[] { 0.20f, 0.17f, 0.085f, 0.065f }[i], i => i < 2 ? Green : White, 10);
        m.Ball(new(0, 0.31f, 0), new(0.09f, 0.09f, 0.07f), Gold, 8, 5);
        return m;
    }

    private static MadeMesh Snowball()
    {
        var m = new MadeMesh();
        m.Ball(default, new(0.19f, 0.19f, 0.19f), (z, h) => ((int)(z * 7 + 10) + (int)(h * 5 + 10)) % 3 == 0 ? Shade : White, 9, 7);
        return m.Battered(0.012f, 0);
    }
}
