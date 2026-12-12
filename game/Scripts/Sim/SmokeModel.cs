using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// The rebuilt smoke's numbers by name (SmokeRules and SmokeDial name them): the Developer panel's Smoke levers set them live
/// (<see cref="SetDial"/>), and I76_SMOKE_TUNE="name=value,name=value" sets them for a run, over the levers.
/// </summary>
public static class SmokeTune
{
    private static readonly Dictionary<string, float> Env = Read(System.Environment.GetEnvironmentVariable("I76_SMOKE_TUNE"));
    // (the levers' defaults until the settings are applied: a lever's default is SmokeDial's, never a rule's own fallback)
    private static Dictionary<string, float> _dial = Defaults();

    private static Dictionary<string, float> Defaults()
    {
        var d = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in SmokeDial.Levers) d[l.Tune] = l.Default;
        return d;
    }

    public static Dictionary<string, float> Read(string? text)
    {
        var d = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (text ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && float.TryParse(part[(eq + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) d[part[..eq].Trim()] = v;
        }
        return d;
    }

    /// <summary>A number: the run's hook, else the lever's, else <paramref name="fallback"/>.</summary>
    public static float Get(string name, float fallback) => Env.TryGetValue(name, out float v) ? v : _dial.TryGetValue(name, out v) ? v : fallback;

    /// <summary>The levers' values (by tune name; those left out are at their default, SmokeDial's): in force at once (SmokeRules.Load).</summary>
    public static void SetDial(IEnumerable<KeyValuePair<string, float>> values)
    {
        var d = Defaults();
        foreach (var (k, v) in values) d[k] = v;
        _dial = d;
        Version++;
        SmokeRules.Load();
    }

    /// <summary>Counts the changes of the levers (the drawing re-reads its own numbers when it moves).</summary>
    public static int Version { get; private set; }
}

/// <summary>
/// One source's smoke as the field takes it: a parcel's smoke (<see cref="Mass"/>: its extinction cross-section, m2; soot gives 8.7 m2
/// a gram), its first size (the gaussian's scale s in exp(-r2/s2), metres) and the size its own burst adds in its first second, how far
/// it rises before it levels off and how fast it starts, its single-scattering albedo fresh and aged, how sooty it is (soot puts out
/// blue more than red), its tint, the seconds its billowing detail lasts and the age its old form (the blob) takes over; how long it
/// lasts (<see cref="Life"/>: a share of the smoke's life, SmokeRules.LifeSeconds; or <see cref="Seconds"/>, its own, for steam and
/// wisps that are gone in moments) and how fast it spreads against the common rate (<see cref="Spread"/>).
/// </summary>
public readonly record struct SmokeSource(
    float Mass, float Size, float Burst, float Rise, float RiseSpeed, float Albedo, float AlbedoAged, float Soot, V3 Tint, V3 TintAged, float Detail, float Hand,
    float Life = 1f, float Seconds = 0f, float Spread = 1f);

/// <summary>
/// The rebuilt smoke's rules, with no engine so the tests reach them. Smoke is conserved through its life: a parcel's
/// optical depth falls because it grows (<see cref="PeakTau"/> is its mass over its area), and only over the last of its life does
/// it thin away (<see cref="LifeShown"/>; the life is a lever, five minutes). It rises ever more
/// slowly to its level-off height (<see cref="Rise"/>), widening as it climbs (<see cref="Entrain"/>), then all but stops growing
/// upward (<see cref="Flat"/>) while its width goes on in the still air's slow turbulence, s(t) = s0 + k t^p (<see cref="SpreadRate"/>),
/// so old smoke is a flat layer seen edge-on from a car. A parcel goes when its centre's optical depth is under
/// <see cref="Floor"/>, and then into a neighbour if one is near (<see cref="Merge"/>: the masses add, the centre the mass-weighted
/// one, the variances combined). The numbers are SmokeTune's: the Developer panel's levers, or I76_SMOKE_TUNE.
/// </summary>
public static class SmokeRules
{
    /// <summary>The spread law's exponent (1: steady, 1.5: Richardson's) and its rate k (m / s^p): s(180 s) is s0 + 0.01 * 660 = 7 m.</summary>
    public static float SpreadP, SpreadK;
    /// <summary>A levelled parcel's vertical share of its sideways growth (stable air all but stops the mixing upward).</summary>
    public static float Flat;
    /// <summary>The seconds a parcel that hardly rises (a trail's, a gun's) still grows the same every way before it flattens.</summary>
    public static float RoundSeconds;
    /// <summary>A rising parcel's widening per metre climbed (a plume's radius is 0.12 to 0.19 of its height).</summary>
    public static float Entrain;
    /// <summary>The seconds a parcel's own burst (a muzzle's jet, an exhaust's, a blast's) takes to spend itself.</summary>
    public const float BurstSeconds = 0.5f;
    /// <summary>A parcel whose centre's optical depth (seen edge-on) is under this is folded into a neighbour, or dropped with none near.</summary>
    public static float Floor;
    /// <summary>Parcels merge when their centres are nearer than this in units of their combined size squared (0.1: a third of the combined scale).</summary>
    public static float MergeNear;
    /// <summary>The most old parcels (the cost's cap): over it, and over <see cref="CoverBudget"/> screens of them, the merging widens.</summary>
    public static int OldCap;
    public static float CoverBudget;
    /// <summary>The air's drift (m/s, game axes x and z): still by default; the wind lever blows it the way the plants sway (drift_x, drift_z add to it), and each parcel's own slow wander.</summary>
    public static float DriftX, DriftZ, Wander;
    /// <summary>
    /// Smoke that reaches its level-off height flows outward there (a plume's cap): each parcel's own way at up to this share of its
    /// rise a second (0.07 of 20 m: 1.4 m/s), dying away over <see cref="OutSeconds"/>.
    /// </summary>
    public static float OutShare, OutSeconds;
    /// <summary>The seconds over which smoke's albedo and tint age (soot browns as it thins).</summary>
    public static float AgeSeconds;
    /// <summary>How long smoke lasts, seconds (the minutes lever; 5 minutes): a source's Life is a share of it.</summary>
    public static float LifeSeconds;
    /// <summary>
    /// Smoke stays by its source: a parcel that has spread to this width (its gaussian's scale sideways, m) is gone, thinning away
    /// from <see cref="ReachFrom"/> of it (the reach lever, 14 m). Without it every fire's smoke, merged and spread for its whole
    /// life, lay over the whole field as a thin pall that dulled the picture everywhere (measured: one wreck's took 8 % off the
    /// sky 30 m away after four minutes).
    /// </summary>
    public static float Reach;
    public const float ReachFrom = 0.5f;
    /// <summary>The share of a parcel's smoke drawn at the sideways size <paramref name="sh"/>: all of it up to <see cref="ReachFrom"/> of <see cref="Reach"/>, none from <see cref="Reach"/>.</summary>
    public static float ReachShown(float sh) { float reach = ReachHeld > 0f ? ReachHeld : Reach; return 1f - Smooth(ReachFrom * reach, reach, sh); }
    /// <summary>A reach held for the calling thread (0: none), over the lever's: the tests of the rules under it run beside tests that move the levers.</summary>
    [ThreadStatic] public static float ReachHeld;
    /// <summary>The composite's cap on the stacked opacity of all the smoke at a pixel: for young, tight smoke and for old, expanded smoke.</summary>
    public static float CapYoung, CapOld;
    /// <summary>A parcel no wider than <see cref="TightLo"/> (its gaussian's scale, m) is tight; from <see cref="TightHi"/> it has expanded.</summary>
    public static float TightLo, TightHi;
    /// <summary>Soot's darkness (1 as the sources say; 2 halves a sooty smoke's albedo), its browning of what is behind, and the drawing's levers: the sun's and sky's light on the smoke, its self-shadow, the old smoke's wisps and the young smoke's billows.</summary>
    public static float SootDark, Brown, Light, Shadow, Wisps, Billow;
    /// <summary>The old blobs the eye is in or by are drawn as one pale and one dark blob (SmokeField.Fill): the cockpit's cost inside a battle's smoke. `enclose=0` (I76_SMOKE_TUNE) draws each.</summary>
    public static bool Enclose;
    private static float MassK, RiseK;
    private static readonly V3 White = V3.One;

    public static SmokeSource Wreck, DamageWhite, DamageGrey, DamageBlack, Trail, SootTrail, Blast;
    /// <summary>A fire's column is one parcel for this many of the legacy smoke's puffs (35 a second), each with their smoke: few enough to show as billows.</summary>
    public static int WreckShare;
    /// <summary>A scenery wreck that burns for the whole mission gives this share of a killed car's smoke (0.5): it never stops, so in still air its pall is all of the smoke's life deep.</summary>
    public static float Smoker;
    private static float GunMass, GunSpread, GunLife;

    static SmokeRules() => Load();

    /// <summary>The rules' numbers from SmokeTune (at the start, and whenever a lever moves).</summary>
    public static void Load()
    {
        static float T(string name, float fallback) => SmokeTune.Get(name, fallback);
        SpreadP = 1.25f; SpreadK = 0.05f;
        Flat = 0.03f; RoundSeconds = 12f; Entrain = 0.14f;
        Floor = 0.02f; MergeNear = 0.1f;
        OldCap = 400; CoverBudget = 5f;
        float wind = 0.25f;
        var dir = I76.Formats.Vegetation.Wind.Direction;
        DriftX = dir.X * wind; DriftZ = dir.Y * wind; Wander = 0.12f;
        OutShare = 0.07f; OutSeconds = 25f;
        AgeSeconds = 35f;
        LifeSeconds = MathF.Max(T("minutes", 5f), 0.1f) * 60f;
        Reach = MathF.Max(T("reach", 14f), 1f);
        CapYoung = 0.9f; CapOld = 0.6f;
        TightHi = 5f; TightLo = 0.3f * TightHi;
        SootDark = T("soot", 0.75f); Brown = 1f; Light = 0.5f; Shadow = 1f; Wisps = 0.75f; Billow = 1f;
        Enclose = true;
        MassK = T("mass", 0.5f); RiseK = 1.5f;
        // A burning wreck's (a dead car's, a scenery wreck's): black soot, the legacy smoke's 35 puffs a second at its height: 25 m2/s, a
        // column of depth 4 or so at the fire; it levels off some 15 m up (each parcel between 7 and 20 m). Aged, it stays dark and
        // browns (albedo 0.22 to 0.3, its tint toward umber; it aged to a mid-grey 0.42 in the first films, which read too light).
        Wreck = new(2.1f * MassK, 0.45f, 0.35f, 15f * RiseK, 3f, 0.05f, 0.24f, 1f, White, new V3(1f, 0.84f, 0.66f), 6f, 7f);
        WreckShare = 6;
        Smoker = 1.5f;
        // A damaged car's smoke at the three bands of its gauge (white: oil and steam; grey; black), when the component smoke is off
        DamageWhite = new(0.05f * MassK, 0.3f, 0.5f, 2.5f * RiseK, 1.2f, 0.9f, 0.9f, 0f, new V3(0.95f, 0.97f, 1f), White, 3.5f, 4f, Life: 0.5f);
        DamageGrey = new(0.08f * MassK, 0.3f, 0.55f, 4f * RiseK, 1.6f, 0.65f, 0.7f, 0.3f, White, White, 4f, 4.5f, Life: 0.6f);
        DamageBlack = new(0.12f * MassK, 0.32f, 0.6f, 6f * RiseK, 2f, 0.38f, 0.42f, 0.8f, White, new V3(1f, 0.9f, 0.76f), 4.5f, 5f, Life: 0.8f);
        // A rocket's exhaust, per metre of trail (the trail's parcels share it by their spacing): brilliant white, it hangs where it was laid
        // (half as wide as it was through its life: its first size, its burst, its spread and its climb (which widens it) each halved; and 0.3 of the smoke a
        // metre, so its optical depth across, smoke over width, is 0.6 of what it was)
        Trail = new(0.1125f * MassK, TrailSize, 0.225f, 0.6f * RiseK, 0.2f, 0.97f, 0.97f, 0f, White, White, 1.6f, 2.5f, Life: 0.6f, Spread: 0.5f);
        // The Ball O'Flame's sooty tail, per metre
        SootTrail = new(0.135f * MassK, TrailSize, 0.225f, 2f * RiseK, 0.6f, 0.4f, 0.45f, 0.7f, White, new V3(1f, 0.9f, 0.76f), 1.6f, 2.5f, Life: 0.6f, Spread: 0.5f);
        // An explosion's smoke for a blast of unit size (its mass by the size squared): dark for seconds, then grey-brown dust
        Blast = new(MassK, 0.25f, 0.1f, 7f * RiseK, 2.5f, 0.3f, 0.36f, 0.8f, White, new V3(1f, 0.87f, 0.69f), 3f, 4f);
        GunMass = 0.2f * MassK; GunSpread = 3f; GunLife = 0.25f;
    }

    /// <summary>
    /// An explosion's smoke as the field takes it over from the blast's own smoke sprites (the dark balls that roll up from a car's
    /// death): for a blast of <paramref name="size"/> whose smoke is <paramref name="dark"/> (0 white .. 1 black). A sprite's worth
    /// of smoke at the sprite's own size (its mass by the size squared, 1 m2 a unit before the amount levers, a quarter of the sprite across: about the depth the
    /// sprite showed), as dark as the sprite and staying so (a dark blast's ages a little lighter and browner, as a wreck's; it no
    /// longer pales to dust: the ground's dust is its own cloud, SmokeDust). It lasts the smoke's whole life and rises as a
    /// fire's does, the bigger the blast the higher and faster: a car's death (size 6) to some 14 m at 4 m/s, a little faster than
    /// its wreck's own smoke (3 m/s), which it joins.
    /// </summary>
    public static SmokeSource BlastOf(float size, float dark)
    {
        dark = Math.Clamp(dark, 0f, 1f);
        float albedo = 0.9f - 0.8f * dark;
        return Blast with
        {
            Rise = Math.Clamp(2.4f * size, 7f, 18f) * RiseK, RiseSpeed = 2.5f + 0.25f * size,
            Albedo = albedo, AlbedoAged = MathF.Min(albedo + 0.06f, 0.95f), Soot = dark,
            TintAged = V3.Lerp(White, new V3(1f, 0.84f, 0.66f), dark),
        };
    }

    /// <summary>A trail parcel's first size (the gaussian's scale, m) for a trail of scale 1.</summary>
    public const float TrailSize = 0.125f;

    /// <summary>
    /// A gun's puff from its legacy numbers (GunSmoke.Puff: sizes as a quad's width, a density): light grey-white, thin, hardly rising.
    /// It holds about a third of the smoke the first films gave it, spreads three times as fast as other smoke and lasts a quarter
    /// as long (in those films a parked car's long burst veiled the driver's view for minutes; now it leaves a light haze).
    /// </summary>
    public static SmokeSource Gun(float start, float final, float dens)
    {
        float size = MathF.Max(start * 0.4f, 0.08f), end = final * 0.22f;
        return new(dens * MathF.PI * end * end * GunMass, size, MathF.Max(end - size, 0f), 0.6f * RiseK, 0.3f, 0.85f, 0.85f, 0f, new V3(0.97f, 0.97f, 1f), new V3(0.97f, 0.97f, 1f), 1.2f, 1.5f,
            Life: GunLife, Spread: GunSpread);
    }

    // ---- the opacity cap (the composite; smoke_layer.gdshader has the same) ----

    /// <summary>How tight a parcel of sideways size <paramref name="sh"/> is: 1 up to <see cref="TightLo"/>, 0 from <see cref="TightHi"/> (it has expanded).</summary>
    public static float Tight(float sh) => 1f - Smooth(TightLo, TightHi, sh);

    /// <summary>
    /// The opacity the composite lays over the scene for a pixel whose smoke sums to the optical depth <paramref name="tau"/>, of which
    /// <paramref name="tight"/> is tight young smoke's: cap (1 - exp(-tau / cap)), the cap <paramref name="capYoung"/> where all of it
    /// is tight and <paramref name="capOld"/> where none is, between by the tight share. Thin smoke is as it was (the slope at 0 is
    /// 1); no depth of smoke, in any view or from inside a cloud, is drawn more opaque than the cap.
    /// </summary>
    public static float Capped(float tau, float tight, float capYoung, float capOld)
    {
        tau = MathF.Max(tau, 0f);
        float share = tau > 1e-6f ? Math.Clamp(tight / tau, 0f, 1f) : 0f;
        float cap = MathF.Max(capOld + (capYoung - capOld) * share, 1e-3f);
        return cap * (1f - MathF.Exp(-tau / cap));
    }

    /// <summary>The most of the scene's light the soot pass puts out under the smoke (-ln 0.75: it keeps three quarters), so the cap holds for the two passes together.</summary>
    public const float SootMost = 0.2877f;

    /// <summary>
    /// The whole opacity the two composite passes lay over the scene in the channel soot puts out most (blue): the soot pass keeps
    /// exp(-min(soot depth x <paramref name="sootExtra"/>, <see cref="SootMost"/>)) of the scene, and the smoke over it is capped
    /// lower by as much, so the two together stay at or under <see cref="Capped"/>'s cap (smoke_layer.gdshader, smoke_layer_soot.gdshader).
    /// </summary>
    public static float Composite(float tau, float tight, float soot, float sootExtra, float capYoung, float capOld)
    {
        tau = MathF.Max(tau, 0f);
        float keep = MathF.Exp(-MathF.Min(MathF.Max(soot, 0f) * sootExtra, SootMost));
        float share = tau > 1e-6f ? Math.Clamp(tight / tau, 0f, 1f) : 0f;
        float c = 1f - (1f - (capOld + (capYoung - capOld) * share)) / keep;
        float a = c > 0.001f ? c * (1f - MathF.Exp(-tau / c)) : 0f;
        return 1f - keep * (1f - a);
    }

    private static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / MathF.Max(b - a, 1e-6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    // ---- a parcel's life ----

    /// <summary>The share of a parcel's smoke drawn at <paramref name="age"/> of a life of <paramref name="life"/> seconds: all of it for the first seven tenths, then thinning away to none at its end.</summary>
    public static float LifeShown(float age, float life) => 1f - Smooth(LifeFadeFrom * life, life, age);
    public const float LifeFadeFrom = 0.7f;

    // ---- a trail's parcels ----

    /// <summary>
    /// A trail's parcels sit this many of their own (small) sizes apart, each born stretched along the trail to cover its stretch of
    /// it (<see cref="Stretch"/>): three, so a third of the parcels of a trail of round ones, none of them a bead.
    /// </summary>
    public const float TrailGap = 3f;

    /// <summary>The seconds a stretched parcel takes to relax toward round (its stretch's time constant).</summary>
    public const float StretchSeconds = 1.2f;
    /// <summary>A stretched parcel's size along its motion, as a share of the distance to the next parcel: 0.6, at which two neighbours' gaussians sum level between their centres.</summary>
    public const float StretchShare = 0.6f;

    /// <summary>
    /// The stretch a parcel is born with when its source moved <paramref name="gap"/> metres between it and the next parcel: the
    /// size it needs along that motion (<see cref="StretchShare"/> of the gap) beyond its own <paramref name="size"/> across, as the
    /// extra gaussian scale along the motion (the two add in squares); 0 for a source that hardly moved. The parcel holds the same
    /// smoke: it is longer and thinner, not more.
    /// </summary>
    public static float Stretch(float gap, float size) => MathF.Sqrt(MathF.Max(StretchShare * StretchShare * gap * gap - size * size, 0f));

    /// <summary>
    /// How far behind its source a stretched parcel's centre is laid, metres: one and a half of its size along the motion, so that
    /// next to none of it (under a fifteenth) lies ahead of where the source was: a stream starts at its source, not ahead of it.
    /// </summary>
    public static float StretchBack(float size, float stretch) => stretch > 0f ? 1.5f * Along(size, stretch) : 0f;

    /// <summary>
    /// A stretched parcel left by a source that moves on at <paramref name="speed"/> m/s grows into its stretch as the source
    /// leaves it: at <paramref name="age"/> its stretch is no more than half the distance the source has gone since, so its
    /// far end (two sizes out) never passes the source, and the stream starts at the source itself. The share of
    /// <paramref name="stretch"/> shown.
    /// </summary>
    public static float StretchGrown(float stretch, float speed, float age) => speed <= 0f ? stretch : MathF.Min(stretch, 0.5f * speed * MathF.Max(age, 0f));

    /// <summary>A parcel's size along its stretch: its own size and its stretch, added in squares.</summary>
    public static float Along(float size, float stretch) => MathF.Sqrt(size * size + stretch * stretch);
    /// <summary>The most parcels a trail lays in a frame; a longer step is laid with wider parcels, not gaps.</summary>
    public const int TrailMost = 200;

    /// <summary>
    /// A trail's parcels for a step of <paramref name="len"/> metres with <paramref name="carry"/> metres already flown since the last
    /// parcel: how many, how far apart, and by what their size (and their spacing with it) is widened so they overlap whatever the
    /// rocket's speed, the frame's length or the pool's load (<paramref name="load"/> 0..1: a full pool lays fewer, wider parcels).
    /// The i-th (from 1) lies i * Spacing - (the carry before) along the step; <paramref name="carry"/> is left as the rest. Each
    /// parcel holds Spacing metres of the trail's smoke.
    /// </summary>
    public static (int Count, float Spacing, float Widen) TrailLay(float len, ref float carry, float size, float load)
    {
        float widen = 1f + 3f * MathF.Max(0f, load - 0.45f);
        float spacing = TrailGap * size * widen;
        float total = carry + MathF.Max(len, 0f);
        if (total / spacing > TrailMost) { float k = total / spacing / TrailMost; widen *= k; spacing *= k; }
        int n = (int)(total / spacing);
        carry = total - n * spacing;
        return (n, spacing, widen);
    }

    /// <summary>The outflow's speed factor at an age for a parcel with <paramref name="left"/> of its <paramref name="rise"/> still to climb.</summary>
    public static float Outflow(float left, float rise, float age) => rise > 0.5f ? (1f - Math.Clamp(left / rise, 0f, 1f)) * MathF.Exp(-MathF.Max(age, 0f) / OutSeconds) : 0f;

    /// <summary>The seconds the old form takes over from the young one (the cross-fade from the sprite to the blob).</summary>
    public const float HandSeconds = 3f;

    /// <summary>A source of the old interface's darkness (0 white .. 1 black; the source table's rule: albedo = 0.97 - 0.77 dark).</summary>
    public static float AlbedoOf(float dark) => 0.97f - 0.77f * Math.Clamp(dark, 0f, 1f);

    /// <summary>A parcel's optical depth through its centre seen edge-on (along a level line): its smoke over its side-on area.</summary>
    public static float PeakTau(float mass, float sh, float sv) => mass / (MathF.PI * MathF.Max(sh * sv, 1e-6f));

    /// <summary>The same seen from above or below.</summary>
    public static float TopTau(float mass, float sh) => mass / (MathF.PI * MathF.Max(sh * sh, 1e-6f));

    /// <summary>
    /// The climb over <paramref name="dt"/> of a parcel with <paramref name="remaining"/> metres left to its level-off height: the
    /// speed falls with what is left (time constant <paramref name="tau"/>), so it never passes the height. Takes the climb off what is left.
    /// </summary>
    public static float Rise(ref float remaining, float tau, float dt)
    {
        float dy = remaining * (1f - MathF.Exp(-dt / MathF.Max(tau, 0.05f)));
        remaining -= dy;
        return dy;
    }

    /// <summary>The spread law's size after <paramref name="t"/> seconds from <paramref name="s0"/>: s0 + k t^p.</summary>
    public static float Spread(float s0, float t, float k, float p) => s0 + k * MathF.Pow(MathF.Max(t, 0f), p);

    /// <summary>Its growth rate at age <paramref name="t"/> (m/s): k p t^(p-1).</summary>
    public static float SpreadRate(float t, float k, float p) => k * p * MathF.Pow(MathF.Max(t, 1e-3f), p - 1f);

    /// <summary>The upward share of a parcel's sideways spread: all of it while it still climbs or is young and round, <see cref="Flat"/> once levelled.</summary>
    public static float UpShare(float remaining, float rise, float age)
    {
        float climbing = rise > 0.5f ? Math.Clamp(remaining / (0.25f * rise), 0f, 1f) : 0f;
        float round = MathF.Exp(-MathF.Max(age, 0f) / RoundSeconds);
        return Flat + (1f - Flat) * MathF.Max(climbing, round);
    }

    /// <summary>A value aged from <paramref name="fresh"/> toward <paramref name="aged"/> over <see cref="AgeSeconds"/>.</summary>
    public static float Aged(float fresh, float aged, float age) => aged + (fresh - aged) * MathF.Exp(-MathF.Max(age, 0f) / AgeSeconds);

    /// <summary>An albedo with the soot lever on it: a sooty smoke (<paramref name="soot"/> 0..1) darker as <see cref="SootDark"/> goes over 1 (2 halves it), lighter under.</summary>
    public static float Sooted(float albedo, float soot) => Math.Clamp(albedo * (1f - 0.5f * soot * (SootDark - 1f)), 0.02f, 0.999f);

    /// <summary>The young form's billowing detail at an age (1 at birth, 0 from <paramref name="detail"/> seconds).</summary>
    public static float Detail(float age, float detail)
    {
        float t = Math.Clamp(1f - age / MathF.Max(detail, 0.1f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>The old form's share at an age (0 until <paramref name="hand"/>, 1 from <see cref="HandSeconds"/> later): the cross-fade, the smoke the same in both.</summary>
    public static float Old(float age, float hand)
    {
        float t = Math.Clamp((age - hand) / HandSeconds, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// How near two parcels are for merging: their centres' distance squared over their combined size squared, the vertical measured
    /// against the vertical size (not under <paramref name="thin"/> of the width, so thin sheets one above the other still merge).
    /// </summary>
    public static float Nearness(in SmokeParcel a, in SmokeParcel b, float thin = 0.4f)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        float h2 = a.Sh * a.Sh + b.Sh * b.Sh;
        float va = MathF.Max(a.Sv, thin * a.Sh), vb = MathF.Max(b.Sv, thin * b.Sh);
        return (float)((dx * dx + dz * dz) / h2 + dy * dy / (va * va + vb * vb));
    }

    /// <summary>
    /// Two parcels as one: the masses add, the centre is the mass-weighted one, and the sizes are those of the pair's combined
    /// variance (each gaussian's own plus its centre's offset), so the one blob covers what the two did. Its other numbers (climb left,
    /// drift, albedo, tint) are the mass-weighted means, its age too but never under the heavier one's; the seed is the heavier one's.
    /// </summary>
    public static SmokeParcel Merge(in SmokeParcel a, in SmokeParcel b)
    {
        float m = a.Mass + b.Mass;
        if (m <= 0f) return a;
        float wa = a.Mass / m, wb = b.Mass / m;
        var r = a.Mass >= b.Mass ? a : b;
        r.Mass = m;
        r.X = a.X * wa + b.X * wb; r.Y = a.Y * wa + b.Y * wb; r.Z = a.Z * wa + b.Z * wb;
        float ax = (float)(a.X - r.X), ay = (float)(a.Y - r.Y), az = (float)(a.Z - r.Z), bx = (float)(b.X - r.X), by = (float)(b.Y - r.Y), bz = (float)(b.Z - r.Z);
        r.Sh = MathF.Sqrt(wa * (a.Sh * a.Sh + ax * ax + az * az) + wb * (b.Sh * b.Sh + bx * bx + bz * bz));
        r.Sv = MathF.Sqrt(wa * (a.Sv * a.Sv + 2f * ay * ay) + wb * (b.Sv * b.Sv + 2f * by * by));
        r.Vx = a.Vx * wa + b.Vx * wb; r.Vy = a.Vy * wa + b.Vy * wb; r.Vz = a.Vz * wa + b.Vz * wb;
        r.Wx = a.Wx * wa + b.Wx * wb; r.Wz = a.Wz * wa + b.Wz * wb; r.Ox = a.Ox * wa + b.Ox * wb; r.Oz = a.Oz * wa + b.Oz * wb;
        r.Age = MathF.Max(a.Age * wa + b.Age * wb, r.Age);   // the heavier one never grows younger (an old blob taking in fresh smoke stays old)
        r.Left = a.Left * wa + b.Left * wb; r.Rise = a.Rise * wa + b.Rise * wb; r.RiseTau = a.RiseTau * wa + b.RiseTau * wb;
        r.Burst = a.Burst * wa + b.Burst * wb;
        r.Albedo = a.Albedo * wa + b.Albedo * wb; r.AlbedoAged = a.AlbedoAged * wa + b.AlbedoAged * wb; r.Soot = a.Soot * wa + b.Soot * wb;
        r.Tint = a.Tint * wa + b.Tint * wb; r.TintAged = a.TintAged * wa + b.TintAged * wb;
        r.Detail = a.Detail * wa + b.Detail * wb; r.Hand = a.Hand * wa + b.Hand * wb;
        r.Life = a.Life * wa + b.Life * wb; r.Spread = a.Spread * wa + b.Spread * wb;
        r.Lx = a.Lx * wa + b.Lx * wb; r.Ly = a.Ly * wa + b.Ly * wb; r.Lz = a.Lz * wa + b.Lz * wb; r.Lv = 0f;
        return r;
    }
}

/// <summary>
/// The optical depth of a straight sight line through a gaussian blob of smoke, in closed form (the stage b2 shader's maths, here for
/// the tests): the blob's density is rho0 exp(-(x2 + z2) / sh2 - y2 / sv2) about its centre, its smoke M = rho0 pi^1.5 sh2 sv (an
/// extinction cross-section, m2). A whole line passing the centre at distance d sees M / (pi s2) exp(-d2 / s2) for a round blob; a
/// piece of the line (the eye or the scene inside the blob) the same by the error function.
/// </summary>
public static class SmokeGauss
{
    /// <summary>The error function as the shader has it (Winitzki's form: within 4e-4).</summary>
    public static float Erf(float x)
    {
        float x2 = x * x;
        const float a = 0.147f;
        return MathF.Sign(x) * MathF.Sqrt(1f - MathF.Exp(-x2 * (1.27324f + a * x2) / (1f + a * x2)));
    }

    /// <summary>The blob's peak density (1/m) for its smoke and sizes.</summary>
    public static float Rho0(float mass, float sh, float sv) => mass / (5.5683279f * sh * sh * sv);

    /// <summary>The density at <paramref name="p"/> (metres from the blob's centre, y up).</summary>
    public static float Density(float mass, float sh, float sv, V3 p) => Rho0(mass, sh, sv) * MathF.Exp(-(p.X * p.X + p.Z * p.Z) / (sh * sh) - p.Y * p.Y / (sv * sv));

    /// <summary>
    /// The optical depth of the sight line from <paramref name="eye"/> (metres from the blob's centre, y up) along the unit
    /// <paramref name="dir"/>, between the distances <paramref name="t0"/> and <paramref name="t1"/> along it.
    /// </summary>
    public static float Tau(float mass, float sh, float sv, V3 eye, V3 dir, float t0, float t1)
    {
        var (a, b, c) = Quadratic(sh, sv, eye, dir);
        float sa = MathF.Sqrt(a), ts = -b / a;
        float whole = Rho0(mass, sh, sv) * MathF.Exp(-(c - b * b / a)) * 1.7724539f / sa;
        return 0.5f * whole * (Erf(sa * (t1 - ts)) - Erf(sa * (t0 - ts)));
    }

    /// <summary>The whole line's optical depth (both ways without end).</summary>
    public static float Whole(float mass, float sh, float sv, V3 eye, V3 dir)
    {
        var (a, b, c) = Quadratic(sh, sv, eye, dir);
        return Rho0(mass, sh, sv) * MathF.Exp(-(c - b * b / a)) * 1.7724539f / MathF.Sqrt(a);
    }

    /// <summary>The exponent along the line, a t2 + 2 b t + c, of the blob's density there.</summary>
    private static (float A, float B, float C) Quadratic(float sh, float sv, V3 o, V3 d)
    {
        float e = sh * sh / (sv * sv) - 1f, h2 = sh * sh;
        return ((1f + d.Y * d.Y * e) / h2, (V3.Dot(o, d) + o.Y * d.Y * e) / h2, (V3.Dot(o, o) + o.Y * o.Y * e) / h2);
    }
}

/// <summary>
/// A parcel of the rebuilt smoke (SmokeField): where it is (game axes, metres), its leftover push and its own slow wander, its sizes
/// (the gaussian's scales sideways and upward), its smoke (m2), its age (under 0: not yet out), the climb left to its level-off height
/// of <see cref="Rise"/> and its time constant, the burst still to spend, its life (seconds) and its spread against the common rate, the stretch it was born with (a vector along its source's motion, its length the extra size along it; it relaxes), and its source's look.
/// </summary>
public struct SmokeParcel
{
    public bool Live;
    public double X, Y, Z;
    public float Vx, Vy, Vz, Wx, Wz, Ox, Oz, Sh, Sv, Mass, Age, Left, Rise, RiseTau, Burst, Albedo, AlbedoAged, Soot, Detail, Hand, Seed, FadeIn, Drag, Faint, Life, Spread, Lx, Ly, Lz, Lv;
    public V3 Tint, TintAged;
}
