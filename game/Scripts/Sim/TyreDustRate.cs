namespace I76.Game.Sim;

/// <summary>
/// The pure part of the modern look's tyre dust (<see cref="TyreDust"/>; not in the original): how much dust a tyre raises from
/// its ground speed, its slip and the surface under it, and the dust's colour from the ground's fitted palette. No engine here.
/// </summary>
public static class TyreDustRate
{
    /// <summary>
    /// How loose a surface is, 0..1, by the surface table's id (0 Dirt, 1 Light Vegetation, 2 Paved, 3 Packed Dirt, 4 Wash,
    /// 5 Rocky; 6 and 7 repeat 2 and 3): dirt and wash the most, paved none. The stock maps lay 2 under asphalt roads, 3 under
    /// dirt roads, 4 under plank roads and dry river beds (T11's Pecos), 6 under lots and 7 under dirt intersections.
    /// </summary>
    public static float Loose(int surface) => (surface & 7) switch
    {
        0 => 1f,
        1 => 0.55f,
        3 or 7 => 0.6f,
        4 => 0.9f,
        5 => 0.35f,
        _ => 0f,
    };

    /// <summary>
    /// How loose the ground under a tyre is, 0..1, from the surface id and the drawn road there. The stock maps lay the road
    /// ids in a band about 20 m wide round a road's centre line, the 10 m road and 5 m of shoulder a side, so the id alone
    /// would stop the dust 5 m before the tarmac: on a road's ribbon its kind decides (<paramref name="roadKind"/>, kind % 3:
    /// asphalt none, dirt as packed dirt, planks a trace); off it, a road id (2, 3, 4) within <see cref="RoadRibbons.Shoulder"/>
    /// of a ribbon is the shoulder, plain dirt; elsewhere the id's own (<see cref="Loose"/>: a 4 far from any road is a dry wash).
    /// </summary>
    public static float Ground(int surface, int roadKind, bool nearRoad)
    {
        if (roadKind >= 0) return roadKind switch { 0 => 0f, 1 => Loose(3), _ => 0.15f };
        int id = surface & 7;
        if (nearRoad && id is 2 or 3 or 4) return Loose(0);
        return Loose(id);
    }

    /// <summary>
    /// A tyre's slip, 0..1: the car's sideways speed at the rear axle (m/s), wheelspin (throttle on a driven tyre at low
    /// speed), braking (throttle below zero while rolling forward), the handbrake on a rear tyre, and the sim's sliding flag.
    /// </summary>
    public static float Slip(float lateral, float forward, float throttle, bool rear, bool handbrake, bool sliding)
    {
        float side = SmoothStep(0.8f, 6f, MathF.Abs(lateral));
        float spin = rear && throttle > 0.3f ? (throttle - 0.3f) / 0.7f * 0.8f * (1f - SmoothStep(3f, 14f, MathF.Abs(forward))) : 0f;
        float brake = throttle < -0.2f && forward > 1.5f ? -throttle * 0.55f * SmoothStep(1.5f, 8f, forward) : 0f;
        float hand = rear && handbrake ? 0.9f * SmoothStep(1f, 5f, MathF.Abs(forward)) : 0f;
        float slide = sliding ? 0.6f : 0f;
        return Math.Clamp(MathF.Max(MathF.Max(side, spin), MathF.Max(MathF.Max(brake, hand), slide)), 0f, 1f);
    }

    /// <summary>
    /// The dust a tyre raises, 0..1: a little from rolling at speed (none below walking pace), more from slipping, times how
    /// loose the ground is; none off the ground.
    /// </summary>
    public static float Strength(float speed, float slip, int surface, bool contact) => Strength(speed, slip, Loose(surface), contact);

    /// <summary>As above, with the ground's looseness (<see cref="Ground"/>) given.</summary>
    public static float Strength(float speed, float slip, float loose, bool contact)
    {
        if (!contact) return 0f;
        if (loose <= 0f) return 0f;
        float roll = 0.45f * SmoothStep(2f, 25f, speed);
        float kick = 0.85f * Math.Clamp(slip, 0f, 1f);
        return Math.Clamp(roll + kick, 0f, 1f) * loose;
    }

    /// <summary>The share of a car's emitter to use (its particle count's fraction) for its four tyres' strengths.</summary>
    public static float Ratio(float sum) => Math.Clamp(sum / 2.2f, 0f, 1f);

    /// <summary>
    /// The dust's colour (sRGB 0..1) from the ground's palette (<see cref="I76.Game.World.GroundNoise"/>: colours by brightness,
    /// darkest first): the mean of its lighter half (the fine soil, not the pebbles and shade), greyed a third toward its own
    /// brightness and lifted, as a cloud of fine dust shows lighter and duller than the ground it came from.
    /// </summary>
    public static System.Numerics.Vector3 Colour(IReadOnlyList<System.Numerics.Vector3> palette)
    {
        if (palette.Count == 0) return new System.Numerics.Vector3(0.62f, 0.52f, 0.40f);
        var sum = System.Numerics.Vector3.Zero;
        int from = palette.Count / 2;
        for (int i = from; i < palette.Count; i++) sum += palette[i];
        var mean = sum / (palette.Count - from);
        float lum = 0.299f * mean.X + 0.587f * mean.Y + 0.114f * mean.Z;
        var c = System.Numerics.Vector3.Lerp(mean, new System.Numerics.Vector3(lum), 0.35f) * 1.45f + new System.Numerics.Vector3(0.07f);
        return new System.Numerics.Vector3(Math.Clamp(c.X, 0f, 1f), Math.Clamp(c.Y, 0f, 1f), Math.Clamp(c.Z, 0f, 1f));
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

/// <summary>
/// The mission's road ribbons (the quads the original draws between each pair of road points, kind % 3) in a grid, for
/// what lies under a point and whether one is near (<see cref="TyreDustRate.Ground"/>). Game frame, x and z. No engine here.
/// </summary>
public sealed class RoadRibbons
{
    /// <summary>How far past a ribbon's edge the shoulder runs (the road ids' band: 5 m a side, wider on some maps).</summary>
    public const float Shoulder = 7f;
    private const float Cell = 16f;
    private readonly Dictionary<(int, int), List<int>> _grid = [];
    private readonly List<(System.Numerics.Vector2 A, System.Numerics.Vector2 B, System.Numerics.Vector2 C, System.Numerics.Vector2 D, int Kind)> _quads = [];

    /// <param name="pieces">Each road as its kind and its points' (left, right) edges, game frame.</param>
    public RoadRibbons(IEnumerable<(uint Kind, IReadOnlyList<(System.Numerics.Vector3 Left, System.Numerics.Vector3 Right)> Points)> pieces)
    {
        foreach (var (kind, pts) in pieces)
            for (int j = 0; j + 1 < pts.Count; j++)
            {
                static System.Numerics.Vector2 Xz(System.Numerics.Vector3 v) => new(v.X, v.Z);
                var q = (Xz(pts[j].Right), Xz(pts[j].Left), Xz(pts[j + 1].Left), Xz(pts[j + 1].Right), (int)(kind % 3));
                int k = _quads.Count;
                _quads.Add(q);
                float x0 = MathF.Min(MathF.Min(q.Item1.X, q.Item2.X), MathF.Min(q.Item3.X, q.Item4.X)) - Shoulder;
                float x1 = MathF.Max(MathF.Max(q.Item1.X, q.Item2.X), MathF.Max(q.Item3.X, q.Item4.X)) + Shoulder;
                float z0 = MathF.Min(MathF.Min(q.Item1.Y, q.Item2.Y), MathF.Min(q.Item3.Y, q.Item4.Y)) - Shoulder;
                float z1 = MathF.Max(MathF.Max(q.Item1.Y, q.Item2.Y), MathF.Max(q.Item3.Y, q.Item4.Y)) + Shoulder;
                for (int cz = (int)MathF.Floor(z0 / Cell); cz <= (int)MathF.Floor(z1 / Cell); cz++)
                    for (int cx = (int)MathF.Floor(x0 / Cell); cx <= (int)MathF.Floor(x1 / Cell); cx++)
                    {
                        if (!_grid.TryGetValue((cx, cz), out var l)) _grid[(cx, cz)] = l = [];
                        l.Add(k);
                    }
            }
    }

    public int Count => _quads.Count;

    /// <summary>The kind (0 asphalt, 1 dirt, 2 planks) of the ribbon under (x, z), or -1; and whether one lies within <see cref="Shoulder"/>.</summary>
    public (int Kind, bool Near) At(double x, double z)
    {
        if (!_grid.TryGetValue(((int)Math.Floor(x / Cell), (int)Math.Floor(z / Cell)), out var list)) return (-1, false);
        var p = new System.Numerics.Vector2((float)x, (float)z);
        bool near = false;
        int under = -1;
        foreach (int k in list)
        {
            var (a, b, c, d, kind) = _quads[k];
            if (InTriangle(p, a, b, c) || InTriangle(p, a, c, d)) under = under < 0 ? kind : Math.Min(under, kind);   // asphalt over dirt where two meet
            else if (!near && MathF.Min(MathF.Min(SegmentDistance(p, a, b), SegmentDistance(p, b, c)), MathF.Min(SegmentDistance(p, c, d), SegmentDistance(p, d, a))) <= Shoulder) near = true;
        }
        return (under, near || under >= 0);
    }

    private static float Cross(System.Numerics.Vector2 o, System.Numerics.Vector2 a, System.Numerics.Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool InTriangle(System.Numerics.Vector2 p, System.Numerics.Vector2 a, System.Numerics.Vector2 b, System.Numerics.Vector2 c)
    {
        float d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    private static float SegmentDistance(System.Numerics.Vector2 p, System.Numerics.Vector2 a, System.Numerics.Vector2 b)
    {
        var ab = b - a;
        float l2 = ab.LengthSquared();
        float t = l2 < 1e-9f ? 0f : Math.Clamp(System.Numerics.Vector2.Dot(p - a, ab) / l2, 0f, 1f);
        return System.Numerics.Vector2.Distance(p, a + ab * t);
    }
}
