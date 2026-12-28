using System.Numerics;
using I76.Sim.Collision;
using I76.Sim.Math;
using I76.Sim.Rng;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using I76.Formats;

namespace I76.Sim.Damage;

/// <summary>What a damage event was, for the mission script's recorder.</summary>
public enum DamageKind { Collision, Round, Explosion, Flame, Terrain }
/// <summary>Why a vehicle was destroyed without a hit, as a kill report names it (observers only).</summary>
public enum DeathCause { Unspecified, Fall, Rollover }

public abstract record DamageEvent;
public sealed record VehicleKilled(Vehicle Vehicle, bool DriverKilled) : DamageEvent;
public sealed record VehicleWrecked(Vehicle Vehicle) : DamageEvent;
/// <summary>
/// A network client's car made whole again by the server (a respawn, or a melee's regen): queued with the deaths, so that a
/// client taking a death and its respawn in one go (catching up after its load or a stall) draws them in that order.
/// </summary>
public sealed record VehicleRenewed(Vehicle Vehicle, bool Respawn) : DamageEvent;
/// <summary>
/// A network client's car the server says was destroyed before the client joined (a co-op mission's AI wreck): drawn as the wreck,
/// without the death's explosion and fire, which happened long before.
/// </summary>
public sealed record WreckFound(Vehicle Vehicle) : DamageEvent;
public sealed record TyreBlown(Vehicle Vehicle, int Slot) : DamageEvent;
public sealed record PartFlung(Vehicle Vehicle, int Slot, Vector3 Velocity) : DamageEvent;
public sealed record Debris(Vector3 At, Vector3 Velocity) : DamageEvent;
/// <summary>
/// A structure lost nodes, or its root (<see cref="StaticObject.Nodes"/>, <see cref="StaticObject.Destroyed"/>):
/// its look follows them. <paramref name="Booms"/> are the explosions that went off with it, each with its
/// sound (<see cref="StaticObject.BoomSound"/>): −1 the root's at its marker, n node n's at its base, −2 a Gate-class
/// root's own at the placement.
/// </summary>
public sealed record StructureDestroyed(StaticObject Object, IReadOnlyList<int> Booms) : DamageEvent
{
    public StructureDestroyed(StaticObject o) : this(o, []) { }
}
public sealed record ZoneDamaged(Vehicle Vehicle, int Zone, int Level) : DamageEvent;
public sealed record EngineStarted(Vehicle Vehicle) : DamageEvent;
/// <summary>The engine was switched off with S: its loop stops.</summary>
public sealed record EngineStopped(Vehicle Vehicle) : DamageEvent;
/// <summary>The ignition sound starts: the player's, 2D; <paramref name="Sound"/> is null for NONE.</summary>
public sealed record IgnitionStarted(Vehicle Vehicle, string? Sound) : DamageEvent;
/// <summary>A sign knocked off as one tumbling piece: launch velocity and spin.</summary>
public sealed record SignKnocked(StaticObject Object, Vector3 Velocity) : DamageEvent;

/// <summary>
/// The class damage slots: the vehicle slot with
/// its armour step and component loop, death and its 10 s timer, collision damage, rough terrain
/// and structures.
/// </summary>
public sealed partial class DamageModel : IDamageSink, IStepDamage, IHeliDamage
{
    public SimWorld World { get; }
    public Combat Combat { get; }
    private CrtRand Rand => World.Rand;
    public List<DamageEvent> Events { get; } = [];
    /// <summary>(victim, attacker, kind, packet mask) after a vehicle was damaged by another.</summary>
    public event Action<Vehicle, Vehicle, DamageKind, int>? Recorded;
    /// <summary>A vehicle has just died.</summary>
    public event Action<Vehicle>? Killed;
    /// <summary>
    /// A car's death where the original takes its field salvage (the salvage routine's calls; the caller checks it is not the
    /// player): in the death routine after the explosion and the AI's component wipe, so a wreck's parts arrive at what the
    /// wipe left (measured: tyres 3..50 of 100); in the driver-killed branch right after the death flags.
    /// </summary>
    public event Action<Vehicle>? Salvageable;
    /// <summary>
    /// A hit destroyed a vehicle: the victim and the hit's source (the original's
    /// end, where the melee's kill credit is; only the destroying hit, never
    /// one on a wreck already dead).
    /// </summary>
    public event Action<Vehicle, object?>? KilledBy;
    /// <summary>The same kill report with its cause where the physics names one (a fall, a rollover). For observers.</summary>
    public event Action<Vehicle, object?, DeathCause>? KillReported;

    private void ReportKill(Vehicle victim, object? attacker, DeathCause cause = DeathCause.Unspecified)
    {
        KilledBy?.Invoke(victim, attacker);
        KillReported?.Invoke(victim, attacker, cause);
    }

    /// <summary>
    /// A packet reaching a vehicle's slot, before anything is taken from it: where the original queues the player's
    /// channels for the force-feedback DLL. For observers; it changes nothing.
    /// </summary>
    public event Action<Vehicle, DamagePacket>? Damaging;
    /// <summary>A vehicle-slot hit took chassis points from a side (0..3). The rough-ground wear does not come here. For observers.</summary>
    public event Action<Vehicle, int>? ChassisStruck;
    /// <summary>The ignition timer was set (a start begins cranking). For observers.</summary>
    public event Action<Vehicle>? IgnitionTimerSet;
    /// <summary>Whether an object counts as a vehicle for attribution (types 1, 7, 9) and its mass.</summary>
    public static float MassOf(object? o) => o is Vehicle v ? v.P.Mass : 0;

    /// <summary>Play Options Unlim. Armor (bit 8): the player's side armour never shrinks and absorbs every channel.</summary>
    public bool UnlimitedArmour { get; set; }
    /// <summary>Play Options Unlim. Chas. Rein. (bit 0x10): the player's side chassis never shrinks and impacts are absorbed whole.</summary>
    public bool UnlimitedChassis { get; set; }

    /// <summary>
    /// A co-op game's Co-op Damage (the port's; docs/deviations.md, <see cref="Missions.CoopSetup.DamageFactor"/>): what the
    /// humans' cars take is scaled by it. 1 everywhere else: single player, a melee, a co-op game left at the original's.
    /// </summary>
    public float CoopDamageFactor { get; set; } = 1f;

    /// <summary>
    /// The port's co-op escorts (<see cref="Missions.CoopEscorts"/>): whether a hit on a vehicle (the victim, the attacker) is
    /// dropped whole, before its damage and its record. Null everywhere else.
    /// </summary>
    public Func<Vehicle, Vehicle, bool>? Spared { get; set; }

    /// <summary>The factor on what <paramref name="v"/> takes: <see cref="CoopDamageFactor"/> on a co-op human's car, else 1.</summary>
    private float IncomingFactor(Vehicle v) => CoopDamageFactor != 1f && World.Coop && World.IsHuman(v) ? CoopDamageFactor : 1f;

    /// <summary>
    /// A copy of the packet with each channel scaled (a splash's packet may go on to other victims): the whole points, the
    /// fraction carried to the victim's next packet on that channel, so a flame's one-point ticks still burn at x0.5.
    /// </summary>
    internal static DamagePacket Scaled(DamagePacket p, float f, float[]? carry)
    {
        var q = new DamagePacket { Attacker = p.Attacker, Mask = p.Mask, Flags = p.Flags, Kind = p.Kind };
        for (int i = 0; i < 4; i++)
        {
            if (carry is null || p.Ch[i] == 0) { q.Ch[i] = (int)(p.Ch[i] * f); continue; }
            float x = p.Ch[i] * f + carry[i];
            q.Ch[i] = (int)x;
            carry[i] = x - q.Ch[i];
        }
        return q;
    }

    /// <summary>The cheats as the original tests them: the option, the victim is the player, no network session.</summary>
    private int ArmourStep(VehicleDamage d, int zone, DamagePacket p)
    {
        bool on = d.IsPlayer && !Combat.NetSession;
        return d.ArmourStep(zone, p, on && UnlimitedArmour, on && UnlimitedChassis);
    }

    public DamageModel(SimWorld world, Combat combat)
    {
        World = world;
        Combat = combat;
        combat.Damage = this;
        world.Step.Damage = this;
        world.HeliDamage = this;
        world.CarContact = CarContact;
    }

    public static bool IsDead(Vehicle v) => (v.Flags & VehicleFlags.Dead) != 0;

    // ---- the sink ----

    public void Apply(object victim, DamagePacket p, Vector3 hitLocal) => Apply(victim, p, hitLocal, -1);

    /// <param name="node">The structure node a round or ram touched (<see cref="StaticObject.Nodes"/>), −1 for the root, as a splash hits it.</param>
    public void Apply(object victim, DamagePacket p, Vector3 hitLocal, int node)
    {
        Session.TickProbe.Begin(Session.TickSection.Damage);
        ApplyPacket(victim, p, hitLocal, node);
        Session.TickProbe.End(Session.TickSection.Damage);
    }

    private void ApplyPacket(object victim, DamagePacket p, Vector3 hitLocal, int node)
    {
        switch (victim)
        {
            case Vehicle v:
                if (p.Attacker is Vehicle sa && Spared?.Invoke(v, sa) == true) return;
                VehicleSlot(v, p, hitLocal);
                if (p.Attacker is Vehicle a && a != v) Record(v, a, p.Kind, p.Mask);
                break;
            case StaticObject { Vehicle: { } gun }:
                // a hit on any node of an emplacement maps to its root: the type-8 damage slot
                EmplacementSlot(gun, p);
                if (p.Attacker is Vehicle ga && ga != gun) Record(gun, ga, p.Kind, p.Mask);
                break;
            case StaticObject o:
                StaticSlot(o, node, p);
                break;
        }
    }

    private void Record(Vehicle victim, Vehicle attacker, DamageKind kind, int mask) => Recorded?.Invoke(victim, attacker, kind, mask);

    /// <summary>The vehicle damage slot (class slot [10]). pkt null: straight to the death check (the vehicle death routine's call).</summary>
    public void VehicleSlot(Vehicle v, DamagePacket? p, Vector3 hitLocal)
    {
        if (p is not null && IncomingFactor(v) is var f && f != 1f) p = Scaled(p, f, v.Health?.CoopCarry);
        if (p is not null) Damaging?.Invoke(v, p);
        if (v.Heli is { } heli) { HeliSlot(v, heli, p); return; }
        if (v.Emplacement is not null) { if (p is not null) EmplacementSlot(v, p); return; }
        if (v.Health is not { } d) return;
        bool deadAtEntry = IsDead(v);
        if (p is not null && deadAtEntry) return;
        if (p is not null)
        {
            var (zone, sub) = VehicleDamage.Zones(hitLocal);
            if ((p.Flags & 1) != 0 && d.HealthPercent() > 33f) { p.Mask = 1; p.Ch[0] = p.HandValue; }
            int chassisBefore = zone < 4 ? d.Chassis[zone] : 0;   // the roof has no chassis of its own
            int rem = (p.Flags & 0x10) == 0 ? ArmourStep(d, zone, p) : VehicleDamage.Remaining(p);
            if (zone < 4 && d.Chassis[zone] < chassisBefore) ChassisStruck?.Invoke(v, zone);
            bool killed = false, driver = false;
            while (rem != 0 && !killed)
            {
                rem = d.ComponentLoop(sub, p, true, d.HealthPercent(), Rand, out int picked, out killed, out driver, Combat.NitroRules);
                if (picked is >= 0 and < 6 && d.Slots[picked] is WheelPart wp)
                {
                    float r = wp.Max == 0 ? 0 : (float)wp.Hp / wp.Max;
                    if (r <= 0.25f && wp.BlowOut()) Events.Add(new TyreBlown(v, picked));
                }
            }
            if (killed) v.Flags |= driver ? (VehicleFlags)0x4020 : VehicleFlags.Dead;
            if (!deadAtEntry) Events.Add(new ZoneDamaged(v, zone, d.ZoneLevel(zone)));
            if (!deadAtEntry && IsDead(v)) ReportKill(v, p.Attacker);
        }
        if (!IsDead(v) || deadAtEntry && p is not null) return;
        if (((uint)v.Flags & 0x4000) == 0) Die(v, true);
        else
        {
            v.Timer = 10f;
            v.Flags |= (VehicleFlags)0x80008000;
            Events.Add(new VehicleKilled(v, true));
            Killed?.Invoke(v);
            Salvageable?.Invoke(v);
        }
    }

    // ---- death ----

    private static readonly Vector3[] KickTable =
    [
        new(MathF.PI / 8, 0, MathF.PI / 16), new(MathF.PI / 8, 0, -MathF.PI / 16),
        new(-MathF.PI / 8, 0, MathF.PI / 16), new(-MathF.PI / 8, 0, -MathF.PI / 16),
    ];

    private float U() => Rand.Next() * 3.051851e-5f;

    /// <summary>
    /// With init, the 10 s timer, the x1_carx1 explosion (its
    /// splash lands at once), the kick, every tyre blown and, for an AI car,
    /// the component wipe; then, every call, one effect roll.
    /// </summary>
    public void Die(Vehicle v, bool init)
    {
        var pos = v.Pos.ToVector3();
        var d = v.Health;
        if (init)
        {
            v.Timer = 10f;
            v.Flags |= (VehicleFlags)0x80008000;
            v.Flags &= ~(VehicleFlags)0x40;
            v.Throttle = 0; v.Steer = 0;
            World.Ai.Remove(v);
            Events.Add(new VehicleKilled(v, false));
            Killed?.Invoke(v);
            Combat.Explode("x1_carx1", pos, v, wreck: v);
            float a = (U() - -1f) * 2f, b = U() - -1f;
            int q = Rand.Next() & 3;
            v.AngVel = KickTable[q] * a;
            v.Vel.Y = MathF.Min(v.Vel.Y - b * -6f, 20f);
            v.Speed = v.Vel.Length();
            v.Flags |= VehicleFlags.Airborne;
            if (d is not null)
                for (int i = 0; i < 6; i++)
                    if (d.Slots[i] is WheelPart wp && wp.BlowOut()) Events.Add(new TyreBlown(v, i));
            if (d is not null && !d.IsPlayer)
                for (int i = 0; i < 20; i++)
                {
                    if (d.Slots[i] is not { } part) continue;
                    int amt = ((Rand.Next() & 0x7f) + 0x81) * part.Hp >> 8;
                    var pk = new DamagePacket { Mask = 2 };
                    pk.Ch[1] = amt;
                    part.Apply(pk);
                }
            Salvageable?.Invoke(v);
        }
        // the effect roll
        int e = Rand.Next() & 15;
        switch (e)
        {
            case 0 when d is not null:
            {
                int s = Rand.Next() % 5;
                for (int k = 0; k < 5; k++)
                {
                    int i = (s + k) % 5;
                    if (d.Slots[i] is not { Detached: false } part) continue;
                    part.Detached = true;
                    var off = (part as WheelPart)?.Wheel.Offset ?? Vector3.UnitX;
                    var dir = new Vector3(off.X, 0, off.Z);
                    dir = dir.LengthSquared() > 1e-8f ? Vector3.Normalize(dir) : Vector3.UnitX;
                    Events.Add(new PartFlung(v, i, v.Rot.ToWorld(new Vector3(8 * dir.X, 2, 8 * dir.Z))));
                    break;
                }
                break;
            }
            case 1 when d is not null:
            {
                int s = Rand.Next() % 6;
                for (int k = 0; k < 6; k++)
                {
                    int i = 10 + (s + k) % 6;
                    if (d.Slots[i] is not { Detached: false } part) continue;
                    part.Detached = true;
                    var mp = (part as WeaponPart)?.Weapon.MuzzlePos ?? Vector3.UnitY;
                    var dir = mp.LengthSquared() > 1e-8f ? Vector3.Normalize(mp) : Vector3.UnitY;
                    Events.Add(new PartFlung(v, i, v.Rot.ToWorld(dir * 15f)));
                    break;
                }
                break;
            }
            case 2 or 3:
                break;      // per child node, rand() & 1 to detach a chunk: child nodes are not modelled
            case 4 or 5:
                Rand.Next();
                Events.Add(new Debris(pos, new Vector3(0, 15, 0)));
                break;
            case 6 or 7:
            {
                float r = Combat.Collider(v).Radius;
                float x = pos.X - ((Rand.Next() - 0x7fff) >> 1) * r * -6.103888e-5f;
                float y = pos.Y - ((Rand.Next() - 0x7fff) >> 1) * r * -1.5259255e-5f;
                float z = pos.Z - ((Rand.Next() - 0x7fff) >> 1) * r * -6.103888e-5f;
                Combat.Explode("x1_cars1", new Vector3(x, y, z), v, wreck: v);
                break;
            }
        }
    }

    /// <summary>The FSM's destroy, the 35 m fall, the rollover. A helicopter: the helicopter's kill.</summary>
    public void Destroy(Vehicle v) => Destroy(v, DeathCause.Unspecified);

    private void Destroy(Vehicle v, DeathCause cause)
    {
        if (((uint)v.Flags & 0x8020) != 0) return;
        if (v.IsHeli) { ShootDown(v); if (IsDead(v)) ReportKill(v, null, cause); return; }
        if (v.IsEmplacement) return;   // handles types 1 and 9 only: destroy does nothing to a gun
        v.Flags |= VehicleFlags.Dead;
        VehicleSlot(v, null, Vector3.Zero);
        // a destruction with no killer: the network game books it ("*** %s has been killed", −500)
        ReportKill(v, null, cause);
    }

    /// <summary>
    /// The flat-tyre cheats: the wheel in damage slot 0..5 gets hit points 0 of 80 (which
    /// leaves grip and rolling as they were) and blows (once, rest height × 0.688, tblow.wav). Dead or
    /// alive, as the original does not look.
    /// </summary>
    public void FlattenTyre(Vehicle v, int slot)
    {
        if (v.Health?.Slots[slot] is not WheelPart wp) return;
        wp.Hp = 0;
        wp.Max = 80;
        if (wp.BlowOut()) Events.Add(new TyreBlown(v, slot));
    }

    /// <summary>
    /// CaltropTyreHit (Nitro Pack), from the caltrop's probe on a car (object type
    /// 1 only: not a helicopter or a gun). The wheel nearest the caltrop (its centre less its rest height, 
    /// over the six slots, the first on a tie) is set to 25 of 100 hit points (which sets the max too and
    /// leaves grip and rolling as they were), and 25 of 100 is the damage art's level 3, so the tyre blows
    /// (once, rest height × 0.688, tblow.wav). With Tire Covers (special type 11 in any slot, whatever its
    /// state) the wheel keeps three quarters of its hit points instead (truncated) and its art is looked at only below
    /// 26, so a covered tyre blows only once that leaves it at a quarter of its max. It happens every frame the car is
    /// over the caltrop; the caltrop is not used up.
    /// </summary>
    public void CaltropTyreHit(Vehicle v, Vector3 at)
    {
        if (v.ObjectClass != 1 || v.IsHeli || v.IsEmplacement || v.Health is not { } d) return;
        WheelPart? near = null;
        int slot = -1;
        float best = float.MaxValue;
        for (int i = 0; i < 6; i++)
        {
            if (d.Slots[i] is not WheelPart wp) continue;
            var c = v.Pos.ToVector3() + v.Rot.ToWorld(wp.Wheel.Mount) - new Vector3(0, wp.Wheel.Radius, 0);
            float d2 = (at - c).LengthSquared();
            if (d2 < best) { best = d2; near = wp; slot = i; }
        }
        if (near is null) return;
        bool covers = false;
        for (int i = 17; i < 20; i++) if (d.Slots[i] is SpecialPart { Type: 11 }) covers = true;
        if (covers)
        {
            near.Hp = (int)(near.Hp * 0.75f);
            if (near.Hp >= 26) return;
        }
        else { near.Hp = 25; near.Max = 100; }
        // For parts 5..10: level 3 (Hp/Max ≤ 0.25) blows the tyre
        if (near.Ratio <= 0.25f && near.BlowOut()) Events.Add(new TyreBlown(v, slot));
    }

    // ---- gun emplacements ----

    /// <summary>The emplacement's damage: one pool, every set channel, no armour; a hit larger than what is left kills it.</summary>
    public void EmplacementSlot(Vehicle v, DamagePacket p)
    {
        if (v.Emplacement is not { } e || IsDead(v)) return;
        for (int i = 0; i < 4; i++)
        {
            if ((p.Mask & (1 << i)) == 0) continue;
            if (e.Hp < p.Ch[i])
            {
                KillEmplacement(v);
                ReportKill(v, p.Attacker);
                return;
            }
            e.Hp -= p.Ch[i];
        }
    }

    /// <summary>
    /// The gun's death, inlined in the emplacement's damage: off the radar and dead,
    /// the x1_bldx1 explosion (its splash) and vexplode.wav, the zones' burnt
    /// state-3 geometry with the gun hidden (the collider kept, from that
    /// geometry), ten chunks of debris. It stays where it is.
    /// </summary>
    public void KillEmplacement(Vehicle v)
    {
        if (v.Emplacement is not { } e || IsDead(v)) return;
        e.Hp = 0;
        v.Flags |= VehicleFlags.Dead;
        v.Throttle = 0; v.Steer = 0;
        World.Ai.Remove(v);
        e.Collider?.Collapse();
        var pos = v.Pos.ToVector3();
        Combat.Explode("x1_bldx1", pos, v, wreck: v);
        Events.Add(new VehicleKilled(v, false));
        Killed?.Invoke(v);
        for (int i = 0; i < 10; i++) { Rand.Next(); Events.Add(new Debris(pos, Vector3.Zero)); }
    }

    // ---- helicopters ----

    /// <summary>The helicopter's damage: one pool, every set channel; a hit larger than what is left brings it down.</summary>
    private void HeliSlot(Vehicle v, HeliState h, DamagePacket? p)
    {
        if (p is null || ((uint)v.Flags & 0x8020) != 0) return;
        for (int i = 0; i < 4; i++)
        {
            if ((p.Mask & (1 << i)) == 0) continue;
            if (h.Hp < p.Ch[i])
            {
                h.Hp = 0;
                ShootDown(v);
                ReportKill(v, p.Attacker);
                return;
            }
            h.Hp -= p.Ch[i];
        }
    }

    /// <summary>The kill, inlined in the helicopter's update, the helicopter's damage and the helicopter's kill: falling, turning (0.2, 0, −0.5), an x1_bldx1 where it was.</summary>
    public void ShootDown(Vehicle v)
    {
        v.Flags |= HeliStep.Falling;
        v.AngVel = new Vector3(0.2f, 0, -0.5f);
        World.Ai.Remove(v);
        Combat.Explode("x1_bldx1", v.Pos.ToVector3(), null, wreck: v);
    }

    /// <summary>
    /// The helicopter's crash: it met the ground. Two x1_bldx1 explosions, the
    /// burnt hull, vexplode.wav, ten chunks; the wreck's collider unlinked.
    /// </summary>
    public void Crash(Vehicle v)
    {
        var pos = v.Pos.ToVector3();
        v.Throttle = 0; v.Steer = 0;
        World.Ai.Remove(v);
        Combat.Explode("x1_bldx1", pos, null, wreck: v);
        Combat.Explode("x1_bldx1", pos, v, wreck: v);
        Events.Add(new VehicleKilled(v, false));
        Killed?.Invoke(v);
        for (int i = 0; i < 10; i++) { Rand.Next(); Events.Add(new Debris(pos, Vector3.Zero)); }
        if (!World.IsHuman(v))
        {
            v.Wreck = true;
            Events.Add(new VehicleWrecked(v));
        }
    }

    // ---- IStepDamage ----

    /// <summary>The effect roll while dying, and the timer: engine start completes, or a death ends.</summary>
    public void Timer(Vehicle v, float dt) => Timer(v, dt, effects: true);

    /// <summary>The timer; without <paramref name="effects"/> a dying car's effect roll is left out (a network client's prediction: the server's).</summary>
    public void Timer(Vehicle v, float dt, bool effects)
    {
        uint f = (uint)v.Flags;
        if (effects && (f & 0x8000) != 0 && (f & 0x4000) == 0) Die(v, false);
        f = (uint)v.Flags;
        if (v.StartEngineKey != 0)
        {
            // the ignition key (S): the engine off at once, or cranking when it is off and not already starting
            v.StartEngineKey = 0;
            if ((f & (uint)VehicleFlags.Dead) == 0)
            {
                if ((f & 1) == 0)
                {
                    if ((f & 9) == 0) { Ignite(v); f = (uint)v.Flags; }
                }
                else { v.Flags &= ~VehicleFlags.EngineOn; Events.Add(new EngineStopped(v)); f = (uint)v.Flags; }
            }
        }
        if ((f & 0x80000000) == 0) return;
        v.Timer -= dt;
        if (v.Timer > 0) return;
        v.Timer = 0;
        uint g = f & 0x7fffffff;
        if ((f & 0x8c08) == 8) { g |= 1; Events.Add(new EngineStarted(v)); }
        else if ((f & 0x8c08) == 0x8000)
        {
            if (!World.IsHuman(v))
            {
                v.Wreck = true;
                World.Ai.Remove(v);
                v.Flags = (VehicleFlags)(f & 0x7fff73f7);
                Events.Add(new VehicleWrecked(v));
                return;
            }
            // a player's car in a network melee: the original hides that car's wreck on every other machine and takes it out of
            // the collisions at the wreck timer's end, while the player's own machine keeps it in view (the camera is on it) until
            // the respawn replaces it. Here every machine's copy is the server's: it stops colliding, and the clients other than its
            // owner's stop drawing it (ClientWorld.Drawn); the owner's prediction marks its own copy alike. RAISE_DEAD brings it back
            if (!World.Coop && v.Health is { Network: true })
            {
                v.Wreck = true;
                Events.Add(new VehicleWrecked(v));
            }
        }
        v.Flags = (VehicleFlags)(g & 0xffff73f7);
    }

    /// <summary>The ignition sound's name and length by the engine's health; nothing for any car but a human's.</summary>
    public (string? Sound, float Length) Ignition(Vehicle v)
    {
        if (!World.IsHuman(v) || v.Ignition is not { } row) return (null, 0);
        int i = row.Pick(v.Health?.Engine?.Ratio ?? 1);
        return (row.Sounds[i], row.Sounds[i] is null ? 0 : row.Times[i]);
    }

    /// <summary>Start cranking: the sound and its length on the timer (the key's inline copy).</summary>
    public void Ignite(Vehicle v)
    {
        var (sound, length) = Ignition(v);
        v.Timer = length;
        v.Flags |= VehicleFlags.Started | (VehicleFlags)0x80000000;
        IgnitionTimerSet?.Invoke(v);
        if (sound is not null) Events.Add(new IgnitionStarted(v, sound));
    }

    /// <summary>The original's K when the other object is a car (types 1, 7, 9), times the other's mass: the float 6.673040e-5.</summary>
    internal static readonly float KVehicle = BitConverter.Int32BitsToSingle(0x388bf19c);

    /// <summary>The original's K for everything else, times the object's own mass: the float 1.000956e-4 (not 1e-4).</summary>
    internal static readonly float KOther = BitConverter.Int32BitsToSingle(0x38d1ea6a);

    /// <summary>
    /// the impact amount, trunc(m · d · d · K) with d = (−n)·v. The game stores d as a float,
    /// multiplies on the x87 at double precision (control word 0x027f) and truncates through a 64-bit
    /// fistp, so this does the same.
    /// </summary>
    internal static int ImpactAmount(float m, float k, Vector3 n, Vector3 v)
    {
        float d = (float)((double)-n.X * v.X + (double)v.Z * -n.Z + (double)v.Y * -n.Y);
        return unchecked((int)(long)((double)m * d * d * k));
    }

    /// <summary>
    /// the impact packet: channel 3 only, the other car as the attacker. An impact never
    /// makes the kill roll (the original skips it for mask 8), so however hard the hit and however
    /// damaged the car, a collision by itself cannot destroy it.
    /// </summary>
    private static DamagePacket Impact(object? attacker, float m, float k, Vector3 n, Vector3 impactVel)
    {
        var p = new DamagePacket { Attacker = attacker, Mask = 8, Kind = DamageKind.Collision };
        p.Ch[3] = ImpactAmount(m, k, n, impactVel);
        return p;
    }

    public void TerrainImpact(Vehicle v, Vector3 relVel, Vector3 n, Vector3 cLocal) =>
        VehicleSlot(v, Impact(null, v.P.Mass, KOther, n, relVel), cLocal);

    public void Landing(Vehicle v, Vector3 impactVel, Vector3 n) =>
        VehicleSlot(v, Impact(null, v.P.Mass, KOther, n, impactVel), new Vector3(0, -0.2f, 0));

    public void FallKill(Vehicle v) => Destroy(v, DeathCause.Fall);
    public void RolloverKill(Vehicle v) => Destroy(v, DeathCause.Rollover);

    /// <summary>The surface's damage per second, carried fractionally, one rand() per call for the zone.</summary>
    public void Rough(Vehicle v, float dt)
    {
        if (IsDead(v) || v.Health is not { } d) return;
        float amount = World.Ground.Surface(v.Surface).Damage * dt * IncomingFactor(v);
        d.RoughCarry += amount;
        int n = (int)d.RoughCarry;
        d.RoughCarry -= n;
        var p = new DamagePacket { Mask = 8, Kind = DamageKind.Terrain };
        p.Ch[3] = n;
        int r = Rand.Next() % 6;
        int zone = r switch { 0 => 0, 1 or 2 => 1, 3 or 4 => 2, _ => 3 };
        int rem = ArmourStep(d, zone, p);
        while (rem != 0) rem = d.ComponentLoop(r, p, false, 100f, Rand, out _, out _, out _);
    }

    /// <summary>
    /// The vehicle's collide callback against scenery: the car
    /// takes trunc(m_self·d²·KOther) unless the node is type 3; the node takes
    /// trunc(m_car·((−n)·v_car)²·KVehicle) through its own callback.
    /// A type-4 node, the root's or one of a structure's, does
    /// the car nothing, and its impact packet knocks its placement off.
    /// <paramref name="partFirst"/>: the contact was found by a box part's own points entering the car's box, so the
    /// node's callback runs before the car's: a sign is knocked off first and the car then takes its own damage as from
    /// any wall (the original's car callback no longer sees a sign); any other node takes its ram before the car.
    /// </summary>
    public void StaticContact(Vehicle v, StaticObject o, Contact rec) => StaticContact(v, o, rec, false);

    /// <inheritdoc cref="StaticContact(Vehicle, StaticObject, Contact)"/>
    public void StaticContact(Vehicle v, StaticObject o, Contact rec, bool partFirst)
    {
        var impact = DetMath.Neg(v.Vel);
        if (o.SignPlacement || o.SignNode(rec.Node ?? -1))
        {
            KnockSign(o);
            if (partFirst) VehicleSlot(v, Impact(null, v.P.Mass, KOther, rec.N, impact), rec.C);
            return;
        }
        int node = rec.Node ?? (o.Vehicle is null ? NearestNode(o, v.Pos.ToVector3() + v.Rot.ToWorld(rec.C)) : -1);
        if (node < 0 && o.Type == 4)   // the root itself is the sign
        {
            KnockSign(o);
            if (partFirst) VehicleSlot(v, Impact(null, v.P.Mass, KOther, rec.N, impact), rec.C);
            return;
        }
        // the car's own damage by the struck node's type: a type-3 node never damages it, a type-2 one of a type-3 placement does
        bool hurts = o.TypeAt(node) != 3;
        if (!partFirst && hurts) VehicleSlot(v, Impact(null, v.P.Mass, KOther, rec.N, impact), rec.C);
        if (o.Vehicle is null)   // an emplacement has no collide callback: rams do it no harm
            StaticSlot(o, node, Impact(v, v.P.Mass, KVehicle, DetMath.Neg(rec.N), v.Vel));
        if (partFirst && hurts) VehicleSlot(v, Impact(null, v.P.Mass, KOther, rec.N, impact), rec.C);
    }

    /// <summary>A contact that does not say which node it touched (the modern physics' hull): the live node whose base is nearest.</summary>
    private static int NearestNode(StaticObject o, Vector3 at)
    {
        int best = -1; float bd = float.MaxValue;
        for (int i = 0; i < o.Nodes.Count; i++)
            if (o.Nodes[i] is { Destroyed: false, Base: { } b } n && (n.Damageable || n.GateSlot) && Vector3.DistanceSquared(b, at) is var d && d < bd) { bd = d; best = i; }
        return best;
    }

    /// <summary>
    /// Car against car: each car's callback damages itself with
    /// the other's mass and KVehicle, from the pre-response velocities, and
    /// records the other as its rammer.
    /// </summary>
    public void CarContact(Vehicle self, Vehicle other, Contact rec)
    {
        if (self.Wreck || other.Wreck || Spared?.Invoke(self, other) == true) return;
        var p = Impact(other, other.P.Mass, KVehicle, rec.N, other.Vel - self.Vel);
        VehicleSlot(self, p, rec.C);
        Spikes(self, other, rec);
        if (AiRammedHuman(self, other, rec)) return;
        Record(self, other, DamageKind.Collision, 8);
    }

    /// <summary>
    /// The port's restored Spiked Hubs (docs/hidden-content.md §6.8): <paramref name="other"/>'s working spikes in a sideswipe
    /// (<see cref="Specials.SideswipeSpeed"/>) take <see cref="Specials.SpikeTyrePerSpeed"/> hit points a metre a second from
    /// <paramref name="self"/>'s tyre nearest the contact (blowing it at a quarter, as any tyre) and put
    /// <see cref="Specials.SpikeArmourPerSpeed"/> a metre a second on its side as an impact packet (no kill roll, as a ram's);
    /// the spikes themselves lose a hit point a bite, so ten sideswipes wear them out. No rand(): a contact gives the same
    /// damage on every machine.
    /// </summary>
    private void Spikes(Vehicle self, Vehicle other, Contact rec)
    {
        if (Specials.Working(other, Trip.PartsDatabase.SpikedHubs) is not { } spikes || IsDead(other) || self.Health is not { } d || self.IsHeli || self.IsEmplacement) return;
        var at = self.Pos.ToVector3() + self.Rot.ToWorld(rec.C);
        float speed = Specials.SideswipeSpeed(other, other.Rot.ToLocal(at - other.Pos.ToVector3()), other.Vel - self.Vel);
        if (speed <= 0) return;
        spikes.Hp--;
        // the victim's tyre nearest the contact (slots 0..5)
        WheelPart? near = null; int slot = -1; float best = float.MaxValue;
        for (int i = 0; i < 6; i++)
        {
            if (d.Slots[i] is not WheelPart wp) continue;
            float d2 = (self.Rot.ToWorld(wp.Wheel.Offset) + self.Pos.ToVector3() - at).LengthSquared();
            if (d2 < best) { best = d2; near = wp; slot = i; }
        }
        if (near is not null && near.Hp > 0)
        {
            near.Hp = System.Math.Max(0, near.Hp - (int)(Specials.SpikeTyrePerSpeed * speed * IncomingFactor(self)));
            if (near.Ratio <= 0.25f && near.BlowOut()) Events.Add(new TyreBlown(self, slot));
        }
        var side = new DamagePacket { Attacker = other, Mask = 8, Kind = DamageKind.Collision };
        side.Ch[3] = (int)(Specials.SpikeArmourPerSpeed * speed);
        VehicleSlot(self, side, rec.C);
    }

    /// <summary>
    /// Co-op only (the port's own; docs/deviations.md): an AI car that drove into a human does not name that human its
    /// rammer. The original records each car as the other's rammer whoever moved, so a friend driving
    /// into the one player counts as the player's ram in its friendly-fire routine, and single player keeps that; in co-op
    /// a friend's way through the group's cars is not any player's fault. The AI drove into it when its own speed into
    /// the contact (along the normal) is the greater: the human's car was the slower to close or stood still.
    /// </summary>
    private bool AiRammedHuman(Vehicle self, Vehicle other, Contact rec) =>
        World.Coop && World.IsHuman(other) && !World.IsHuman(self) && Vector3.Dot(self.Vel, DetMath.Neg(rec.N)) > Vector3.Dot(other.Vel, rec.N);

    // ---- structures ----

    /// <summary>
    /// A hit on a structure goes to the slot of what it struck, by that one's own type (−1 the root, by the placement's
    /// class id): a type-4 root or node to the sign's slot, which knocks off the node's root for an explosive or impact
    /// packet (mask &amp; 0xa) and ignores ballistic and fire (measured in the original game: a 50-point round on swend_1's
    /// sign node left it standing); a gate or spinner to its own (<see cref="GateSlot"/>); the rest to the structure slot.
    /// </summary>
    public void StaticSlot(StaticObject o, int node, DamagePacket p)
    {
        if (node >= o.Nodes.Count) node = -1;
        if (node < 0 ? o.Type == 4 : o.SignNode(node))
        {
            if ((p.Mask & 0xa) != 0) KnockSign(o);
        }
        else if (node < 0 ? o.Type is 7 or 10 : o.Nodes[node].GateSlot) GateSlot(o, node, p);
        else StructureSlot(o, node, p);
    }

    /// <summary>
    /// The gate's and the spinner's slot: every set channel against the HP (the node's own, or a Gate-class root's), no
    /// quartering, no name test. Its death swaps it and everything under it to the destroyed look and marks it dead; a
    /// direct child of the root flags the root, with no explosion; the colliders are rebuilt; no chunks. The original
    /// then sets off x1_bldx1 at the object's own translation, which for a node is relative to its parent and lands near
    /// the map's origin (not placed here), and for a Gate-class root is the placement: there it goes off, once.
    /// The original has no dead test here, so every later hit kills the object again, and a Gate-class root's own
    /// explosion splashes it and recurses until the game crashes; here it dies once.
    /// </summary>
    public void GateSlot(StaticObject o, int node, DamagePacket p)
    {
        var n = node >= 0 ? o.Nodes[node] : null;
        if (n?.Destroyed ?? o.Destroyed) return;
        ref int hp = ref n is null ? ref o.Hp : ref n.Hp;
        for (int i = 0; i < 4; i++)
        {
            if ((p.Mask & (1 << i)) == 0) continue;
            if (hp < p.Ch[i])
            {
                hp = 0;
                var booms = new List<int>();
                if (n is null)
                {
                    o.Destroyed = true;
                    foreach (var x in o.Nodes) { x.Destroyed = true; x.Hp = 0; }
                    o.Refresh();
                    Combat.Explode("x1_bldx1", o.GateRootAt, null);
                    booms.Add(-2);
                }
                else
                {
                    Mark(o, node);
                    if (n.Parent == -1) o.Destroyed = true;
                    o.Refresh();
                }
                Events.Add(new StructureDestroyed(o, booms));
                return;
            }
            hp -= p.Ch[i];
        }
    }

    /// <summary>
    /// The sign's damage slot (the caller tests the mask): it zeroes
    /// the root's HP, unregisters its collider and detaches the whole placement
    /// as one piece launched at
    /// ((u−0.5)·10, u·20, (u−0.5)·10), whatever the car's speed.
    /// </summary>
    public void KnockSign(StaticObject o)
    {
        if (!o.Knock()) return;
        float x = (U() - 0.5f) * 10f, y = U() * 20f, z = (U() - 0.5f) * 10f;
        Events.Add(new SignKnocked(o, new Vector3(x, y, z)));
    }

    /// <summary>
    /// On the object hit: a node (a round's or a ram's), or the
    /// root (a splash's, a script's). "flag" objects are indestructible, type
    /// 0xc ignores fire, type 2 quarters impacts (once per set channel). A hit
    /// larger than the HP destroys it (one equal to it leaves it at 0); smaller
    /// ones chip it. Measured in the original game: a 50cal round
    /// on a saguaro's arm (5 HP) kills the arm and leaves the root's 400; the
    /// grain hopper's bin (100) takes 50, 50, then dies on the third.
    /// </summary>
    public void StructureSlot(StaticObject o, int node, DamagePacket p)
    {
        var n = node >= 0 && node < o.Nodes.Count ? o.Nodes[node] : null;
        if (n is null) node = -1;
        else if (!n.Damageable) return;      // has no slot for its type (a CTF flag's 0x5a / 0x5b)
        if ((n?.Destroyed ?? o.Destroyed) || (n?.Name ?? o.Name).Contains("flag", StringComparison.OrdinalIgnoreCase)) return;
        uint type = n?.Type ?? o.Type;
        if (type == 0xc && (p.Mask & 4) != 0) { p.Ch[2] = 0; p.Mask &= unchecked((ushort)~4); }
        ref int hp = ref n is null ? ref o.Hp : ref n.Hp;
        for (int i = 0; i < 4; i++)
        {
            if ((p.Mask & (1 << i)) == 0) continue;
            if ((p.Mask & 8) != 0 && type == 2) p.Ch[3] >>= 2;
            if (hp < p.Ch[i])
            {
                var booms = new List<int>();
                Destroy(o, node, booms);
                Events.Add(new StructureDestroyed(o, booms));
                return;
            }
            hp -= p.Ch[i];
        }
    }

    /// <summary>Kept for the callers that hit a whole placement: the root's slot.</summary>
    public void StructureSlot(StaticObject o, DamagePacket p) => StructureSlot(o, -1, p);

    /// <summary>
    /// The script's destroy-object action forces this: an impact of HP + 1 on the root, through the slot of the root's
    /// type (type 2's quartering can survive it; a Sign-class placement is thrown, a Gate-class one dies as a gate), then
    /// the root's explosion at its marker whatever that did. The script host never calls it for a dead object.
    /// </summary>
    public void DestroyStructure(StaticObject o)
    {
        var p = new DamagePacket { Mask = 8 };
        p.Ch[3] = o.Hp + 1;
        StaticSlot(o, -1, p);
        var booms = new List<int>();
        RootExplosion(o, booms);
        if (booms.Count > 0) Events.Add(new StructureDestroyed(o, booms));
    }

    /// <summary>
    /// the destruction of what was hit (−1 the root): it and its
    /// subtree marked, each child's subtree destroyed
    /// (last record first, as the engine prepends them), the
    /// root test, and its own explosion and chunks. A root emptied by splash
    /// marks itself first, so no child's root test fires: every node goes,
    /// with no marker explosion (measured: the grain hopper, 16 chunks and
    /// no x1_bldx1).
    /// </summary>
    private void Destroy(StaticObject o, int node, List<int> booms)
    {
        if (node < 0)
        {
            o.Hp = 0;
            o.Destroyed = true;
            foreach (var n in o.Nodes) n.Destroyed = true;
        }
        else
        {
            o.Nodes[node].Hp = 0;
            Mark(o, node);
        }
        for (int c = o.Nodes.Count - 1; c >= 0; c--)
            if (o.Nodes[c].Parent == node) Subtree(o, c, booms);
        if (node >= 0)
        {
            RootTest(o, node, booms);
            Own(o, node, booms);
        }
        else if (o.Nodes.Count == 0)
        {
            // a collider made without its nodes: the whole placement as one
            o.Collapse();
            if (o.RootExplodes && o.Explosion is { } fx) { Combat.Explode(fx, o.Centre, null); booms.Add(-1); }
            for (int i = 0; i < 8; i++) { Rand.Next(); Events.Add(new Debris(o.Centre, new Vector3(0, 15, 0))); }
        }
        o.Refresh();
    }

    private static void Mark(StaticObject o, int node)
    {
        o.Nodes[node].Destroyed = true;
        for (int c = 0; c < o.Nodes.Count; c++) if (o.Nodes[c].Parent == node) Mark(o, c);
    }

    /// <summary>A node's subtree destruction, without the HP test.</summary>
    private void Subtree(StaticObject o, int node, List<int> booms)
    {
        Mark(o, node);
        for (int c = o.Nodes.Count - 1; c >= 0; c--)
            if (o.Nodes[c].Parent == node) Subtree(o, c, booms);
        RootTest(o, node, booms);
        Own(o, node, booms);
    }

    /// <summary>
    /// A node's link is the previous sibling, or the parent for a
    /// first child, so the walk ends at the parent: the root goes when a
    /// direct child of it dies and it is not already down (measured: the
    /// hopper's CR1_LEG1, the root's second child, does it; CR1_BIN1 below it
    /// does not). Then the root's explosion at its marker.
    /// </summary>
    private void RootTest(StaticObject o, int node, List<int> booms)
    {
        if (o.Nodes[node].Parent != -1 || o.Destroyed) return;
        o.Destroyed = true;
        RootExplosion(o, booms);
    }

    /// <summary>
    /// The root's explosion block: the first 0x1000000 node's, for a structure root (class 2, 0xb, 0xc: type 3 never
    /// explodes, and a Sign- or Gate-class root has no explosion of its own).
    /// </summary>
    private void RootExplosion(StaticObject o, List<int> booms)
    {
        if (o.Marker is not { } at || o.Explosion is not { } fx || !o.RootExplodes) return;
        Combat.Explode(fx, at, null);
        booms.Add(-1);
    }

    /// <summary>A destroyed node's own explosion (its flags', not for type 3) and 8 chunks at its base, one rand() each; nothing without geometry.</summary>
    private void Own(StaticObject o, int node, List<int> booms)
    {
        var n = o.Nodes[node];
        if (!n.Damageable || n.Base is not { } at) return;
        if (n.Explosion is { } fx) { Combat.Explode(fx, at, null); booms.Add(node); }
        for (int i = 0; i < 8; i++) { Rand.Next(); Events.Add(new Debris(at, new Vector3(0, 15, 0))); }
    }
}
