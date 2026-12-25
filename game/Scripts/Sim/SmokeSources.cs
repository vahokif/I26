using I76.Sim.Damage;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// Component smoke (the modern look's rebuilt smoke; [port] smoke_parts, on by default; I76_SMOKE_SOURCES=0|1 for a run): a damaged
/// car smokes from what is damaged, at that part's place on the car, in that part's own colour and manner, and more the worse it is,
/// so the smoke says which part is hurt. Off, or under the legacy model, a damaged car smokes as before: by its health gauge, from
/// the engine bay, white through grey to black (DamageSmoke).
///
/// The set (docs/deviations.md has the table; the colours are deliberately further apart than the real smokes'):
/// engine: blue oil smoke from the engine bay, a wisp at a scratch and a column when it is half gone, turning black as it dies;
///   with white steam jetting at the nose once it is well damaged (the sim has no radiator: it follows the engine), gone in a second or two;
/// brakes: pale yellow wisps at the wheel hubs, the front pair most, while damaged brakes are hot or dragging;
/// tyre: black smoke, the blackest of all, hugging the ground at the outer face of the burst wheel, most while the car drags it along;
/// suspension: tan dust kicked low behind the rear wheels while the car moves on it;
/// weapon: thin dark grey-black curls (burning insulation and plastics) sputtering at a damaged weapon's mount, steady once it is destroyed;
/// chassis: rust-brown smoke rolling from the sill of a side whose chassis is damaged;
/// armour: none, however hard a side is hit;
/// skid ([port] smoke_skid_amount): smoke in the ground's colour at the rear tyres while the car lays skid marks, gone in seconds.
/// Rendering only: it reads the damage state and writes nothing; nothing reaches the simulation, the wire or the snapshot.
/// </summary>
public static class SmokeSources
{
    public enum Kind { Oil, Steam, Brake, Tyre, Suspension, Weapon, Chassis, Skid }

    /// <summary>
    /// One emitter of a car this frame: its kind, where (a wheel's damage slot, a weapon's number, a side 0 front 1 left 2 right 3
    /// rear; -1: the kind's one place), how bad (0..1), its smoke a second (m2) in parcels a second, and a parcel's look (its Mass 1:
    /// the caller gives each parcel Rate / Puffs).
    /// </summary>
    public readonly record struct Emitter(Kind Kind, int At, float Amount, float Rate, float Puffs, SmokeSource Look);

    private static readonly string? Hook = System.Environment.GetEnvironmentVariable("I76_SMOKE_SOURCES");
    private static bool Flag(string? hook, string tune, bool dflt) => hook is "0" or "1" ? hook == "1" : SmokeTune.Get(tune, dflt ? 1f : 0f) >= 0.5f;

    /// <summary>Component smoke is on (the hook, else the lever; on by default). It draws only under the rebuilt smoke.</summary>
    public static bool On => Flag(Hook, "parts", true);
    // ---- the looks ----
    private static readonly V3 White = V3.One;
    public static readonly V3 OilBlue = new(0.18f, 0.42f, 1f), BrakeYellow = new(1f, 0.85f, 0.25f), DustTan = new(0.9f, 0.62f, 0.32f),
        Rust = new(1f, 0.4f, 0.12f);


    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
    private static float Damage(float ratio) => Math.Clamp(1f - ratio, 0f, 1f);

    /// <summary>
    /// The engine's oil smoke at <paramref name="ratio"/> (hit points over maximum): none while it is whole; blue and thin at a scratch,
    /// a blue column as it worsens, the blue going to black soot (the oil and fuel alight) from two thirds gone, all black from 85 %.
    /// </summary>
    public static Emitter? Oil(float ratio)
    {
        float d = Damage(ratio);
        if (d <= 0f) return null;
        float black = Math.Clamp((d - 0.66f) / 0.19f, 0f, 1f);
        // (dying, it is dense: 10 m2/s in small parcels, so the column is black from the hood up; and it lasts a short share of the
        // smoke's life, or a car smoking for a minute veils the whole field at the spread the game now has)
        float rate = d < 0.66f ? Lerp(0.25f, 2.4f, d / 0.66f) : Lerp(2.4f, 10f, (d - 0.66f) / 0.34f);
        var look = new SmokeSource(1f, Lerp(0.2f, 0.26f, d), Lerp(0.2f, 0.3f, d), Lerp(2.5f, 6.5f, d), Lerp(1.2f, 2.2f, d),
            Lerp(0.88f, 0.2f, black), Lerp(0.88f, 0.26f, black), black * 0.9f, V3.Lerp(OilBlue, White, black), V3.Lerp(OilBlue, new V3(1f, 0.88f, 0.72f), black),
            Lerp(3f, 4.5f, d), Lerp(4f, 5f, d), Life: Lerp(0.1f, 0.15f, d));
        return new(Kind.Oil, -1, d, rate, Lerp(5f, 12f, d), look);
    }

    /// <summary>
    /// The steam at the engine's <paramref name="ratio"/>: the radiator is holed once the engine has lost a fifth, boils hardest from a
    /// third to three quarters gone, and has little left to boil as the engine dies. White, fast, gone in a second or two.
    /// </summary>
    public static Emitter? Steam(float ratio)
    {
        float d = Damage(ratio);
        if (d < 0.2f) return null;
        float a = d < 0.34f ? Lerp(0.2f, 1f, (d - 0.2f) / 0.14f) : d < 0.75f ? 1f : Lerp(1f, 0.3f, (d - 0.75f) / 0.25f);
        var look = new SmokeSource(1f, 0.16f, 0.5f, 1.8f, 3f, 0.99f, 0.99f, 0f, White, White, 1.6f, 99f, Seconds: 1.6f);
        return new(Kind.Steam, -1, a, 0.55f * a, 7f, look);
    }

    /// <summary>
    /// The brakes' heat, 0 cold .. 1 smoking: it rises with the energy the brakes take up (the car slowing by <paramref name="decel"/>
    /// m/s2 at <paramref name="speed"/> m/s; engine braking and drag, under 2 m/s2, do not count) and cools over a few seconds.
    /// </summary>
    public static float BrakeHeat(float heat, float decel, float speed, float dt)
    {
        float gain = decel > 2f ? (decel - 2f) * Math.Min(speed, 40f) / 150f : 0f;   // 8 m/s2 from 25 m/s: hot in a second
        return Math.Clamp(heat + (gain - heat / BrakeCool) * dt, 0f, 1f);
    }
    public const float BrakeCool = 4f;

    /// <summary>The brake wisps: only from damaged brakes; a little whenever the car moves (they drag), most while they are hot.</summary>
    public static Emitter? Brake(float ratio, float heat, float speed)
    {
        float d = Damage(ratio);
        float a = d * (0.25f * Math.Clamp(MathF.Abs(speed) / 5f, 0f, 1f) + 0.75f * Math.Clamp(heat, 0f, 1f));
        if (a <= 0.01f) return null;
        var look = new SmokeSource(1f, 0.12f, 0.3f, 0.9f, 1f, 0.9f, 0.9f, 0f, BrakeYellow, BrakeYellow, 2f, 99f, Seconds: 3f);
        return new(Kind.Brake, -1, a, 0.9f * a, 8f, look);
    }

    /// <summary>A burst tyre's smoke at its wheel: black (the blackest smoke there is: burning rubber), low; a quarter of it parked (the rubber smoulders on the rim), all of it from 10 m/s.</summary>
    public static Emitter? Tyre(bool blown, float speed, int slot)
    {
        if (!blown) return null;
        float a = 0.25f + 0.75f * Math.Clamp(MathF.Abs(speed) / 10f, 0f, 1f);
        var look = new SmokeSource(1f, 0.14f, 0.2f, 0.7f, 0.6f, 0.1f, 0.1f, 1f, White, White, 3f, 99f, Seconds: 12f);
        return new(Kind.Tyre, slot, a, 2.8f * a, 12f, look);
    }

    /// <summary>A damaged suspension's dust: tan, low behind the rear wheels, only while the car moves on it (it bottoms out and drags).</summary>
    public static Emitter? Suspension(float ratio, float speed)
    {
        float a = Damage(ratio) * Math.Clamp(MathF.Abs(speed) / 8f, 0f, 1f);
        if (a <= 0.01f) return null;
        var look = new SmokeSource(1f, 0.3f, 0.7f, 0.5f, 0.4f, 0.85f, 0.85f, 0f, DustTan, DustTan, 2.5f, 99f, Seconds: 9f);
        return new(Kind.Suspension, -1, a, 0.9f * a, 6f, look);
    }

    /// <summary>
    /// A damaged weapon's smoke at its mount: thin dark grey-black curls (insulation and plastics alight; the second blackest smoke,
    /// after a tyre's) that sputter (<see cref="Sputter"/>); once the weapon is destroyed, steady ones. Told from a dying engine's
    /// black by its place (the mount, not the engine bay), its thinness and its sputter.
    /// </summary>
    public static Emitter? Weapon(float ratio, int number, float time)
    {
        float d = Damage(ratio);
        if (d <= 0f) return null;
        bool dead = ratio <= 0f;
        float a = dead ? 1f : (0.35f + 0.65f * d) * Sputter(time, number);
        if (a <= 0.01f) return null;
        var look = new SmokeSource(1f, 0.08f, 0.2f, dead ? 1.6f : 1.4f, 1.4f, 0.15f, 0.15f, 0.9f, White, White, 3f, 99f, Seconds: dead ? 6f : 5f);
        return new(Kind.Weapon, number, a, (dead ? 0.35f : 0.5f) * a, 9f, look);
    }

    /// <summary>A shorting weapon's sputter: on for about a third of the time, in bursts of a few tenths of a second, each weapon to its own beat.</summary>
    public static float Sputter(float time, int number)
    {
        float t = time * 1.7f + number * 0.37f, beat = t - MathF.Floor(t);
        return beat < 0.36f ? 1f : 0f;
    }

    /// <summary>A side's chassis smoke: rust-brown, rolling from the sill, by how much of that side's chassis is gone.</summary>
    public static Emitter? Chassis(int chassis, int chassisMax, int side)
    {
        if (chassisMax <= 0 || chassis >= chassisMax) return null;
        float d = Damage(Math.Max(chassis, 0) / (float)chassisMax);
        var look = new SmokeSource(1f, 0.2f, 0.4f, 2.2f, 1f, 0.72f, 0.72f, 0.2f, Rust, Rust, 3f, 4f, Life: 0.15f);
        return new(Kind.Chassis, side, d, Lerp(0.1f, 0.6f, d), 6f, look);
    }

    /// <summary>
    /// Tyre skid smoke: at a rear tyre's contact patch, gone in a couple of seconds, exactly while the car lays skid marks
    /// (<paramref name="laying"/>: SkidMarks.Laying, the marks' own condition: the sim's sliding flag, on the ground, the two rear
    /// tyres), by the car's speed (all of it from 15 m/s). Its colour is the ground's there, as the burst dust's (the caller gives
    /// the look its albedo and tint: SmokeDust; on a paved surface that is grey). <paramref name="wheel"/>: the damage slot of the
    /// wheel this emitter is for (4 RR, 5 RL; the front tyres lay no marks and give none). The lever smoke_skid_amount scales it
    /// (2, the amount dialled in play; 0: none).
    /// </summary>
    public static Emitter? Skid(bool laying, float speed, int wheel)
    {
        if (!laying || wheel < 4) return null;
        float a = Math.Clamp(MathF.Abs(speed) / 15f, 0f, 1f), amount = SkidAmount;
        if (a <= 0.02f || amount <= 0f) return null;
        var look = new SmokeSource(1f, 0.12f, 0.35f, 0.7f, 0.8f, 0.92f, 0.92f, 0f, White, White, 2f, 99f, Seconds: 2.5f);
        return new(Kind.Skid, wheel, a, SkidRate * a * amount, 8f, look);
    }
    /// <summary>A sliding rear tyre's smoke at 15 m/s and over at an amount of 1, m2/s.</summary>
    public const float SkidRate = 0.18f;
    /// <summary>The skid smoke's amount: the lever (2 by default).</summary>
    public static float SkidAmount => SmokeTune.Get("skid_amount", 2f);

    /// <summary>What the sources read of a car: plain numbers, so a capture can stage them (I76_SMOKE_PARTS) and the tests reach them.</summary>
    public struct State
    {
        /// <summary>Ratios (hit points over maximum, 1 whole) of the parts the car has.</summary>
        public float Engine, Brake, Suspension;
        public bool HasEngine, HasBrake, HasSuspension;
        public float BrakeHeat, Speed, Time;
        /// <summary>The car is laying skid marks (SkidMarks.Laying: the skid smoke's condition).</summary>
        public bool Sliding;
        /// <summary>Burst wheels, by the damage slots' order: FR, FL, mid R, mid L, RR, RL.</summary>
        public int Blown;
        /// <summary>Each weapon's ratio (the damage slots 10 to 16); under 0: none there. Null: none at all.</summary>
        public float[]? Weapons;
        /// <summary>Per side (front, left, right, rear): chassis points and their maxima.</summary>
        public int[]? Chassis, ChassisMax;
        /// <summary>The sides are staged ones (I76_SMOKE_PARTS), arrays of their own.</summary>
        public bool StagedSides;
    }

    /// <summary>The car's damage as the sources read it (the brakes' heat is the caller's, kept from frame to frame).</summary>
    public static State Read(VehicleDamage? d, float speed, float brakeHeat, float time = 0f)
    {
        var s = new State { Engine = 1f, Brake = 1f, Suspension = 1f, Speed = speed, BrakeHeat = brakeHeat, Time = time };
        if (d is null) return s;
        if (d.Engine is { } e) { s.Engine = e.Ratio; s.HasEngine = true; }
        if (d.Brake is { } b) { s.Brake = b.Ratio; s.HasBrake = true; }
        if (d.Suspension is { } su) { s.Suspension = su.Ratio; s.HasSuspension = true; }
        for (int i = 0; i < 6; i++)
            if (d.Slots[i] is WheelPart w && (w.Wheel.Blown || w.Hp <= 0)) s.Blown |= 1 << i;
        for (int i = 0; i < 7; i++)
            if (d.Slots[10 + i] is WeaponPart wp && wp.Max > 0) (s.Weapons ??= [-1f, -1f, -1f, -1f, -1f, -1f, -1f])[i] = Math.Clamp(wp.Ratio, 0f, 1f);
        s.Chassis = d.Chassis; s.ChassisMax = d.ChassisMax;
        return s;
    }

    /// <summary>
    /// The car's emitters for <paramref name="s"/>, into <paramref name="to"/>: every damaged part's own.
    /// </summary>
    public static void Of(in State s, List<Emitter> to, bool skid = false)
    {
        to.Clear();
        if (skid) foreach (int w in (ReadOnlySpan<int>)[4, 5]) if (Skid(s.Sliding, s.Speed, w) is { } sk) to.Add(sk);
        void Add(Emitter? e) { if (e is { } x && x.Rate > 0f) to.Add(x); }
        if (s.HasEngine)
        {
            Add(Oil(s.Engine));
            Add(Steam(s.Engine));
        }
        if (s.HasBrake) Add(Brake(s.Brake, s.BrakeHeat, s.Speed));
        for (int i = 0; i < 6; i++) Add(Tyre((s.Blown & (1 << i)) != 0, s.Speed, i));
        if (s.HasSuspension) Add(Suspension(s.Suspension, s.Speed));
        if (s.Weapons is { } ws)
            for (int i = 0; i < ws.Length; i++)
                if (ws[i] >= 0f) Add(Weapon(ws[i], i, s.Time));
        if (s.Chassis is { } ch && s.ChassisMax is { } cm)
            for (int z = 0; z < 4; z++) Add(Chassis(ch[z], cm[z], z));
    }

    /// <summary>
    /// I76_SMOKE_PARTS (captures): the state the sources read, staged per car in the game's order (0 the player):
    /// <c>1:engine=0.6;2:engine=0.1;3:tyre=4,brake=0.3,heat=1;4:armour=3@0.2</c>. engine, brake and suspension are ratios (1 whole);
    /// tyre a damage slot burst (0 FR, 1 FL, 4 RR, 5 RL); weapon=N@ratio a weapon's; chassis=S@ratio a side's (0
    /// front, 1 left, 2 right, 3 rear); heat the brakes' heat held, speed held, slide=1 the car held laying skid marks (the skid smoke). The
    /// simulation is not touched: only what the smoke reads.
    /// </summary>
    public static Dictionary<int, string> ParseParts(string? spec)
    {
        var r = new Dictionary<int, string>();
        foreach (var part in (spec ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int c = part.IndexOf(':');
            if (c > 0 && int.TryParse(part[..c], out int car)) r[car] = part[(c + 1)..];
        }
        return r;
    }

    /// <summary>One car's staged state applied over what was read (ParseParts).</summary>
    public static State Staged(State s, string spec)
    {
        static bool Num(string t, out float x) => float.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x);
        foreach (var kv in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = kv.IndexOf('=');
            if (eq <= 0) continue;
            string key = kv[..eq].ToLowerInvariant(), val = kv[(eq + 1)..];
            int at = val.IndexOf('@');
            if (at > 0)
            {
                if (!int.TryParse(val[..at], out int n) || !Num(val[(at + 1)..], out float ratio)) continue;
                switch (key)
                {
                    case "weapon": (s.Weapons ??= [-1f, -1f, -1f, -1f, -1f, -1f, -1f])[Math.Clamp(n, 0, 6)] = ratio; break;
                    case "chassis":
                    {
                        // staged sides are arrays of their own: the damage state's own arrays are never written
                        if (!s.StagedSides)
                        {
                            s.ChassisMax = [1000, 1000, 1000, 1000];
                            s.Chassis = [1000, 1000, 1000, 1000];
                            s.StagedSides = true;
                        }
                        s.Chassis![Math.Clamp(n, 0, 3)] = (int)(ratio * 1000f);
                        break;
                    }
                }
                continue;
            }
            if (!Num(val, out float x)) continue;
            switch (key)
            {
                case "engine": s.Engine = x; s.HasEngine = true; break;
                case "brake": s.Brake = x; s.HasBrake = true; break;
                case "suspension": s.Suspension = x; s.HasSuspension = true; break;
                case "heat": s.BrakeHeat = x; break;
                case "tyre": s.Blown |= 1 << Math.Clamp((int)x, 0, 5); break;
                case "speed": s.Speed = x; break;
                case "slide": s.Sliding = x > 0f; break;
            }
        }
        return s;
    }
}
