using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// The rebuilt smoke's parcels (SmokeModel's stages): one pool for every source (damage, wrecks, guns, trails, blasts), each
/// parcel stepped by SmokeRules: it keeps its smoke, climbs to its level-off height, spreads, and merges with near neighbours so the
/// old smoke stays a bounded number of wide blobs (<see cref="SmokeRules.OldCap"/>, and the screens they cover). No engine: the game
/// (DamageSmoke) steps it each frame and hands <see cref="Fill"/>'s buffer to the smoke layer; the tests step it alone. Its jitter is
/// its own Random, never the simulation's.
/// </summary>
public sealed class SmokeField
{
    public const int Capacity = 16000;
    /// <summary>Floats a parcel in <see cref="Fill"/>'s buffer (five vec4 for the layer's model shader).</summary>
    public const int Floats = 20;

    private readonly SmokeParcel[] _p = new SmokeParcel[Capacity];
    private readonly Random _rng = new(2676);
    private readonly Dictionary<long, int> _cells = [];
    private int _next, _frame;

    /// <summary>Live parcels, those whose old form has begun, and the merging's pressure (1: within the cap and the cover budget).</summary>
    public int Live { get; private set; }
    public int Old { get; private set; }
    public float Pressure { get; private set; } = 1f;
    /// <summary>Since the start: parcels merged, dropped faint, and lost to a full pool.</summary>
    public int Merged { get; private set; }
    public int Faded { get; private set; }
    public int Lost { get; private set; }
    /// <summary>Parcels whose life ended (SmokeRules.LifeSeconds; steam and wisps their own seconds).</summary>
    public int Expired { get; private set; }
    /// <summary>The smoke dropped as faint parcels, at a life's end and to a full pool (m2): with <see cref="Mass"/> it is all that was emitted.</summary>
    public double MassGone { get; private set; }
    /// <summary>The screens the parcels' quads covered at the last <see cref="Fill"/>, and the deepest parcel's edge-on optical depth.</summary>
    public float Cover { get; private set; }
    public float Deepest { get; private set; }

    /// <summary>The smoke in the air (m2).</summary>
    public double Mass
    {
        get { double m = 0; for (int i = 0; i < Capacity; i++) if (_p[i].Live) m += _p[i].Mass; return m; }
    }

    public ReadOnlySpan<SmokeParcel> Parcels => _p;

    public void Clear()
    {
        Array.Clear(_p);
        Live = Old = 0; Pressure = 1f; Cover = 0f;
    }

    /// <summary>How full the pool is (0..1): the trails widen their spacing by it.</summary>
    public float Load => Live / (float)Capacity;

    /// <summary>
    /// A new parcel of <paramref name="s"/> at <paramref name="at"/> (game axes) leaving with <paramref name="vel"/> (the air takes it
    /// off at <paramref name="drag"/> a second): <paramref name="mass"/> and <paramref name="size"/> scale the source's; it is out
    /// after <paramref name="delay"/> seconds and shows over <paramref name="fadeIn"/>; <paramref name="age"/> s old already
    /// (<paramref name="grown"/>: and stepped through those seconds, so it is where and as wide as smoke of that age is: a fire that
    /// was burning before it came into reach); <paramref name="even"/>: its size is the source's exactly (a trail's parcels, alike
    /// so they overlap evenly); <paramref name="stretch"/>: born long along its source's motion (SmokeRules.Stretch: a vector, game
    /// axes, its length the extra size along it), the same smoke; <paramref name="leaving"/>: the speed its source moves on at
    /// (m/s): it grows into its stretch as the source leaves it (SmokeRules.StretchGrown), so none of it shows ahead of the source.
    /// Returns its slot.
    /// </summary>
    public int Emit(in SmokeSource s, V3 at, V3 vel, float mass = 1f, float size = 1f, float delay = 0f, float fadeIn = 0f, float drag = 0.9f, float age = 0f, bool even = false, bool grown = false, V3 stretch = default, float leaving = 0f)
    {
        if (s.Mass * mass <= 0f) return -1;
        int slot = Slot();
        float r1 = (float)_rng.NextDouble(), r2 = (float)_rng.NextDouble(), r3 = (float)_rng.NextDouble(), r4 = (float)_rng.NextDouble();
        float vary = even ? 1f : 0.75f + 0.5f * r2;
        float life = s.Seconds > 0f ? s.Seconds * (0.8f + 0.4f * r3) : SmokeRules.LifeSeconds * s.Life * (0.85f + 0.3f * r3);
        float left = s.Rise * (RiseLow + (RiseHigh - RiseLow) * r1), ang = r2 * MathF.Tau, wander = SmokeRules.Wander * (0.5f + r3);
        float ang2 = (float)_rng.NextDouble() * MathF.Tau, outward = left * SmokeRules.OutShare * MathF.Sqrt((float)_rng.NextDouble());
        _p[slot] = new SmokeParcel
        {
            Live = true, X = at.X, Y = at.Y, Z = at.Z, Vx = vel.X, Vy = vel.Y, Vz = vel.Z, Wx = MathF.Cos(ang) * wander, Wz = MathF.Sin(ang) * wander, Ox = MathF.Cos(ang2) * outward, Oz = MathF.Sin(ang2) * outward,
            Sh = s.Size * size * vary, Sv = s.Size * size * vary, Mass = s.Mass * mass, Age = grown ? -delay : age - delay, Left = left, Rise = left, RiseTau = left / MathF.Max(s.RiseSpeed, 0.05f),
            Burst = s.Burst * size * (0.8f + 0.4f * r4), Albedo = s.Albedo, AlbedoAged = s.AlbedoAged, Soot = s.Soot, Tint = s.Tint, TintAged = s.TintAged,
            Detail = s.Detail * (0.8f + 0.4f * r3), Hand = s.Hand, Seed = r4, FadeIn = fadeIn, Drag = drag, Life = life, Spread = s.Spread, Lx = stretch.X, Ly = stretch.Y, Lz = stretch.Z, Lv = leaving,
        };
        if (grown && age > 0f)
        {
            // its past in coarse steps (a second at most): the climb, the outflow, the spread
            ref var p = ref _p[slot];
            for (float past = age; past > 0f; past -= 1f) Advance(ref p, MathF.Min(past, 1f));
        }
        return slot;
    }

    /// <summary>The parcel in a slot (Emit's return), for a source that sets more of it.</summary>
    public ref SmokeParcel At(int slot) => ref _p[slot];

    /// <summary>A parcel's own level-off height is this share of its source's (so a fire's smoke ends as a layer some metres thick).</summary>
    public const float RiseLow = 0.45f, RiseHigh = 1.35f;

    private int Slot()
    {
        int pick = -1;
        float faintest = float.MaxValue;
        for (int tries = 0, at = _next; tries < 256; tries++, at = (at + 1) % Capacity)
        {
            ref var q = ref _p[at];
            if (!q.Live) { pick = at; break; }
            float tau = SmokeRules.PeakTau(q.Mass, q.Sh, q.Sv);
            if (tau < faintest) { faintest = tau; pick = at; }
        }
        if (_p[pick].Live) { Lost++; MassGone += _p[pick].Mass; }
        _next = (pick + 1) % Capacity;
        return pick;
    }

    /// <summary>The parcels' step over <paramref name="dt"/> seconds: climb, drift, growth; then the merging.</summary>
    public void Step(float dt)
    {
        if (dt <= 0f) return;
        int live = 0, old = 0;
        for (int i = 0; i < Capacity; i++)
        {
            ref var p = ref _p[i];
            if (!p.Live) continue;
            live++;
            if (p.Age < 0f) { p.Age = MathF.Min(p.Age + dt, 0f); continue; }   // not yet out (a blast's own sprite still shows)
            if (!Advance(ref p, dt)) { p.Live = false; Expired++; MassGone += p.Mass; live--; continue; }
            if (p.Age >= p.Hand) old++;
        }
        Live = live; Old = old;
        float want = MathF.Max(1f, MathF.Max(old / (float)SmokeRules.OldCap, Cover / SmokeRules.CoverBudget));
        Pressure += (want - Pressure) * MathF.Min(1f, dt / 2f);
        _sinceMerge += dt;
        if (++_frame % 3 == 0) Merge();
    }


    /// <summary>One parcel's step over <paramref name="dt"/>: climb, drift, growth. False: its life is over.</summary>
    private static bool Advance(ref SmokeParcel p, float dt)
    {
        float burst = 1f - MathF.Exp(-dt / SmokeRules.BurstSeconds);
        p.Age += dt;
        // the climb, ever slower, to its level-off height; it widens as it climbs
        float dy = SmokeRules.Rise(ref p.Left, p.RiseTau, dt);
        // its own push, which the air takes off, and its slow wander in the still air
        float keep = MathF.Exp(-p.Drag * dt), move = p.Drag > 1e-3f ? (1f - keep) / p.Drag : dt;
        float outflow = SmokeRules.Outflow(p.Left, p.Rise, p.Age);   // at its height it flows outward, the plume's cap
        p.X += p.Vx * move + (p.Wx + p.Ox * outflow + SmokeRules.DriftX) * dt; p.Y += p.Vy * move + dy; p.Z += p.Vz * move + (p.Wz + p.Oz * outflow + SmokeRules.DriftZ) * dt;
        p.Vx *= keep; p.Vy *= keep; p.Vz *= keep;
        // growth: its burst and the climb's entrainment every way; the air's slow spread sideways, upward only while it climbs or is young
        float db = p.Burst * burst;
        p.Burst -= db;
        float round = db + SmokeRules.Entrain * dy, spread = SmokeRules.SpreadRate(p.Age, SmokeRules.SpreadK, SmokeRules.SpreadP) * p.Spread * dt;
        p.Sh += round + spread;
        p.Sv += round + spread * SmokeRules.UpShare(p.Left, p.Rise, p.Age);
        // a stretched parcel relaxes toward round: its stretch shortens, and half of what it gives up widens it
        float l2 = p.Lx * p.Lx + p.Ly * p.Ly + p.Lz * p.Lz;
        if (l2 > 1e-6f)
        {
            float k = MathF.Exp(-dt / SmokeRules.StretchSeconds);
            p.Lx *= k; p.Ly *= k; p.Lz *= k;
            p.Sh = MathF.Sqrt(p.Sh * p.Sh + 0.5f * l2 * (1f - k * k));
        }
        return p.Life <= 0f || p.Age < p.Life;
    }

    /// <summary>
    /// Near parcels of a size class merge (SmokeRules.Merge): the first parcel found in a cell of the class's grid is its anchor, and
    /// each other one within reach of it goes into it. The grid is shifted by half a cell every other pass, so a pair on a cell's edge
    /// meets the next time. Under pressure the reach widens. A parcel too faint to see goes into its anchor from further off, or goes.
    /// </summary>
    private void Merge()
    {
        _cells.Clear();
        float shift = ((_frame / 3) & 1) * 0.5f;
        float reach = SmokeRules.MergeNear * Math.Clamp(Pressure * Pressure, 1f, 12f);
        bool crowded = Pressure > 2f || Live > Capacity * 0.7f;
        for (int i = 0; i < Capacity; i++)
        {
            ref var p = ref _p[i];
            if (!p.Live || p.Age < 0f) continue;
            // spread past the smoke's reach (SmokeRules.Reach): gone, and its smoke with it (none of it handed to a neighbour: the pall is not kept)
            if (SmokeRules.ReachShown(p.Sh) <= 0.01f) { p.Live = false; Faded++; MassGone += p.Mass; continue; }
            bool faint =SmokeRules.PeakTau(p.Mass * Shown(p), p.Sh, p.Sv) < SmokeRules.Floor && p.Burst < 0.05f;
            // a young parcel keeps its own billow until its detail is all but spent, unless the pool is crowded
            if (!faint && !crowded && p.Age < p.Detail * 0.8f) continue;
            // steam and wisps (a life of seconds) are gone with it: they neither merge nor take smoke in, so none of them becomes haze
            if (p.Life > 0f && p.Life < BriefSeconds) { if (faint) { p.Live = false; Faded++; MassGone += p.Mass; } continue; }
            int level = (int)MathF.Floor(MathF.Log2(MathF.Max(p.Sh, 0.25f)));
            long key = Key(p, level, shift);
            // too faint to see for FaintSeconds with no neighbour to take it: gone (a lone gun's wisp; a column's parcels find each other first)
            if (!faint) p.Faint = 0f;
            else if ((p.Faint += _sinceMerge) > FaintSeconds) { p.Live = false; Faded++; MassGone += p.Mass; continue; }
            if (!_cells.TryGetValue(key, out int j))
            {
                // a faint one also looks among the next size classes' anchors (a wisp inside a wide old blob)
                if (!faint || !(_cells.TryGetValue(Key(p, level + 1, shift), out j) || _cells.TryGetValue(Key(p, level + 2, shift), out j) || _cells.TryGetValue(Key(p, level - 1, shift), out j))) { _cells[key] = i; continue; }
            }
            ref var q = ref _p[j];
            float near = SmokeRules.Nearness(p, q);
            if (near > (faint ? MathF.Max(reach, FaintReach) : reach)) continue;
            // white smoke and soot stay apart (one blob has one albedo) until the pool is crowded
            if (!faint && !crowded && MathF.Abs(SmokeRules.Aged(p.Albedo, p.AlbedoAged, p.Age) - SmokeRules.Aged(q.Albedo, q.AlbedoAged, q.Age)) > 0.25f) continue;
            q = SmokeRules.Merge(q, p);
            q.Faint = 0f;
            p.Live = false;
            Merged++;
        }
        _sinceMerge = 0f;
    }

    /// <summary>The cell of a size class's grid a parcel is in (cells twice the class's size wide, half that high).</summary>
    private static long Key(in SmokeParcel p, int level, float shift)
    {
        float cell = MathF.Pow(2f, level + 1), cv = MathF.Max(cell * 0.5f, 1f);
        return ((long)(level + 8) << 58) ^ ((long)Math.Floor(p.X / cell + shift) * 73856093L) ^ ((long)Math.Floor(p.Y / cv + shift) * 19349663L) ^ ((long)Math.Floor(p.Z / cell + shift) * 83492791L);
    }

    /// <summary>A faint parcel merges with a neighbour within this nearness (wider than a visible one's), and goes after this long with none.</summary>
    public const float FaintReach = 2.5f, FaintSeconds = 6f;
    /// <summary>A parcel with a life under this is brief (steam, a brake's wisp): it keeps to itself and ends with its life.</summary>
    public const float BriefSeconds = 30f;

    /// <summary>The share of a parcel's smoke that shows now: easing in after its delay, thinning away over the last of its life.</summary>
    public static float Shown(in SmokeParcel p) => (p.FadeIn > 0f ? Math.Clamp(p.Age / p.FadeIn, 0f, 1f) : 1f) * (p.Life > 0f ? SmokeRules.LifeShown(p.Age, p.Life) : 1f) * SmokeRules.ReachShown(p.Sh);
    private float _sinceMerge;

    /// <summary>
    /// The parcels for the smoke layer's model shader, <see cref="Floats"/> each: the centre (Godot axes from <paramref name="origin"/>,
    /// the floating origin in game axes) and the sideways size; the upward size, the smoke, the young detail (1..0), the seed; the
    /// albedo, the old form's share (0..1), the soot, the age; the tint. Those further than <paramref name="far"/> from
    /// <paramref name="eye"/> (game axes) are left out. Also measures the screens their quads cover (<see cref="Cover"/>) for a
    /// camera of <paramref name="tanHalf"/> and <paramref name="aspect"/>. Returns the count.
    /// </summary>
    public int Fill(float[] buf, V3 origin, V3 eye, float far, float tanHalf, float aspect)
    {
        int n = 0, most = buf.Length / Floats;
        float cover = 0f, deepest = 0f, screen = 4f * tanHalf * tanHalf * MathF.Max(aspect, 0.1f);
        bool gather = SmokeRules.Enclose;
        _around[0].Live = _around[1].Live = false;
        int gathered = 0;
        for (int i = 0; i < Capacity && n < most - 2; i++)
        {
            ref var p = ref _p[i];
            if (!p.Live || p.Age < 0f) continue;
            float dx = (float)(p.X - eye.X), dy = (float)(p.Y - eye.Y), dz = (float)(p.Z - eye.Z), dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            float reach = Reach * p.Sh;
            if (dist > far + reach) continue;
            float mass = p.Mass * Shown(p);
            if (mass <= 0f) continue;
            deepest = MathF.Max(deepest, SmokeRules.PeakTau(mass, p.Sh, p.Sv));
            bool inside = dist < Inside * reach;
            // the old blobs the eye is in or by are each drawn over the whole screen: they are handed over as one pale and one dark
            // blob holding their smoke (SmokeRules.Merge: the masses, the mass-weighted centre, the combined spread), so the driver
            // inside a battle's smoke costs two screens of it, not one for every blob round him
            if (gather && inside && SmokeRules.Old(p.Age, p.Hand) >= 1f)
            {
                ref var a = ref _around[SmokeRules.Sooted(SmokeRules.Aged(p.Albedo, p.AlbedoAged, p.Age), p.Soot) >= 0.55f ? 0 : 1];
                var q = p;
                q.Mass = mass; q.FadeIn = 0f; q.Lx = q.Ly = q.Lz = 0f;
                // (its look as it is now: the aged albedo and tint kept through the merge)
                q.Albedo = q.AlbedoAged = SmokeRules.Aged(p.Albedo, p.AlbedoAged, p.Age);
                float ka = MathF.Exp(-p.Age / SmokeRules.AgeSeconds);
                q.Tint = q.TintAged = p.TintAged + (p.Tint - p.TintAged) * ka;
                a = a.Live ? SmokeRules.Merge(a, q) : q;
                gathered++;
                continue;
            }
            cover += inside ? 1f : MathF.Min(1f, 4f * reach * Reach * MathF.Max(p.Sv, 0.3f * p.Sh) / (dist * dist * screen));
            Write(buf, n++ * Floats, p, mass, origin, SmokeRules.Old(p.Age, p.Hand));
        }
        for (int k = 0; k < 2; k++)
            if (_around[k].Live) { cover += 1f; Write(buf, n++ * Floats, _around[k], _around[k].Mass, origin, 1f); }
        Gathered = gathered;
        Cover = cover; Deepest = deepest;
        return n;
    }

    private readonly SmokeParcel[] _around = new SmokeParcel[2];
    /// <summary>The old blobs round the eye that the last <see cref="Fill"/> handed over as one or two (SmokeRules.Enclose).</summary>
    public int Gathered { get; private set; }

    private static void Write(float[] buf, int o, in SmokeParcel p, float mass, V3 origin, float old)
    {
        buf[o] = (float)(p.X - origin.X); buf[o + 1] = (float)(p.Y - origin.Y); buf[o + 2] = -(float)(p.Z - origin.Z); buf[o + 3] = p.Sh;
        buf[o + 4] = p.Sv; buf[o + 5] = mass; buf[o + 6] = SmokeRules.Detail(p.Age, p.Detail); buf[o + 7] = p.Seed;
        buf[o + 8] = SmokeRules.Sooted(SmokeRules.Aged(p.Albedo, p.AlbedoAged, p.Age), p.Soot); buf[o + 9] = old; buf[o + 10] = p.Soot; buf[o + 11] = p.Age;
        float k = MathF.Exp(-p.Age / SmokeRules.AgeSeconds);
        var tint = p.TintAged + (p.Tint - p.TintAged) * k;
        buf[o + 12] = tint.X; buf[o + 13] = tint.Y; buf[o + 14] = tint.Z; buf[o + 15] = 0f;
        // its stretch (Godot axes), as much of it as it has grown into
        float l = MathF.Sqrt(p.Lx * p.Lx + p.Ly * p.Ly + p.Lz * p.Lz), g = l > 1e-4f ? SmokeRules.StretchGrown(l, p.Lv, p.Age) / l : 0f;
        buf[o + 16] = p.Lx * g; buf[o + 17] = p.Ly * g; buf[o + 18] = -p.Lz * g; buf[o + 19] = 0f;
    }

    /// <summary>A parcel's quad reaches this many sizes from its centre (the shader's K), and within this many reaches of the eye a blob is drawn over the whole screen.</summary>
    public const float Reach = 2f, Inside = 1.2f;

    /// <summary>I76_SMOKE_STATS's line.</summary>
    public string Line() =>
        $"smoke field: {Live} parcels ({Old} old), smoke {Mass:0} m2 (gone {MassGone:0.0}), deepest {Deepest:0.00}, cover {Cover:0.0} screens, pressure {Pressure:0.00}, round the eye {Gathered}, merged {Merged}, faded {Faded}, expired {Expired}, lost {Lost}";
}
