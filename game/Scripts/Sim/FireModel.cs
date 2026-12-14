using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>The parts of a car that burn apart: each lights, and is fed, by itself (one sharp rise a compartment in the fire tests).</summary>
[Flags]
public enum FireZone { None = 0, Engine = 1, Cabin = 2, Rear = 4, Under = 8, All = 15 }

/// <summary>
/// The burning car's rules, with no engine so the tests reach them: the heat a zone releases, the apparent wind, the burn's
/// stages, a living car's hints of fire, the colour of a temperature.
/// </summary>
public static class FireRules
{
    /// <summary>A zone's peak heat release, kW (a late-1970s car peaks at 1.5 to 2 MW, the cabin's two window plumes the most of it).</summary>
    public static float PeakKw(FireZone z) => z switch { FireZone.Engine => 500f, FireZone.Cabin => 900f, FireZone.Rear => 300f, FireZone.Under => 300f, _ => 0f };

    public static readonly FireZone[] Zones = [FireZone.Engine, FireZone.Cabin, FireZone.Rear, FireZone.Under];

    /// <summary>The whole car's peak, kW.</summary>
    public const float CarPeakKw = 2000f;

    /// <summary>The heat of the zones alight at <paramref name="level"/> (0..1), kW.</summary>
    public static float HeatKw(FireZone zones, float level)
    {
        float q = 0f;
        foreach (var z in Zones) if ((zones & z) != 0) q += PeakKw(z);
        return q * Math.Clamp(level, 0f, 1f);
    }

    /// <summary>The air's motion as the burning car feels it: the wind less the car's own velocity (any one frame of axes).</summary>
    public static V3 Apparent(V3 wind, V3 carVelocity) => wind - carVelocity;

    /// <summary>The seconds the air about the flames takes to follow a change (the drag): a braking car's flames stand up over this.</summary>
    public const float DragSeconds = 0.25f;

    /// <summary>The felt wind a step later: relaxing toward <paramref name="target"/> over <see cref="DragSeconds"/>.</summary>
    public static V3 Relax(V3 now, V3 target, float dt, float seconds = DragSeconds) => now + (target - now) * (1f - MathF.Exp(-MathF.Max(dt, 0f) / seconds));

    /// <summary>The fire light's share of its full energy for a heat (the light a fire gives goes with its heat release).</summary>
    public static float Light(float kw) => Math.Clamp(kw / CarPeakKw, 0f, 1.5f);

    /// <summary>The smoke column's rise against the whole car's (a plume's rise goes with the fourth root of its buoyancy, so of its heat).</summary>
    public static float Rise(float kw) => MathF.Pow(Math.Clamp(kw / CarPeakKw, 0.02f, 2f), 0.25f);

    /// <summary>The flames' level through a wreck's burn (the fire model "volume"): full for <paramref name="burn"/> seconds, then down over <paramref name="fade"/> to a smoulder.</summary>
    public static float Stage(float age, float burn, float fade)
    {
        if (age <= burn) return 1f;
        float t = fade <= 0f ? 1f : Math.Clamp((age - burn) / fade, 0f, 1f);
        t = t * t * (3f - 2f * t);
        return 1f + (Smoulder - 1f) * t;
    }

    /// <summary>The smoulder's flame level: a few small licks inside the shell, the glow and the smoke going on.</summary>
    public const float Smoulder = 0.05f;

    /// <summary>The burn's stage by name (I76_FIRE_STAGE): the age it starts at.</summary>
    public static float? StageAge(string? word, float burn, float fade) => word?.Trim().ToLowerInvariant() switch
    {
        "burst" => 0f, "burn" => 3f, "fade" => burn, "smoulder" => burn + fade, _ => null,
    };

    /// <summary>The flames' length as the car goes up: taller by <paramref name="strength"/> x 0.7 at the kill, back to 1 within a couple of seconds.</summary>
    public static float Burst(float age, float strength) => 1f + 0.7f * MathF.Max(strength, 0f) * MathF.Exp(-MathF.Max(age, 0f) / 0.7f);

    /// <summary>The seconds a new fire's flames take to climb to their height, once they start.</summary>
    public const float GrowSeconds = 5.5f;
    /// <summary>How long after it is lit a fire's flames start to climb, s: a car going up is its explosion first, its fire after.</summary>
    public const float GrowDelay = 1.5f;

    /// <summary>
    /// The share of its height a fire lit <paramref name="age"/> seconds ago has grown to: none through <see cref="GrowDelay"/>,
    /// then easing up to all of it over <see cref="GrowSeconds"/> (a fire that stood whole in its first frame popped into being,
    /// and one that stood up with the explosion read as fixed to the car; it started 0.5 s in and took 3.5 s before that, and before that again climbed at 2.5 m/s after 0.7 s, whole in some
    /// two seconds).
    /// </summary>
    public static float Grown(float age)
    {
        float t = Math.Clamp((age - GrowDelay) / GrowSeconds, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// A living car's hint of fire at a damaged part (0: none; else the small flame's size against the lever's): a destroyed
    /// engine, a burst tyre or a dead weapon gives one at its place. Nothing else does.
    /// </summary>
    public static float Hint(SmokeSources.Kind kind, float amount) => kind switch
    {
        SmokeSources.Kind.Oil => amount >= 0.999f ? 1f : 0f,
        SmokeSources.Kind.Tyre => 0.8f,
        SmokeSources.Kind.Weapon => amount >= 0.999f ? 0.7f : 0f,
        _ => 0f,
    };

    // ---- where a living car's hint of fire comes out: just inside a gap or under an edge, so the body hides its root and only a
    // little of it shows round the edge, changing; the car's frame, Godot axes, ahead -z ----

    /// <summary>A hint's source: where (just inside the gap), its foot's half extents, and the way it curls out round the edge (metres sideways per metre risen).</summary>
    public readonly record struct HintSpot(V3 At, V3 Half, V3 Curl);

    /// <summary>A hint's whole width at size 1, m: three of round six's single licks.</summary>
    public const float HintWidth = 0.27f;

    /// <summary>A hint's foot's half length for its size <paramref name="h"/> and the width lever <paramref name="width"/> (fire_hint_width).</summary>
    public static float HintHalf(float h, float width) => 0.5f * HintWidth * MathF.Max(h, 0f) * MathF.Max(width, 0f);

    /// <summary>
    /// A destroyed engine's: out of the hood's front edge (the hood and grille seam), in the middle: its source just behind the edge
    /// and under the hood's top there (<paramref name="frontTopY"/>, <paramref name="frontZ"/> the body's front), curling forward
    /// over the edge.
    /// </summary>
    public static HintSpot EngineHint(float x, float frontTopY, float frontZ, float half) =>
        new(new V3(x, frontTopY - 0.03f, frontZ + 0.05f), new V3(half, 0.01f, 0.025f), new V3(0f, 0f, -0.7f));

    /// <summary>
    /// A burst tyre's: out of the wheel well behind it, from its lower inner lip: the source just behind the tyre (its drawn bounds
    /// <paramref name="min"/>..<paramref name="max"/>, on the car's <paramref name="side"/>), a little inside its outer face and
    /// below its hub, curling out and back round the tyre's rear.
    /// </summary>
    public static HintSpot TyreHint(V3 min, V3 max, float side, float half)
    {
        float s = side >= 0f ? 1f : -1f, face = s > 0f ? max.X : min.X;
        float w = MathF.Min(half, 0.45f * (max.X - min.X));
        return new HintSpot(new V3(face - s * (w + 0.02f), min.Y + 0.3f * (max.Y - min.Y), max.Z + 0.02f), new V3(w, 0.01f, 0.025f), new V3(0.5f * s, 0f, 0.35f));
    }

    /// <summary>
    /// A dead weapon's: out of the seam where its body meets its mount, at its rear: the source just inside its rear lower edge
    /// (its drawn bounds), across its width, curling back and up out of the seam.
    /// </summary>
    public static HintSpot WeaponHint(V3 min, V3 max, float half)
    {
        float w = MathF.Min(half, 0.45f * (max.X - min.X));
        return new HintSpot(new V3((min.X + max.X) * 0.5f, min.Y + 0.03f, max.Z - 0.015f), new V3(w, 0.01f, 0.025f), new V3(0f, 0f, 0.9f));
    }

    /// <summary>How many small flames the Compatibility renderer's tongues keep alight along a hint's foot: one every 3.5 cm, 4 to 16.</summary>
    public static int HintFlames(V3 half) => Math.Clamp((int)MathF.Round(2f * MathF.Max(half.X, half.Z) / 0.035f), 4, 16);

    /// <summary>A hint's flames' height against the wreck's tongue of the same width: squat, a low line rather than teardrops (the Compatibility renderer's tongues).</summary>
    public const float HintSquat = 0.7f;

    /// <summary>How far a hint's tongue leans for each m/s of the air it feels, per metre of its height (fire_hint.gdshader's LEAN): about 35 degrees at highway speed.</summary>
    public const float HintLean = 0.12f;

    /// <summary>A hint's flame height at full strength, m, for its size <paramref name="h"/> (FireRules.Hint times fire_hint): a wisp, half its width.</summary>
    public static float HintHeight(float h) => 0.5f * HintWidth * h;

    /// <summary>The air the flames feel above the part, m/s, for an apparent wind of <paramref name="speed"/>: a fast air is slowed near the body (the volume's).</summary>
    public static float Felt(float speed) => speed * (7f / (7f + speed));

    /// <summary>
    /// The box a hint is marched in (fire_hint.gdshader): its half size about the node, and how far above the flame's foot the node
    /// stands. Its foot <paramref name="foot"/> (half extents along the part) with a margin, as far again as the flame leans in
    /// <paramref name="felt"/> m/s of air and as far as it curls out (<paramref name="curl"/>), and up to 2.2 of its <paramref name="height"/> (its tallest tongues and their soot).
    /// </summary>
    public static (V3 Half, float Lift) HintBox(V3 foot, float height, float felt, V3 curl = default)
    {
        float top = 2.2f * height, lean = felt * HintLean * top;
        var half = new V3(foot.X + 0.05f + lean + MathF.Abs(curl.X) * top, 0.5f * top + 0.03f, foot.Z + 0.05f + lean + MathF.Abs(curl.Z) * top);
        return (half, half.Y - 0.02f);
    }

    private static readonly (float T, V3 C)[] Ramp =
    [
        (0f, new V3(0f, 0f, 0f)), (0.16f, new V3(0.28f, 0.015f, 0f)), (0.36f, new V3(0.85f, 0.11f, 0.01f)), (0.58f, new V3(1.25f, 0.42f, 0.05f)),
        (0.8f, new V3(1.6f, 0.95f, 0.24f)), (1f, new V3(1.9f, 1.5f, 0.75f)),
    ];

    /// <summary>A flame's colour (linear, over 1 in the core) for a temperature 0..1: black, deep red, orange, yellow, a pale yellow-white.</summary>
    public static V3 Blackbody(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        for (int i = 1; i < Ramp.Length; i++)
            if (t <= Ramp[i].T) return V3.Lerp(Ramp[i - 1].C, Ramp[i].C, (t - Ramp[i - 1].T) / (Ramp[i].T - Ramp[i - 1].T));
        return Ramp[^1].C;
    }
}

/// <summary>The burning hull's mask for its shader, with no engine.</summary>
public static class FireSurface
{
    /// <summary>
    /// The burn mask's two numbers for the hull shader (object.gdshaderinc's <c>wreck</c> z and w): the level, and the zones'
    /// bits with the body's half length (m, under 8) in the fraction, so the shader places the zones along the car.
    /// </summary>
    /// <paramref name="open"/> (bit 16): the hull's window texels are cut out and its inside drawn burning (the fire model "volume").
    /// <paramref name="bare"/> (bit 32): no flames painted on the hull (the volume's fire is the flames).
    public static (float Level, float Packed) Mask(FireZone zones, float level, float halfLength, bool open = false, bool bare = false) =>
        (Math.Clamp(level, 0f, 1f), (int)(zones & FireZone.All) + (open ? 16 : 0) + (bare ? 32 : 0) + Math.Clamp(halfLength, 0.5f, 7.9f) / 8f);
}

/// <summary>
/// The fire's staging for captures (docs/dev-hooks.md). I76_FIRE_IGNITE="car[:zones][:wreck][@seconds];...": that car set alight
/// that many seconds into the mission (2 with none): 0 the player's, N the N-th nearest other car then; zones: letters of e
/// (engine), c (cabin), r (rear), u (under), or all (the default); wreck: drawn as its burnt wreck too (the car lives on in
/// the simulation). A living car's fire does not burn down. I76_FIRE_HOLD=L: every fire's flames held at L (0..1), no burn-down.
/// Drawing only: nothing here reaches the simulation.
/// </summary>
public readonly record struct FireStage(int Car, FireZone Zones, bool Wreck, float Seconds)
{
    public static List<FireStage> Parse(string? text)
    {
        var list = new List<FireStage>();
        foreach (var part in (text ?? "").Split([';', '~', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string spec = part;
            float at = 2f;
            int a = spec.IndexOf('@');
            if (a >= 0)
            {
                if (!float.TryParse(spec[(a + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out at)) continue;
                spec = spec[..a];
            }
            var f = spec.Split(':', StringSplitOptions.TrimEntries);
            if (!int.TryParse(f[0], out int car) || car < 0) continue;
            var zones = FireZone.All;
            bool wreck = false;
            foreach (var w in f.Skip(1))
            {
                string word = w.ToLowerInvariant();
                if (word == "wreck") wreck = true;
                else if (word is "all" or "") zones = FireZone.All;
                else
                {
                    var z = FireZone.None;
                    foreach (char c in word) z |= c switch { 'e' => FireZone.Engine, 'c' => FireZone.Cabin, 'r' => FireZone.Rear, 'u' => FireZone.Under, _ => FireZone.None };
                    if (z != FireZone.None) zones = z;
                }
            }
            list.Add(new FireStage(car, zones, wreck, MathF.Max(at, 0f)));
        }
        return list;
    }

    /// <summary>I76_FIRE_HOLD: the held flame level, or null.</summary>
    public static float? Hold(string? text) =>
        float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : null;
}
