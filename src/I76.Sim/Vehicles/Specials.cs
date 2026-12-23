using System.Numerics;
using I76.Sim.Damage;
using I76.Sim.Weapons;

namespace I76.Sim.Vehicles;

/// <summary>
/// The keyed specials: the key dispatch, the radar jammer
/// (the radar jammer's activation, the jamming test) and nitro (the nitro's activation). The
/// passive ones are in <see cref="VehicleDamage"/>; the ones that act once, as the car is loaded (the blower, Heated
/// Seats, the Nitro Pack's Dashboard Mary and Tire Covers), in <see cref="AtLoad"/>.
/// </summary>
public static class Specials
{
    /// <summary>One use of the jammer lasts this long on the simulation clock.</summary>
    public const float JamSeconds = 8f;
    /// <summary>One use of nitro, on the shared vehicle timer.</summary>
    public const float NitroSeconds = 15f;

    /// <summary>The special in slot 0..2, or none.</summary>
    public static SpecialPart? Slot(Vehicle v, int i) => v.Health?.Slots[17 + i] as SpecialPart;

    /// <summary>The active-special lookup: the first slot of this type with a charge or switched on.</summary>
    public static SpecialPart? FindActive(Vehicle v, int type) => v.Health?.ActiveSpecial(type);

    /// <summary>On if it has a charge and is off (stamping the time), else off.</summary>
    public static void Toggle(SpecialPart sp, float now)
    {
        if (sp.Charges > 0 && sp.SwitchedOn == 0) { sp.SwitchedOn = 1; sp.OnSince = now; }
        else sp.SwitchedOn = 0;
    }

    /// <summary>
    /// The key for slot <paramref name="slot"/> (the dispatch tests only that the slot has an object). Nitro and the
    /// jammer name their sound, which the caller plays on the car; null for none.
    /// </summary>
    public static string? Activate(Vehicle p, int slot, float now)
    {
        if (Slot(p, slot) is not { } sp) return null;
        switch (sp.Type)
        {
            case 1:
                // the lock warning (clockon.wav) is stopped here too: the view stops it on this click
                if (sp.Charges <= 0 || sp.Hp <= 0) return null;
                if (sp.SwitchedOn == 0) Toggle(sp, now);   // a press during a jam uses a charge and does not restart the 8 s
                sp.Charges--;
                p.Flags |= VehicleFlags.Jamming;
                return "cjamm.wav";
            case 2:
                if (FindActive(p, 2) is not { } nitro) return null;   // the first active type-2 slot, not necessarily this one
                p.Timer = NitroSeconds;                                // the shared timer: oil slips and the engine start use it too
                p.Flags |= VehicleFlags.TurboDrive | (VehicleFlags)0x80000000;
                nitro.Charges--;
                return "bnitro.wav";
            case 4: p.ExhaustBrake = 1; return null;                       // for good, no test at all
            case Trip.PartsDatabase.ReindeerDust:                          // the port's: on, off, as often as the driver likes
                if (p.ObjectClass != 1 || sp.Hp <= 0) return null;
                p.Flags ^= VehicleFlags.Weightless;
                return I76.Formats.Festive.Christmas.SleighBells;
        }
        return null;
    }

    /// <summary>
    /// The vehicle post-load's walk of the three special slots, in slot order. It looks only at each slot's type, not at
    /// the special's HP or whether it is on, and a type in two slots applies twice. Whatever is applied stays when the
    /// special is later destroyed.
    /// <list type="bullet">
    /// <item>3, the blower: the engine scale 1.25.</item>
    /// <item>8, Heated Seats (every build): each mounted weapon's rounds × 1.1, rounded down (<see cref="PlusTenth"/>).</item>
    /// <item>10, Dashboard Mary (the Nitro Pack only; the base game has the plate and nothing else): each mounted weapon's
    /// damage per shot × 1.1, rounded down. Every round it fires carries it.</item>
    /// <item>11, Tire Covers (the Nitro Pack only): every wheel's HP and maximum × 2 (<paramref name="wheelHp"/>, the wheel
    /// files' HP by axle, which the damage state is built from). The caltrop rule comes on top of it.</item>
    /// </list>
    /// It runs before the player's rescale, and after a trip's carried state has been read (<see cref="Trip.CarState.Apply"/>
    /// gives carried rounds the same bonus). The driver's handguns are fitted later and are left alone.
    /// </summary>
    public static void AtLoad(Vehicle v, IReadOnlyList<int> specials, bool nitro, int[] wheelHp)
    {
        var weapons = v.Armory?.LoadOrder ?? [];
        foreach (int type in specials)
            switch (type)
            {
                case 3: v.P.EngineScale = 1.25f; break;
                case 8: foreach (var w in weapons) w.Ammo = PlusTenth(w.Ammo); break;
                case 10 when nitro: foreach (var w in weapons) w.Damage = PlusTenth(w.Damage); break;
                case 11 when nitro: for (int k = 0; k < wheelHp.Length; k++) wheelHp[k] *= 2; break;
            }
    }

    // ---- the port's restored cut specials (docs/hidden-content.md §6.8): passive, nothing keyed ----

    /// <summary>The first slot of special <paramref name="type"/> that still has hit points: a destroyed one does nothing.</summary>
    public static SpecialPart? Working(Vehicle v, int type)
    {
        if (v.Health is not { } h) return null;
        for (int i = 17; i < 20; i++) if (h.Slots[i] is SpecialPart { Hp: > 0 } sp && sp.Type == type) return sp;
        return null;
    }

    /// <summary>Reindeer Dust at work: switched on, the special whole, the car neither dying (0x8000) nor dead (0x20).</summary>
    public static bool Flying(Vehicle v) => (v.Flags & VehicleFlags.Weightless) != 0 && ((uint)v.Flags & 0x8020) == 0 && !v.Wreck && Working(v, Trip.PartsDatabase.ReindeerDust) is not null;

    /// <summary>
    /// The Fuzz-Buster's reach for the cars it listens for (<see cref="RadarEmitter"/>): the radar's range times this, so a police
    /// car or a radar-armed car just past the range circle shows on the circle's rim.
    /// </summary>
    public const float FuzzRangeFactor = 1.25f;

    /// <summary>
    /// A car the Fuzz-Buster hears: a police car (its horn file is the looping siren, <see cref="Vehicle.HornLoops"/>) or a car with a
    /// radar-guided missile on board (the round kinds 8, the radar missile, and 0x14, the Nitro Pack's 4Get-U-Not).
    /// </summary>
    public static bool RadarEmitter(Vehicle v) => v.HornLoops || (v.Armory?.Weapons.Any(w => w.Def.Kind is 8 or 0x14) ?? false);

    /// <summary>The Spiked Hubs' reach along the car from a wheel's centre, in metres: a contact this near a hub, on its side, meets the spikes.</summary>
    public const float SpikeReach = 0.85f;
    /// <summary>The least speed along the attacker's length, metres a second, at which a side contact is a sideswipe that the spikes bite (about 11 km/h).</summary>
    public const float SpikeMinSpeed = 3f;
    /// <summary>The victim's tyre hit points and side armour taken per metre a second of the sideswipe's speed, per contact.</summary>
    public const float SpikeTyrePerSpeed = 1.5f, SpikeArmourPerSpeed = 1f;

    /// <summary>
    /// The Spiked Hubs' bite, from the attacker's side of a car-against-car contact: the contact point in the attacker's frame
    /// (<paramref name="atLocal"/>) and the two cars' relative velocity in the world (<paramref name="relVel"/>, the attacker's
    /// less the victim's). A sideswipe is a contact on the attacker's flank within <see cref="SpikeReach"/> of a wheel's centre
    /// along the car, the cars moving past each other along the attacker's length faster than <see cref="SpikeMinSpeed"/> and
    /// faster than they close sideways. Returns that speed, or 0 for a contact the spikes miss (a ram, a nudge, the front or the back).
    /// </summary>
    public static float SideswipeSpeed(Vehicle attacker, Vector3 atLocal, Vector3 relVel)
    {
        float along = MathF.Abs(Vector3.Dot(relVel, attacker.Rot.Forward)), across = MathF.Abs(Vector3.Dot(relVel, attacker.Rot.Right));
        if (along < SpikeMinSpeed || along < across) return 0;
        foreach (var w in attacker.Wheels)
        {
            // on the wheel's side, out past half its track, and beside its hub along the car
            if (w.Offset.X * atLocal.X <= 0 || MathF.Abs(atLocal.X) < 0.5f * MathF.Abs(w.Offset.X)) continue;
            if (MathF.Abs(atLocal.Z - w.Offset.Z) <= SpikeReach) return along;
        }
        return 0;
    }

    /// <summary>Heated Seats' bonus on a weapon's rounds, once per Heated Seats slot (a trip's carried rounds get it at load too).</summary>
    public static int HeatedSeatsAmmo(int ammo, IEnumerable<int> specials)
    {
        foreach (int type in specials) if (type == 8) ammo = PlusTenth(ammo);
        return ammo;
    }

    /// <summary>
    /// x × 1.1, rounded toward zero: the single-precision 1.1 widened and multiplied in double precision, as the original
    /// does. So 250 → 275, 40 → 44, 15 → 16, 25 → 27, while 3, 5 and 8 stay as they are.
    /// </summary>
    public static int PlusTenth(int x) => (int)(x * (double)1.1f);

    /// <summary>
    /// The jamming test, with its side effects: the one place a jam ends. <paramref name="trustFlag"/> is a
    /// network client, whose copy of a car has the flag from the server's snapshot and no on-time of its own.
    /// </summary>
    public static bool Jamming(Vehicle? v, float now, bool trustFlag = false)
    {
        if (v is null || (v.Flags & VehicleFlags.Jamming) == 0) return false;
        if (trustFlag) return true;
        if (FindActive(v, 1) is not { } sp) return false;   // the original returns "network game" here (docs/deviations.md)
        if (sp.SwitchedOn != 0)
        {
            if (!Combat.IsDead(v) && sp.Hp > 0 && now <= sp.OnSince + JamSeconds) return true;
            v.Flags &= ~VehicleFlags.Jamming;
            Toggle(sp, now);
            return false;
        }
        v.Flags &= ~VehicleFlags.Jamming;
        return false;
    }
}
