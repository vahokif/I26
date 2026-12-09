namespace I76.Formats.Assembly;

/// <summary>
/// Where a car leaves the ground: the lips on the ground a car reaches (<see cref="GroundReach"/>'s 1.25 m grid), and what Smooth
/// Terrain's drawn ground makes of each jump (`i76 terrainjumps`, JumpTests).
///
/// A lip is a vertex of the original's grid where the slope along one of the grid's eight ways drops by <see cref="KinkMin"/> or more
/// from the quad before it to the quad after it (a convex kink: a ramp's top, a plateau's rim), the ground falling <see cref="DropMin"/>
/// or more under it within <see cref="DropReach"/> on (a car at speed flies off it), its take-off run (the <see cref="RunSteps"/> quads
/// before it) on ground a car reaches; per vertex the most kinked way, and only the most kinked vertex along it. Lip vertices side by
/// side are one lip (eight-connected), a ramp's and a rim's never joined: a ramp's lip has the ground rising to it by
/// <see cref="RampMin"/>° or more, and either drops no more than <see cref="RampDrop"/> (a kicker, a ramp over a gap) or has ground
/// rising to it over a whole sample before too (a run-up: a ramp to a cliff); a rim's is a plateau's edge, or a cliff's edge with a
/// sample's bump on it (the samples' teeth along a slanted cliff's rim, which Smooth Terrain straightens to the cliff's line).
///
/// Each lip vertex is read on both grounds along its way as a jump: a point at <see cref="Speed"/> follows the ground from
/// <see cref="Approach"/> quads before the lip (fewer where the ground before it is not reached), leaves it where the ground falls away under its flight, and lands where it meets the
/// ground again; the first flight of <see cref="MinFlight"/> quads or more that carries over the lip, leaving before <see cref="Search"/> quads past
/// it, is the jump (none: the car rolls over it). Its take-off angle (degrees: the slope over the <see cref="RunSteps"/> quads before
/// it leaves, about a car's length), take-off height and where it lands (metres along the way from the original's lip). Read so, a lip
/// that straightening moves a metre or two (a slanted cliff's sawtooth cut to its line) is the same jump, and a lip that smoothing
/// rounds takes off where the rounding starts, lower (and flatter where the whole run-up is flattened), as a car at speed does.
/// </summary>
public static class TerrainJumps
{
    /// <summary>The least drop in the slope across a lip vertex, degrees (the angle before it less the angle after it).</summary>
    public const double KinkMin = 20;
    /// <summary>The least the ground falls under the lip within <see cref="DropReach"/> on, metres.</summary>
    public const double DropMin = 1;
    /// <summary>How far on (metres) the drop is read.</summary>
    public const double DropReach = 5;
    /// <summary>Quads before the lip that must be ground a car reaches, and over which the ramp's rise is read.</summary>
    public const int RunSteps = 2;
    /// <summary>A lip whose ground rises to it by at least this (degrees, over <see cref="RunSteps"/>) is a ramp's; under it a rim's.</summary>
    public const double RampMin = 5;
    /// <summary>The steepest run-up a car drives (degrees: <see cref="GroundReach.Climb"/>): a steeper one is a wall whose top is no take-off.</summary>
    public static readonly double MaxRise = Deg(GroundReach.Climb);
    /// <summary>The most a ramp's lip with a short run-up drops within <see cref="DropReach"/>, metres (more: a cliff's rim).</summary>
    public const double RampDrop = 10;
    /// <summary>The jump's speed, m/s (72 km/h).</summary>
    public const double Speed = 20;
    /// <summary>Quads before the lip the jump starts from on the ground.</summary>
    public const int Approach = 8;
    /// <summary>Quads past the lip the jump's take-off is looked for.</summary>
    public const int Search = 4;
    /// <summary>The shortest flight that is a jump, quads (a hop over a sample's 10 cm step is not).</summary>
    public const double MinFlight = 2;
    /// <summary>How far past the lip (metres) a flight is followed; one that has not landed by then lands there.</summary>
    public const double Reach = 120;
    private const double Gravity = 9.8;

    /// <summary>
    /// A jump off a lip on one ground: the take-off angle (degrees), height (metres) and place (metres along the way from the lip, −
    /// before it), where it lands (metres from the lip), and the drop beyond the lip and the kink at it (degrees) as read there.
    /// </summary>
    public readonly record struct Jump(double Angle, double Height, double TakeOff, double Land, double Drop, double Kink);

    /// <summary>
    /// One lip: how many vertices; the vertex where the drawn ground changes the take-off angle most (metres, the way) with both
    /// grounds' jumps there; the largest take-off height change and landing change over its vertices.
    /// </summary>
    public sealed record Lip(int Count, bool Ramp, int Dx, int Dz, double X, double Z, Jump Original, Jump Drawn)
    {
        /// <summary>Whether the run-up of the lip's vertex changed most crosses only plane cells (<see cref="Vertex.Plane"/>).</summary>
        public bool Plane { get; init; }
        /// <summary>The take-off angle's change (drawn less original), degrees, at the lip's vertex changed most.</summary>
        public double AngleChange => Drawn.Angle - Original.Angle;
        /// <summary>The largest take-off height change over the lip (drawn less original), metres, and where.</summary>
        public double HeightChange { get; init; }
        public double HeightX { get; init; }
        public double HeightZ { get; init; }
        /// <summary>The largest change to where the jump lands over the lip (drawn less original), metres.</summary>
        public double LandChange { get; init; }
    }

    private static readonly (int Dx, int Dz)[] Ways = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1)];

    private static double Deg(double slope) => DetMath.Atan(slope) * (180 / Math.PI);

    private static bool Inside(GroundReach.Grid g, int i, int j) => i >= 0 && j >= 0 && i < g.W && j < g.H;

    /// <summary>
    /// The kink at vertex (i, j) of <paramref name="g"/> along (dx, dz) (degrees), the drop beyond it (metres) and the rise to it
    /// (degrees, over <see cref="RunSteps"/>, and over the quad before it), or null where a height it reads is off the grid or NaN.
    /// </summary>
    public static (double Kink, double Drop, double Rise, double Before)? Kink(GroundReach.Grid g, int i, int j, int dx, int dz)
    {
        double len = GroundReach.Step * Math.Sqrt(dx * dx + dz * dz);
        int ahead = (int)Math.Ceiling(DropReach / len - 1e-9);
        if (!Inside(g, i - RunSteps * dx, j - RunSteps * dz) || !Inside(g, i + ahead * dx, j + ahead * dz)) return null;
        double Y(int s) => g.Y[(j + s * dz) * g.W + i + s * dx];
        double y0 = Y(0), yb = Y(-1), yr = Y(-RunSteps), ya = Y(1);
        if (double.IsNaN(y0) || double.IsNaN(yb) || double.IsNaN(yr) || double.IsNaN(ya)) return null;
        double low = ya;
        for (int s = 2; s <= ahead; s++)
        {
            double v = Y(s);
            if (double.IsNaN(v)) return null;
            low = Math.Min(low, v);
        }
        return (Deg((y0 - yb) / len) - Deg((ya - y0) / len), y0 - low, Deg((y0 - yr) / (RunSteps * len)), Deg((y0 - yb) / len));
    }

    /// <summary>
    /// The jump off vertex (i, j) of <paramref name="g"/> along (dx, dz) (see the class): null where the ground it starts on is off the
    /// grid or NaN.
    /// </summary>
    public static Jump? Fly(GroundReach.Grid g, int i, int j, int dx, int dz, int back = Approach)
    {
        back = Math.Clamp(back, 1, Approach);
        double len = GroundReach.Step * Math.Sqrt(dx * dx + dz * dz);
        int far = (int)Math.Ceiling(Reach / len);
        // the profile: heights from `back` before the lip to Reach past it (NaN past the grid)
        int n = back + far + 1;
        Span<double> y = n <= 512 ? stackalloc double[n] : new double[n];
        for (int s = 0; s < n; s++)
        {
            int ii = i + (s - back) * dx, jj = j + (s - back) * dz;
            y[s] = Inside(g, ii, jj) ? g.Y[jj * g.W + ii] : double.NaN;
        }
        for (int s = 0; s <= back + 1; s++) if (double.IsNaN(y[s])) return null;
        // along the ground until it falls away under the flight; the first flight over the lip leaving before Search past it
        double k = Gravity * len * len / (2 * Speed * Speed);
        double bestLen = -1, bestSlope = 0, bestLand = 0;
        int bestAt = back;
        int at = 1;
        double slope = (y[1] - y[0]) / len;
        while (at < n - 1 && !double.IsNaN(y[at + 1]))
        {
            // a ballistic point leaving vertex `at` with this slope drops by k (1 + slope²) a quad squared under its line
            double next = y[at] + slope * len - k * (1 + slope * slope);
            if (y[at + 1] >= next - 1e-9)
            {
                slope = (y[at + 1] - y[at]) / len;
                at++;
                continue;
            }
            // airborne from `at`: lands where the ground comes up to the flight (between quads, linearly)
            int from = at;
            double land = double.NaN, prevGap = y[at] - y[at];
            int s = 1;
            for (; from + s < n; s++)
            {
                if (double.IsNaN(y[from + s])) break;
                double fly = y[from] + slope * len * s - k * (1 + slope * slope) * s * s;
                double gap = fly - y[from + s];
                if (gap <= 0) { land = s - 1 + prevGap / (prevGap - gap); break; }
                prevGap = gap;
            }
            if (double.IsNaN(land)) land = s - 1;
            // the jump: the first flight of MinFlight or more over the lip
            if (from <= back + Search && land >= MinFlight && from + land > back)
            {
                bestLen = land; bestAt = from; bestSlope = slope; bestLand = (from - back + land) * len;
                break;
            }
            // on from the ground where it lands
            int on = from + Math.Max(1, (int)Math.Ceiling(land));
            if (on >= n - 1 || double.IsNaN(y[on])) break;
            slope = (y[on] - y[on - 1]) / len;
            at = on;
            if (at > back + Search) break;
        }
        var lip = Kink(g, i, j, dx, dz);
        if (bestLen < 0)
            // never left the ground near the lip: it takes off nowhere, and "lands" where it went over it
            return new Jump(Deg((y[back] - y[back - Math.Min(back, RunSteps)]) / (Math.Min(back, RunSteps) * len)), y[back], 0, 0, lip?.Drop ?? 0, lip?.Kink ?? 0);
        // the take-off angle over the run-up's last RunSteps quads (a car's length: a quad's slope reads a 4 cm step as 2°)
        int r0 = Math.Max(0, bestAt - RunSteps);
        double angle = bestAt > r0 ? Deg((y[bestAt] - y[r0]) / ((bestAt - r0) * len)) : Deg(bestSlope);
        return new Jump(angle, y[bestAt], (bestAt - back) * len, bestLand, lip?.Drop ?? 0, lip?.Kink ?? 0);
    }

    /// <summary>Whether the ground rises by <see cref="RampMin"/>° or more over the sample before the lip's run-up too (a quad's length as many quads back as a sample).</summary>
    private static bool RunUp(GroundReach.Grid g, int i, int j, int dx, int dz)
    {
        int n = GroundReach.PerSample, a = RunSteps, b = RunSteps + n;
        if (!Inside(g, i - b * dx, j - b * dz)) return false;
        double ya = g.Y[(j - a * dz) * g.W + i - a * dx], yb = g.Y[(j - b * dz) * g.W + i - b * dx];
        return Deg((ya - yb) / (n * GroundReach.Step * Math.Sqrt(dx * dx + dz * dz))) >= RampMin;
    }

    /// <summary>The most a cell's samples twist (metres: a − b − c + d) for a run-up crossing it to be a ramp's face.</summary>
    public const double TwistMax = 0.5;

    /// <summary>
    /// Whether the run-up to the lip at vertex (i, j) along (dx, dz) crosses only cells whose samples (the original's grid's every
    /// <see cref="GroundReach.PerSample"/>-th vertex) twist by <see cref="TwistMax"/> or less: a cell with one corner a level off the others
    /// is a step at a slant, its bilinear surface rising across the step's corner (a slanted wall's tooth, which Smooth Terrain straightens
    /// to the wall's line); a ramp's face is plane.
    /// </summary>
    public static bool Plane(GroundReach.Grid g, int i, int j, int dx, int dz)
    {
        const int n = GroundReach.PerSample;
        for (double t = 0.5; t < RunSteps; t += 1)
        {
            int ci = (int)Math.Floor((i - dx * t) / n) * n, cj = (int)Math.Floor((j - dz * t) / n) * n;
            if (ci < 0 || cj < 0 || ci + n >= g.W || cj + n >= g.H) return false;
            double a = g.Y[cj * g.W + ci], b = g.Y[cj * g.W + ci + n], c = g.Y[(cj + n) * g.W + ci], d = g.Y[(cj + n) * g.W + ci + n];
            if (!(Math.Abs(a - b - c + d) <= TwistMax)) return false;
        }
        return true;
    }

    /// <summary>Whether vertex k is on a reached square (<see cref="GroundReach.Fill"/>: 2 × 2 quads, indexed by their low corner).</summary>
    private static bool Touches(bool[] reach, int k, int w)
    {
        int i = k % w;
        for (int dj = 0; dj <= 2; dj++)
            for (int di = 0; di <= Math.Min(2, i); di++)
            {
                int q = k - dj * w - di;
                if (q >= 0 && reach[q]) return true;
            }
        return false;
    }

    /// <summary>
    /// The lip vertices of <paramref name="g"/> on the ground <paramref name="reach"/> covers (the take-off run's vertices touching a
    /// reached square): per vertex the most kinked way (0 none, else 1 + its index in the eight ways), and whether a ramp's.
    /// </summary>
    public static (byte[] Way, bool[] Ramp) Lips(GroundReach.Grid g, bool[] reach)
    {
        int w = g.W, h = g.H;
        var way = new byte[w * h];
        var ramp = new bool[w * h];
        Parallel.For(0, h, j =>
        {
            for (int i = 0; i < w; i++)
            {
                int k = j * w + i;
                if (!Touches(reach, k, w)) continue;
                double best = KinkMin;
                for (int d = 0; d < Ways.Length; d++)
                {
                    var (dx, dz) = Ways[d];
                    if (!Inside(g, i - RunSteps * dx, j - RunSteps * dz)) continue;
                    if (!Touches(reach, k - dz * w - dx, w) || !Touches(reach, k - RunSteps * (dz * w + dx), w)) continue;
                    // a ramp a car drives up (not a wall's top seen from its foot), the first way of equally kinked ones
                    if (Kink(g, i, j, dx, dz) is not { } s || (way[k] != 0 ? s.Kink <= best : s.Kink < best) || s.Drop < DropMin || s.Rise > MaxRise || s.Before > MaxRise) continue;
                    // the most kinked vertex along its way (a lip one vertex thin)
                    if (Kink(g, i - dx, j - dz, dx, dz) is { } sb && sb.Kink > s.Kink) continue;
                    if (Kink(g, i + dx, j + dz, dx, dz) is { } sa && sa.Kink >= s.Kink) continue;
                    best = s.Kink; way[k] = (byte)(d + 1);
                    ramp[k] = s.Rise >= RampMin && (s.Drop <= RampDrop || RunUp(g, i, j, dx, dz));
                }
            }
        });
        return (way, ramp);
    }

    /// <summary>One lip vertex read on both grounds: its grid index, its way (index into the eight), whether a ramp's, and the two jumps.</summary>
    public readonly record struct Vertex(int K, int Way, bool Ramp, Jump? Original, Jump? Drawn)
    {
        /// <summary>Whether the run-up crosses only plane cells (<see cref="Plane"/>): a ramp's face, not a slanted wall's tooth.</summary>
        public bool Plane { get; init; }
        public (int Dx, int Dz) Step => Ways[Way];
        /// <summary>Whether the drawn ground's jump is the original's within these (degrees, metres): both fly or neither does.</summary>
        public bool Within(double angle, double height) => Original is { } a && Drawn is { } b
            && Math.Abs(b.Angle - a.Angle) <= angle && Math.Abs(b.Height - a.Height) <= height && a.Land > 0 == b.Land > 0;
    }

    /// <summary>
    /// Every lip vertex of the original on the ground it reaches (<paramref name="reach"/>, <see cref="GroundReach.Fill"/> on the
    /// original) and the jumps off it on both grounds (the drawn: the same grid, NaN where it has none), in grid order.
    /// </summary>
    public static List<Vertex> Compare(GroundReach.Grid original, GroundReach.Grid drawn, bool[] reach)
    {
        int w = original.W;
        var (way, ramp) = Lips(original, reach);
        var idx = new List<int>();
        for (int k = 0; k < way.Length; k++) if (way[k] != 0) idx.Add(k);
        var o = new Vertex[idx.Count];
        // both grounds' jumps off every lip vertex, on every core
        Parallel.For(0, idx.Count, t =>
        {
            int k = idx[t];
            var (dx, dz) = Ways[way[k] - 1];
            // the run-up: back from the lip while the original's ground is reached
            int i = k % w, j = k / w, back = RunSteps;
            while (back < Approach && Inside(original, i - (back + 1) * dx, j - (back + 1) * dz) && Touches(reach, k - (back + 1) * (dz * w + dx), w)) back++;
            o[t] = new Vertex(k, way[k] - 1, ramp[k], Fly(original, i, j, dx, dz, back), Fly(drawn, i, j, dx, dz, back)) { Plane = Plane(original, i, j, dx, dz) };
        });
        return [.. o];
    }

    /// <summary>
    /// The original's lips on the ground it reaches (<paramref name="reach"/>, <see cref="GroundReach.Fill"/> on the original) and the
    /// jumps off them on both grounds (the drawn: the same grid, NaN where it has none), the largest take-off change first.
    /// </summary>
    public static List<Lip> Survey(GroundReach.Grid original, GroundReach.Grid drawn, bool[] reach) => Survey(original, Compare(original, drawn, reach));

    /// <summary>The lips (connected lip vertices) of <see cref="Compare"/>'s vertices, the largest take-off change first.</summary>
    public static List<Lip> Survey(GroundReach.Grid original, List<Vertex> vs)
    {
        int w = original.W, h = original.H;
        var way = new byte[w * h];
        var ramp = new bool[w * h];
        foreach (var v in vs) { way[v.K] = (byte)(v.Way + 1); ramp[v.K] = v.Ramp; }
        var idx = vs.Select(v => v.K).ToList();
        var jo = vs.Select(v => v.Original).ToArray();
        var jd = vs.Select(v => v.Drawn).ToArray();
        var at = new Dictionary<int, int>(idx.Count);
        for (int t = 0; t < idx.Count; t++) at[idx[t]] = t;
        var seen = new bool[w * h];
        var lips = new List<Lip>();
        var stack = new Stack<int>();
        foreach (int k0 in idx)
        {
            if (seen[k0]) continue;
            seen[k0] = true; stack.Push(k0);
            int count = 0, wk = -1;
            bool plane = false;
            Jump wo = default, wdr = default;
            double worstA = -1, worstH = 0, hx = 0, hz = 0, worstL = 0;
            while (stack.Count > 0)
            {
                int k = stack.Pop(), i = k % w, j = k / w;
                count++;
                if (jo[at[k]] is { } a && jd[at[k]] is { } b)
                {
                    double da = Math.Abs(b.Angle - a.Angle);
                    if (da > worstA) { worstA = da; wk = k; wo = a; wdr = b; plane = vs[at[k]].Plane; }
                    if (Math.Abs(b.Height - a.Height) > Math.Abs(worstH)) { worstH = b.Height - a.Height; hx = original.WorldX(i); hz = original.WorldZ(j); }
                    if (Math.Abs(b.Land - a.Land) > Math.Abs(worstL)) worstL = b.Land - a.Land;
                }
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int ii = i + di, jj = j + dj;
                        if (ii < 0 || jj < 0 || ii >= w || jj >= h) continue;
                        int q = jj * w + ii;
                        if (way[q] != 0 && !seen[q] && ramp[q] == ramp[k0]) { seen[q] = true; stack.Push(q); }
                    }
            }
            if (wk < 0) continue;
            var (ddx, ddz) = Ways[way[wk] - 1];
            lips.Add(new Lip(count, ramp[k0], ddx, ddz, original.WorldX(wk % w), original.WorldZ(wk / w), wo, wdr)
            { HeightChange = worstH, HeightX = hx, HeightZ = hz, LandChange = worstL, Plane = plane });
        }
        lips.Sort((a, b) => Math.Abs(b.AngleChange).CompareTo(Math.Abs(a.AngleChange)));
        return lips;
    }
}
