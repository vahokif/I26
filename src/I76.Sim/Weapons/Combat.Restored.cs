using System.Numerics;
using I76.Formats.Bwd2;
using I76.Sim.Math;
using I76.Sim.Vehicles;

namespace I76.Sim.Weapons;

/// <summary>
/// A car set burning by the Unhappiness Delivery System's napalm (the port's; docs/deviations.md): it takes fire damage at a
/// rate for a while after the stream or a puddle last touched it.
/// </summary>
public sealed class Burn
{
    public required Vehicle Car { get; init; }
    /// <summary>Whose napalm it is (the kill's credit); null once that car has left the world.</summary>
    public Vehicle? Attacker;
    /// <summary>Seconds of burning left.</summary>
    public float Left;
    /// <summary>Fire damage a second (the shooter's difficulty factor in it).</summary>
    public float Rate;
    /// <summary>Damage due and not yet dealt (under a point): dealt as whole points, so the total does not depend on the tick.</summary>
    public float Owed;
    /// <summary>Where on the car it burns, in the car's frame (the first touch): the zone the fire works on.</summary>
    public Vector3 At;
}

public sealed partial class Combat
{
    /// <summary>The cars burning (the Unhappiness Delivery System), in the order they caught.</summary>
    public List<Burn> Burns { get; } = [];

    /// <summary>The Unhappiness Delivery System's stream: at most this many cross-sections (a metre apart), the others' 19.</summary>
    public const int UdsLinks = 12;
    /// <summary>A touch sets the car burning for this long; another touch starts the time again (burns do not stack).</summary>
    public const float BurnSeconds = 4f;
    /// <summary>The burn's damage a second, per point of the weapon's damage.</summary>
    public const float BurnPerDamage = 2f;
    /// <summary>A stream lays a burning puddle under its end this often while it is out.</summary>
    public const float PuddleEvery = 0.4f;
    /// <summary>A puddle burns this long.</summary>
    public const float PuddleLife = 3f;
    /// <summary>A puddle's packet on whatever stands in it, each tick, as the Fire-Dropper's drop does (a third of its 15).</summary>
    public const int PuddleDamage = 5;
    /// <summary>The stream's end lays a puddle only this near the ground (m).</summary>
    public const float PuddleReach = 2.5f;

    /// <summary>The most cross-sections a weapon's stream has.</summary>
    public static int MaxLinks(Weapon w) => RestoredWeapons.IsUds(w.Def) ? UdsLinks : 19;

    /// <summary>
    /// The Devolver's cylinder as its plate shows it: the rounds left of the burst under way, none while the cylinder reloads
    /// (the burst's delay), else a full one (or what ammunition there is).
    /// </summary>
    public static int CylinderRounds(Weapon w)
    {
        if (w.BurstLeft > 0) return w.BurstLeft;
        if (w.WaitA > 0 && w.Def.Delay > 0) return 0;
        return System.Math.Min(RestoredWeapons.Cylinder, System.Math.Max(0, w.Ammo));
    }

    /// <summary>The burn on a car, or null.</summary>
    public Burn? BurnOf(Vehicle v) => Burns.Find(b => b.Car == v);

    /// <summary>
    /// The napalm touched a car (at <paramref name="at"/>, world): it burns for <see cref="BurnSeconds"/> from now at
    /// <see cref="BurnPerDamage"/> × the weapon's damage a second. A car already burning starts its time again and takes the
    /// latest shooter and the higher rate; its place on the car stays.
    /// </summary>
    public void Ignite(Vehicle v, Vehicle shooter, int damage, Vector3 at)
    {
        if (_cosmetic || v.Wreck || v.IsEmplacement || IsDead(v)) return;
        float rate = damage * BurnPerDamage * DifficultyFactor(shooter);
        if (BurnOf(v) is { } b)
        {
            b.Left = BurnSeconds;
            b.Attacker = shooter;
            b.Rate = MathF.Max(b.Rate, rate);
            return;
        }
        Burns.Add(new Burn { Car = v, Attacker = shooter, Left = BurnSeconds, Rate = rate, At = Local(v, at) });
    }

    /// <summary>
    /// Each tick, each burn: the damage due (rate × dt, carried over in fractions) as one fire packet at its place on the car
    /// when a whole point is due; out when its time is up or the car is wrecked or gone.
    /// </summary>
    private void BurnFrame(float dt)
    {
        for (int i = Burns.Count - 1; i >= 0; i--)
        {
            var b = Burns[i];
            if (!World.Vehicles.Contains(b.Car) || b.Car.Wreck || IsDead(b.Car)) { Burns.RemoveAt(i); continue; }
            if (b.Attacker is { } a && !World.Vehicles.Contains(a)) b.Attacker = null;
            float step = MathF.Min(dt, b.Left);
            b.Left -= dt;
            b.Owed += b.Rate * step;
            int due = (int)b.Owed;
            if (due > 0)
            {
                b.Owed -= due;
                var p = new DamagePacket { Attacker = b.Attacker, Mask = 4, Kind = I76.Sim.Damage.DamageKind.Flame };
                p.Ch[2] = due;
                Damage?.Apply(b.Car, p, b.At);
            }
            if (b.Left <= 0) Burns.RemoveAt(i);
        }
    }

    /// <summary>
    /// After an Unhappiness Delivery System's stream is built: every <see cref="PuddleEvery"/> s of its life a puddle of burning
    /// napalm (a fire drop, kind 0x11, with the weapon's ordnance) where the stream comes down: where it first runs into the
    /// ground (a slope, a bank), else on the ground under its end when that is within <see cref="PuddleReach"/> of it; it burns
    /// <see cref="PuddleLife"/> s.
    /// </summary>
    private void UdsPuddles(Flame f, float dt)
    {
        if (_cosmetic || !RestoredWeapons.IsUds(f.Weapon.Def) || f.Weapon.Def.Ordnance is not { } ord) return;
        f.Puddle += dt;
        if (f.Puddle < PuddleEvery) return;
        f.Puddle -= PuddleEvery;
        // where the stream comes down: its first cross-section at or under the ground (into a slope or a bank), else its end
        var end = f.PrevEnd;
        for (int i = 1; i < f.Count; i++)
        {
            var c = (f.Cross[i * 3] + f.Cross[i * 3 + 1] + f.Cross[i * 3 + 2]) / 3f;
            if (c.Y <= World.Ground.Query(c.X, c.Y, c.Z).Height) { end = c; break; }
        }
        var (h, n) = World.Ground.Query(end.X, end.Y, end.Z);
        if (end.Y - h > PuddleReach) return;
        var pos = new Vector3(end.X, h + 0.0001f, end.Z);
        var fwd = f.Owner.Rot.Forward - n * Vector3.Dot(f.Owner.Rot.Forward, n);
        if (fwd.LengthSquared() < 1e-6f) fwd = Vector3.Cross(Vector3.UnitX, n);
        fwd = Vector3.Normalize(fwd);
        Rounds.Add(new Round
        {
            Kind = 0x11, Shooter = f.Owner, Def = f.Weapon.Def, Ord = ord, Pos = pos, PrevPos = pos, Rot = new Rows(Vector3.Cross(n, fwd), n, fwd),
            LocalVel = Vector3.Zero, Life = PuddleLife, Count = 1, Damage = PuddleDamage,
        });
    }
}
