using System.Numerics;
using I76.Formats.Bwd2;
using I76.Sim.Collision;
using I76.Sim.Math;
using I76.Sim.Vehicles;

namespace I76.Sim.Weapons;

/// <summary>
/// The Craterizer (the port's, from the PARTS CATALOG's "Call !" dropper; <see cref="CutWeapons"/>, docs/deviations.md): a timed
/// bomb. Dropped behind the car it falls and settles as a mine does (kind 0x13, start speed 5) and sets nothing off; when its fuse
/// (the round's life) runs out it blows: damage and a push by distance on everything within <see cref="BlastReach"/>, the other
/// bombs near it set off, and a crater stamped in the ground (<see cref="Terrain.Craters"/>), unless it lay on a deck or by a
/// structure, where the blast leaves a scorch alone. A round or a blast that meets a bomb sets it off at once.
/// <para>
/// The views and a network client hear of it by one <see cref="Impact"/> of kind 0x13: Hit is the crater's centre (sent as exact
/// floats), N's y 1 if a crater was made there and 0 if not; the client stamps the same crater (ClientWorld).
/// </para>
/// </summary>
public sealed partial class Combat
{
    /// <summary>The Craterizer's round kind (<see cref="CutWeapons.CraterizerKind"/>).</summary>
    public const uint CraterKind = CutWeapons.CraterizerKind;

    /// <summary>The crater: its lip's radius, the bowl's depth and the rim's height, metres.</summary>
    public const float CraterRadius = 5.5f, CraterDepth = 1.5f, CraterRim = 0.35f;
    /// <summary>The blast's reach (damage and push fall to nothing there), metres; the other bombs within half of it go off too.</summary>
    public const float BlastReach = 20f;
    /// <summary>The push at the blast's centre: m/s outward and upward (less with distance).</summary>
    public const float BlastPush = 11f, BlastLift = 7f;
    /// <summary>A bomb set off by a round or another blast goes off this long after (a chain ripples).</summary>
    public const float ChainDelay = 0.15f;
    /// <summary>Whether any Craterizer bomb lies about this tick (the rounds' paths test them only then).</summary>
    private bool _bombsOut;

    /// <summary>A bomb's sphere for the rounds that hit it, and its centre's height over where it lies.</summary>
    public const float BombRadius = 0.5f, BombLift = 0.25f;

    /// <summary>
    /// The crater's rule (shared with a network client, which stamps what the server's impact says): made with
    /// <paramref name="made"/>, at the impact's point.
    /// </summary>
    public static Terrain.Crater? StampCrater(Terrain.Craters? craters, Vector3 at, bool made) =>
        made && craters is not null ? craters.Add(at.X, at.Z, CraterRadius, CraterDepth, CraterRim) : null;

    /// <summary>
    /// Whether a crater may be made at <paramref name="at"/> (a bomb lying there): not on a drive-on surface over the terrain (a
    /// ramp, a bridge or road deck, a structure's roof), not where a drive-on structure's or a building's outline comes within the
    /// crater's reach (its rim's foot), and only on a ground that has a heightfield.
    /// </summary>
    public bool CraterAllowed(Vector3 at)
    {
        if (World.Craters is null) return false;
        var g = World.Ground;
        if (g.Query(at.X, at.Y + 0.5f, at.Z).Height > g.BareHeight(at.X, at.Z) + 0.3f) return false;
        if (g is not IHasStatics hs) return true;
        float reach = CraterRadius * Terrain.Craters.Outer;
        foreach (var o in hs.World.Objects)
        {
            if (o.Destroyed && o.Surfaces.Count == 0) continue;
            // a drive-on piece (a ramp, a bridge, a road piece) or a building; signs, posts and plants are blown about, not kept
            bool holds = o.Surfaces.Count > 0 || (!o.SignPlacement && o.Type != 4 && o.Vehicle is null && o.Radius > 2f);
            if (!holds) continue;
            float dx = o.Centre.X - at.X, dz = o.Centre.Z - at.Z, r = o.Radius + reach;
            if (dx * dx + dz * dz < r * r) return false;
        }
        return true;
    }

    /// <summary>The bomb goes off where it lies (its fuse out): the crater, the impact the views and clients take, the blast.</summary>
    private void Craterize(Round r)
    {
        var at = r.Pos;
        bool made = CraterAllowed(at);
        StampCrater(World.Craters, at, made);
        Events.Add(new Impact(r.Ord.ImpactXdf[0], r.Ord.ImpactWav[0], at, null, CraterKind, at, new Vector3(0, made ? 1 : 0, 0), new Vector3(0, -1, 0)));
        Blast(r, at);
        if (made) Resettle(at);
    }

    /// <summary>
    /// The blast: every car (not a wreck or an emplacement) and structure whose collider comes within <see cref="BlastReach"/> takes
    /// the round's damage (×the shooter's factor) on the explosive channel, times (1 − d/reach)² by the distance d from the blast to
    /// its collider's surface; each car is pushed away and up by (1 − d/reach) of <see cref="BlastPush"/> and <see cref="BlastLift"/>,
    /// and spun by the side it was caught on. The other bombs within half the reach go off a moment later.
    /// </summary>
    private void Blast(Round r, Vector3 at)
    {
        float full = r.Damage * PlayerMult(r);
        foreach (var v in World.Vehicles)
        {
            if (v.Wreck || v.IsEmplacement) continue;
            var (c, vr) = Collider(v);
            float d = MathF.Max(0, Vector3.Distance(c, at) - vr);
            if (d >= BlastReach) continue;
            float k = 1 - d / BlastReach;
            int dmg = (int)(full * k * k);
            if (Sink is { } sink && dmg > 0)
            {
                var p = new DamagePacket { Attacker = r.Shooter, Mask = 2, Kind = I76.Sim.Damage.DamageKind.Explosion };
                p.Ch[1] = dmg;
                sink.Apply(v, p, SplashPoint(c, vr, at));
            }
            if (!v.IsHeli) Push(v, at, k);
        }
        if (World.Ground is IHasStatics hs && Sink is { } ss)
            foreach (var o in hs.World.Objects)
            {
                if (o.Thrown || o.Destroyed && o.Type != 4) continue;
                float rad = o.BoundRadius > 0 ? o.BoundRadius : o.Radius;
                float d = MathF.Max(0, Vector3.Distance(o.Centre, at) - rad);
                if (d >= BlastReach) continue;
                float k = 1 - d / BlastReach;
                int dmg = (int)(full * k * k);
                if (dmg <= 0) continue;
                var p = new DamagePacket { Attacker = r.Shooter, Mask = 2, Kind = I76.Sim.Damage.DamageKind.Explosion };
                p.Ch[1] = dmg;
                ss.Apply(o, p, SplashPoint(o.Centre, rad, at), -1);
            }
        SetOffBombs(at, BlastReach * 0.5f, r);
    }

    /// <summary>A car caught by a blast: thrown away from it and up, and spun by the quarter it was caught under, by <paramref name="k"/>.</summary>
    private static void Push(Vehicle v, Vector3 at, float k)
    {
        var p = v.Pos.ToVector3();
        var away = new Vector3(p.X - at.X, 0, p.Z - at.Z);
        away = away.LengthSquared() > 1e-6f ? Vector3.Normalize(away) : Vector3.UnitZ;
        v.Vel += away * (BlastPush * k);
        v.Vel.Y = MathF.Min(v.Vel.Y + BlastLift * k, 20f);
        var l = v.Rot.ToLocal(at - p);
        // the near side lifts: a blast on the right rolls the car to its left, one ahead pitches it back
        v.AngVel += new Vector3(l.Z > 0 ? -0.6f * k : 0.6f * k, 0, l.X > 0 ? 0.8f * k : -0.8f * k);
        v.Speed = v.Vel.Length();
        v.Flags |= VehicleFlags.Airborne;
    }

    /// <summary>Every Craterizer bomb within <paramref name="reach"/> of a blast (but <paramref name="self"/>) goes off <see cref="ChainDelay"/> later.</summary>
    private void SetOffBombs(Vector3 at, float reach, Round? self = null)
    {
        if (_cosmetic) return;
        foreach (var b in Rounds)
            if (b.Kind == CraterKind && b != self && b.Life > ChainDelay && Vector3.DistanceSquared(b.Pos, at) < reach * reach) b.Life = ChainDelay;
    }

    /// <summary>
    /// A round's path (from p0 along d, t in [0, 1]) against the Craterizer bombs lying about: the earliest it enters before
    /// <paramref name="best"/>, which it lowers. The shooter's own just-dropped bombs are skipped for their first second.
    /// </summary>
    private Round? BombOnPath(Round shot, Vector3 p0, Vector3 d, ref float best)
    {
        Round? hit = null;
        float dd = Vector3.Dot(d, d);
        if (dd < 1e-12f) return null;
        foreach (var b in Rounds)
        {
            if (b.Kind != CraterKind || b == shot || (b.Shooter == shot.Shooter && b.Age < 1f)) continue;
            var c = b.Pos + b.Rot.Up * BombLift;
            var m = p0 - c;
            float bq = Vector3.Dot(m, d), cq = Vector3.Dot(m, m) - BombRadius * BombRadius;
            if (cq > 0 && bq > 0) continue;
            float disc = bq * bq - dd * cq;
            if (disc < 0) continue;
            float t = MathF.Max(0, (-bq - MathF.Sqrt(disc)) / dd);
            if (t > 1 || t >= best) continue;
            best = t; hit = b;
        }
        return hit;
    }

    /// <summary>The rounds lying on the ground near a new crater (mines, Blox, slicks, bombs) put back on it.</summary>
    private void Resettle(Vector3 at)
    {
        float reach = CraterRadius * Terrain.Craters.Outer + 1;
        foreach (var r in Rounds)
        {
            if (r.Kind is not (0xc or 0xe or 0xf or 0x10 or 0x11 or CraterKind or 0x16)) continue;
            if (r.Kind is 0xf or 0x10 or CraterKind or 0x16 && !r.Settled) continue;
            float dx = r.Pos.X - at.X, dz = r.Pos.Z - at.Z;
            if (dx * dx + dz * dz > reach * reach) continue;
            var (h, n) = World.Ground.Query(r.Pos.X, r.Pos.Y, r.Pos.Z);
            r.Pos.Y = r.Kind is 0xc or 0xe or 0x11 ? h + 0.0001f : h;
            var f = r.Rot.Forward - n * Vector3.Dot(r.Rot.Forward, n);
            if (f.LengthSquared() < 1e-6f) f = Vector3.Cross(Vector3.UnitX, n);
            f = Vector3.Normalize(f);
            r.Rot = new Rows(Vector3.Cross(n, f), n, f);
            r.PrevPos = r.Pos;
        }
    }
}
