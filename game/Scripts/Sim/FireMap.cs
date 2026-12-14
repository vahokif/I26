using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// A burning car seen from above, for the fire model "volume" (FireVolume), made from the car's own triangles with no engine: a
/// grid over the car and the ground round it, four numbers a cell (the fourth unused).
/// <list type="bullet">
/// <item>Top: the body's top over the ground there (m); beside the body a skirt falling away from its edge, so flame that has
/// left a window or a sill has a surface to climb beside.</item>
/// <item>Vent: how far (m, 1 at most) the nearest place flame leaves the body is: its glasshouse (the windows and pillars: the
/// top between the belt line and the roof), its rim at the nose and the tail (the grille, the boot's seam), the bonnet's gaps. A flat panel (the roof, the bonnet) is far from one in its middle: flame closes
/// over it from its edges; beside the body, flame stands only near one.</item>
/// <item>Floor: the body's underside over the ground (m); a large number where there is no body.</item>
/// </list>
/// The same car and seed give the same map.
/// </summary>
public sealed class FireMap
{
    public const int W = 64, H = 128;
    /// <summary>The ground mapped beyond the body's outline, m.</summary>
    public const float Margin = 1.6f;
    /// <summary>How far from the body's outline anything burns (the scraps lie within it), m.</summary>
    public const float Reach = 1.05f;
    /// <summary>The floor's number where there is no body.</summary>
    public const float NoFloor = 50f;
    /// <summary>The skirt beside the body falls this much a metre from its edge.</summary>
    public const float SkirtFall = 1.3f;

    public float MinX, MinZ, SizeX, SizeZ;
    /// <summary>The ground's level (the frame's y) and the body's greatest height over it.</summary>
    public float Ground, Height;
    /// <summary>The belt line's height over the ground (the bonnet's): the glasshouse stands on it.</summary>
    public float Belt;
    /// <summary>The body's outline's middle and half length along z.</summary>
    public float MidX, MidZ, HalfLength, HalfWidth;
    /// <summary>W x H cells, four numbers each: top, vent, floor, none.</summary>
    public float[] Data = [];

    public float Top(int x, int z) => Data[(z * W + x) * 4];
    public float Vent(int x, int z) => Data[(z * W + x) * 4 + 1];
    public float Floor(int x, int z) => Data[(z * W + x) * 4 + 2];
    public bool Covered(int x, int z) => Floor(x, z) < NoFloor * 0.5f;
    /// <summary>The crown is the body's cells this near its top (a share of its height), or its highest <see cref="CrownCells"/> of them where that is fewer (a mast or a gun on the roof is not a crown).</summary>
    public const float CrownShare = 0.8f, CrownCells = 0.12f;

    /// <summary>
    /// The body's highest part, where its fire stands in the open air: the height over the ground its cells reach or pass
    /// (<see cref="CrownShare"/> of the body's height, lower where less than <see cref="CrownCells"/> of the body is that high) and
    /// their middle, in the map's frame.
    /// </summary>
    public (float Level, float X, float Z) Crown()
    {
        var tops = new List<float>();
        for (int z = 0; z < H; z++)
            for (int x = 0; x < W; x++)
                if (Covered(x, z)) tops.Add(Top(x, z));
        if (tops.Count == 0) return (CrownShare * Height, MidX, MidZ);
        tops.Sort();
        float level = MathF.Min(CrownShare * Height, tops[(int)((1f - CrownCells) * (tops.Count - 1))]);
        double sx = 0, sz = 0; int n = 0;
        for (int z = 0; z < H; z++)
            for (int x = 0; x < W; x++)
                if (Covered(x, z) && Top(x, z) >= level) { sx += MinX + (x + 0.5f) * SizeX / W; sz += MinZ + (z + 0.5f) * SizeZ / H; n++; }
        return n == 0 ? (level, MidX, MidZ) : (level, (float)(sx / n), (float)(sz / n));
    }

    /// <summary>The cell holding a place (clamped to the map).</summary>
    public (int X, int Z) Cell(float x, float z) =>
        (Math.Clamp((int)((x - MinX) / SizeX * W), 0, W - 1), Math.Clamp((int)((z - MinZ) / SizeZ * H), 0, H - 1));

    /// <summary>
    /// The map of the body whose triangles are <paramref name="tris"/> (three corners each, any frame with y up), standing on the
    /// ground at <paramref name="ground"/>.
    /// </summary>
    public static FireMap Build(ReadOnlySpan<V3> tris, float ground, int seed = 76, bool airframe = false)
    {
        var lo = new V3(float.MaxValue); var hi = new V3(float.MinValue);
        foreach (var p in tris) { lo = V3.Min(lo, p); hi = V3.Max(hi, p); }
        if (tris.Length < 3) { lo = new V3(-1, 0, -2); hi = new V3(1, 1.2f, 2); }
        var map = new FireMap
        {
            MinX = lo.X - Margin, MinZ = lo.Z - Margin, SizeX = hi.X - lo.X + 2 * Margin, SizeZ = hi.Z - lo.Z + 2 * Margin, Ground = ground,
            Height = MathF.Max(hi.Y - ground, 0.3f), MidX = 0.5f * (lo.X + hi.X), MidZ = 0.5f * (lo.Z + hi.Z), HalfLength = MathF.Max(0.5f * (hi.Z - lo.Z), 0.5f),
            HalfWidth = MathF.Max(0.5f * (hi.X - lo.X), 0.3f), Data = new float[W * H * 4],
        };
        float dx = map.SizeX / W, dz = map.SizeZ / H;
        int n = W * H;
        var top = new float[n]; var floor = new float[n]; var covered = new bool[n];
        Array.Fill(floor, float.MaxValue);
        // the body's triangles onto the grid: the highest and the lowest at each cell's middle
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            V3 a = tris[t], b = tris[t + 1], c = tris[t + 2];
            float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(det) < 1e-9f) continue;
            int x0 = Math.Max((int)((MathF.Min(a.X, MathF.Min(b.X, c.X)) - map.MinX) / dx), 0), x1 = Math.Min((int)((MathF.Max(a.X, MathF.Max(b.X, c.X)) - map.MinX) / dx), W - 1);
            int z0 = Math.Max((int)((MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) - map.MinZ) / dz), 0), z1 = Math.Min((int)((MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) - map.MinZ) / dz), H - 1);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = map.MinX + (x + 0.5f) * dx, pz = map.MinZ + (z + 0.5f) * dz;
                    float u = ((b.Z - c.Z) * (px - c.X) + (c.X - b.X) * (pz - c.Z)) / det, v = ((c.Z - a.Z) * (px - c.X) + (a.X - c.X) * (pz - c.Z)) / det, w = 1f - u - v;
                    if (u < -0.02f || v < -0.02f || w < -0.02f) continue;
                    float y = u * a.Y + v * b.Y + w * c.Y - ground;
                    int i = z * W + x;
                    covered[i] = true;
                    top[i] = MathF.Max(top[i], y);
                    floor[i] = MathF.Min(floor[i], y);
                }
        }
        if (airframe) Fuselage(map, top, floor, covered, dx, dz);
        // the vents. The glasshouse: the body's top between the belt line (taken as the bonnet's height: the mean top of the nose's
        // third) and the roof, a ring round the roof seen from above. The body's rim at the nose and the tail (the grille, the
        // boot's seam), and in patches along the bonnet's seams.
        double beltSum = 0; int beltN = 0; float roof = 0f;
        for (int z = 0; z < H; z++)
            for (int x = 0; x < W; x++)
            {
                int i = z * W + x;
                if (!covered[i]) continue;
                roof = MathF.Max(roof, top[i]);
                float zn = (map.MinZ + (z + 0.5f) * dz - map.MidZ) / map.HalfLength, xn = (map.MinX + (x + 0.5f) * dx - map.MidX) / map.HalfWidth;
                if (zn < -0.5f && MathF.Abs(xn) < 0.6f) { beltSum += top[i]; beltN++; }
            }
        float belt = beltN > 0 ? (float)(beltSum / beltN) : 0.6f * roof;
        bool glasshouse = roof - belt > 0.2f;
        map.Belt = glasshouse ? belt : 0.6f * roof;
        var vent = new float[n]; var outside = new float[n]; var near = new int[n];
        for (int z = 0; z < H; z++)
            for (int x = 0; x < W; x++)
            {
                int i = z * W + x;
                bool isVent = false;
                if (covered[i])
                {
                    bool rim = x > 0 && !covered[i - 1] || x < W - 1 && !covered[i + 1] || z > 0 && !covered[i - W] || z < H - 1 && !covered[i + W];
                    float px = map.MinX + (x + 0.5f) * dx, pz = map.MinZ + (z + 0.5f) * dz;
                    float zn = (pz - map.MidZ) / map.HalfLength, xn = (px - map.MidX) / map.HalfWidth;
                    if (glasshouse) isVent = top[i] > belt + 0.07f && top[i] < roof - 0.05f;
                    else isVent = rim && top[i] > 0.5f * roof;
                    isVent |= rim && MathF.Abs(zn) > 0.8f && MathF.Abs(xn) < 0.75f;   // the grille, the boot's seam
                    isVent |= zn < -0.3f && MathF.Abs(xn) > 0.6f && MathF.Abs(xn) < 0.8f && FireBookNoise(px * 2.3f, pz * 2.3f, seed * 0.37f) > 0.5f;   // the bonnet's seams along the wings
                }
                vent[i] = isVent ? 0f : 1e9f;
                outside[i] = covered[i] ? 0f : 1e9f;
                near[i] = covered[i] ? i : -1;
            }
        Distance(vent, null, dx, dz);
        Distance(outside, near, dx, dz);
        for (int z = 0; z < H; z++)
            for (int x = 0; x < W; x++)
            {
                int i = z * W + x, o = i * 4;
                float d = outside[i];
                float skirt = near[i] >= 0 ? MathF.Max(top[near[i]] - SkirtFall * d, 0f) : 0f;
                map.Data[o] = covered[i] ? top[i] : skirt;
                map.Data[o + 1] = MathF.Min(vent[i], 1f);
                map.Data[o + 2] = covered[i] ? floor[i] : NoFloor;
            }
        return map;
    }

    /// <summary>A stretch of an airframe whose cross-section is under this share of its largest is a boom, not the fuselage.</summary>
    public const float BoomShare = 0.45f;
    /// <summary>A spike of the top narrower than twice this (m) is a mast or an aerial, not the roof.</summary>
    public const float SpikeRadius = 0.3f;

    /// <summary>
    /// An airframe (a helicopter: a cabin, a long thin tail boom, a rotor mast) burns in its fuselage only, as a car burns in its
    /// body: the map keeps the rows about the one of largest cross-section (its height over its underside, summed across: a stub
    /// wing is wide but thin) while theirs is at least <see cref="BoomShare"/> of it (the boom and the tail beyond stand charred,
    /// unburnt), and its roof is the cabin's, not the mast's (<see cref="SpikeRadius"/>). The
    /// outline's middle, half sizes and height are the fuselage's.
    /// </summary>
    private static void Fuselage(FireMap map, float[] top, float[] floor, bool[] covered, float dx, float dz)
    {
        var area = new float[H];
        int widest = 0;
        for (int z = 0; z < H; z++)
        {
            for (int x = 0; x < W; x++) if (covered[z * W + x]) area[z] += top[z * W + x] - floor[z * W + x];
            if (area[z] > area[widest]) widest = z;
        }
        if (area[widest] <= 0f) return;
        float need = BoomShare * area[widest];
        // (a single narrow row, a seam between panels, does not end it)
        bool Wide(int z) => z >= 0 && z < H && area[z] >= need;
        int z0 = widest, z1 = widest;
        while (z0 > 0 && (Wide(z0 - 1) || Wide(z0 - 2))) z0--;
        while (z1 < H - 1 && (Wide(z1 + 1) || Wide(z1 + 2))) z1++;
        for (int z = 0; z < H; z++)
            if (z < z0 || z > z1)
                for (int x = 0; x < W; x++) { int i = z * W + x; covered[i] = false; top[i] = 0f; floor[i] = float.MaxValue; }
        // the roof: the highest top that holds over a square SpikeRadius either way; what stands above it is cut down to it
        int rx = Math.Max(1, (int)MathF.Round(SpikeRadius / dx)), rz = Math.Max(1, (int)MathF.Round(SpikeRadius / dz));
        float roof = 0f;
        for (int z = z0; z <= z1; z++)
            for (int x = 0; x < W; x++)
            {
                if (!covered[z * W + x]) continue;
                float m = float.MaxValue;
                for (int j = Math.Max(z - rz, 0); j <= Math.Min(z + rz, H - 1); j++)
                    for (int k = Math.Max(x - rx, 0); k <= Math.Min(x + rx, W - 1); k++)
                        m = MathF.Min(m, covered[j * W + k] ? top[j * W + k] : 0f);
                roof = MathF.Max(roof, m);
            }
        float x0 = float.MaxValue, x1 = float.MinValue;
        for (int z = z0; z <= z1; z++)
            for (int x = 0; x < W; x++)
            {
                int i = z * W + x;
                if (!covered[i]) continue;
                top[i] = MathF.Min(top[i], roof + 0.05f);
                floor[i] = MathF.Min(floor[i], top[i]);
                x0 = MathF.Min(x0, x); x1 = MathF.Max(x1, x);
            }
        map.Height = MathF.Max(roof, 0.3f);
        map.MidX = map.MinX + (0.5f * (x0 + x1) + 0.5f) * dx;
        map.HalfWidth = MathF.Max(0.5f * (x1 - x0 + 1) * dx, 0.3f);
        map.MidZ = map.MinZ + (0.5f * (z0 + z1) + 0.5f) * dz;
        map.HalfLength = MathF.Max(0.5f * (z1 - z0 + 1) * dz, 0.5f);
    }

    private static float FireBookNoise(float x, float y, float z)
    {
        static float Hash(int x, int y, int z)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xffffff) / (float)0xffffff;
        }
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        float a = Hash(xi, yi, zi) + (Hash(xi + 1, yi, zi) - Hash(xi, yi, zi)) * fx, b = Hash(xi, yi + 1, zi) + (Hash(xi + 1, yi + 1, zi) - Hash(xi, yi + 1, zi)) * fx;
        return a + (b - a) * fy;
    }

    /// <summary>A two-pass distance transform (m) over the grid: cells at 0 are the seeds; <paramref name="near"/> carries each cell's nearest seed.</summary>
    private static void Distance(float[] d, int[]? near, float dx, float dz)
    {
        float dd = MathF.Sqrt(dx * dx + dz * dz);
        void Relax(int i, int j, float step)
        {
            if (d[j] + step < d[i]) { d[i] = d[j] + step; if (near is not null) near[i] = near[j]; }
        }
        for (int z = 0; z < H; z++)
            for (int x = 0; x < W; x++)
            {
                int i = z * W + x;
                if (x > 0) Relax(i, i - 1, dx);
                if (z > 0) Relax(i, i - W, dz);
                if (x > 0 && z > 0) Relax(i, i - W - 1, dd);
                if (x < W - 1 && z > 0) Relax(i, i - W + 1, dd);
            }
        for (int z = H - 1; z >= 0; z--)
            for (int x = W - 1; x >= 0; x--)
            {
                int i = z * W + x;
                if (x < W - 1) Relax(i, i + 1, dx);
                if (z < H - 1) Relax(i, i + W, dz);
                if (x < W - 1 && z < H - 1) Relax(i, i + W + 1, dd);
                if (x > 0 && z < H - 1) Relax(i, i + W - 1, dd);
            }
    }

    /// <summary>
    /// The noise the volume's flames are cut from, with no engine: <paramref name="n"/> cubed texels, four independent channels, each
    /// a few octaves of value noise that tiles (the lattice wraps), stretched to fill 0..1.
    /// </summary>
    public static byte[] Noise(int n, int seed = 1976)
    {
        var data = new byte[n * n * n * 4];
        System.Threading.Tasks.Parallel.For(0, n, z =>
        {
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        float v = 0f, amp = 0.55f, sum = 0f;
                        int cells = c == 1 ? 8 : 4;
                        for (int o = 0; o < 3; o++)
                        {
                            v += amp * Tile(x * cells / (float)n, y * cells / (float)n, z * cells / (float)n, cells, seed + c * 31 + o * 7);
                            sum += amp; amp *= 0.5f; cells *= 2;
                        }
                        v /= sum;
                        data[((z * n + y) * n + x) * 4 + c] = (byte)(Math.Clamp((v - 0.5f) * 1.9f + 0.5f, 0f, 1f) * 255f + 0.5f);
                    }
        });
        return data;
    }

    private static float Tile(float x, float y, float z, int period, int seed)
    {
        static float Hash(int x, int y, int z, int s)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 1274126177 + s * 974711);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xffffff) / (float)0xffffff;
        }
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
        float fx = x - xi, fy = y - yi, fz = z - zi;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
        int x0 = xi % period, x1 = (xi + 1) % period, y0 = yi % period, y1 = (yi + 1) % period, z0 = zi % period, z1 = (zi + 1) % period;
        float L(float a, float b, float t) => a + (b - a) * t;
        return L(L(L(Hash(x0, y0, z0, seed), Hash(x1, y0, z0, seed), fx), L(Hash(x0, y1, z0, seed), Hash(x1, y1, z0, seed), fx), fy),
                 L(L(Hash(x0, y0, z1, seed), Hash(x1, y0, z1, seed), fx), L(Hash(x0, y1, z1, seed), Hash(x1, y1, z1, seed), fx), fy), fz);
    }
}
