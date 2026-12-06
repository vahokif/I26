using System.Numerics;
using I76.Formats.Bwd2;
using I76.Formats.Vegetation;
using I76.Sim.Math;
using I76.Sim.Vehicles;

namespace I76.Sim.Weapons;

/// <summary>
/// The restored Smoke Screen (the port's; docs/hidden-content.md §6, docs/deviations.md): a dropper whose round is a cloud
/// laid on the ground behind the car. The cloud is a sim object: a <see cref="Round"/> of <see cref="SmokeKind"/>, its
/// place on the ground, its radius by its age, its life the weapon's, drifting with the one wind the port has (the modern
/// look's breeze, <see cref="Wind"/>; the sim keeps no wind of its own, so this is a constant). What it does is deterministic
/// and never depends on what is drawn: a line from a shooter to a target that passes through a cloud, or ends in one, is
/// <see cref="Obscured"/>, and then
/// <list type="bullet">
/// <item>heat-seekers (kind 3) neither pick nor keep that target (past the smoke they may pick it again, as they pick any car in
/// their cone), radar missiles (kind 8) let it go for good, as they let a jammer go;</item>
/// <item>the 4Get-U-Not's lock does not build (in flight it keeps its target, as it keeps one through a jam);</item>
/// <item>a radar's target list (T, E, Q, prev) skips the car and drops a selected one, so turrets and guided weapons have none
/// (the radar's scope still shows the dot);</item>
/// <item>an A.I. radar (cars, helicopters, emplacements) holds no target through it, so its turrets fall off; the A.I.'s fire
/// decision fires no guided missile through it and decides the rest (guns, rockets, the EZK) at a quarter of its skill and half
/// its accuracy.</item>
/// </list>
/// A cloud's age rides in <see cref="Round.Travelled"/> (it drifts at a constant speed, so the distance is the age's
/// measure), which the snapshot already carries: a network client draws it and tests it as the server does.
/// </summary>
public sealed partial class Combat
{
    /// <summary>The cloud's ordnance kind (<see cref="CutWeapons.SmokeKind"/>).</summary>
    public const uint SmokeKind = CutWeapons.SmokeKind;

    /// <summary>A cloud's full radius (m), reached <see cref="SmokeGrow"/> s after it is laid; it starts at <see cref="SmokeStart"/> of it.</summary>
    public const float SmokeRadius = 7f, SmokeGrow = 2f, SmokeStart = 0.35f;
    /// <summary>The last seconds of a cloud's life, over which it thins away to nothing.</summary>
    public const float SmokeFade = 3f;
    /// <summary>How high the cloud's sphere is centred over the ground it lies on (m): a car's body, its turret and a low helicopter are in it.</summary>
    public const float SmokeLift = 1.5f;
    /// <summary>How fast a cloud drifts (m/s): the breeze the modern look's smoke drifts in.</summary>
    public static float SmokeDrift => Wind.Breeze;

    /// <summary>A cloud's age (s), from the distance it has drifted.</summary>
    public static float SmokeAge(Round r) => r.Travelled / SmokeDrift;

    /// <summary>
    /// A cloud's radius at an age, for a life: from <see cref="SmokeStart"/> of the full radius growing to all of it over
    /// <see cref="SmokeGrow"/> s, and down to nothing over the last <see cref="SmokeFade"/> s.
    /// </summary>
    public static float SmokeRadiusAt(float age, float life)
    {
        if (age < 0 || age >= life) return 0;
        float r = SmokeRadius * (SmokeStart + (1 - SmokeStart) * System.Math.Min(1f, age / SmokeGrow));
        return r * System.Math.Min(1f, (life - age) / SmokeFade);
    }

    /// <summary>A cloud's radius now (0 for any other round).</summary>
    public static float SmokeRadiusOf(Round r) => r.Kind == SmokeKind ? SmokeRadiusAt(SmokeAge(r), r.Def.Life == 0 ? 5f : r.Def.Life) : 0;

    /// <summary>A cloud's sphere centre: over its place on the ground.</summary>
    public static Vector3 SmokeCentre(Round r) => r.Pos + new Vector3(0, SmokeLift, 0);

    /// <summary>The clouds in the world (a network client's are the snapshot's).</summary>
    public IEnumerable<Round> Clouds()
    {
        foreach (var r in Rounds) if (r.Kind == SmokeKind) yield return r;
    }

    /// <summary>Whether the line from <paramref name="a"/> to <paramref name="b"/> passes through a cloud, or starts or ends in one.</summary>
    public bool Obscured(Vector3 a, Vector3 b)
    {
        for (int i = 0; i < Rounds.Count; i++)
        {
            var r = Rounds[i];
            if (r.Kind != SmokeKind) continue;
            float rad = SmokeRadiusOf(r);
            if (rad > 0 && SegmentNear(a, b - a, SmokeCentre(r), rad)) return true;
        }
        return false;
    }

    /// <summary>Whether smoke lies between two cars (collider centre to collider centre).</summary>
    public bool Obscured(Vehicle me, Vehicle target) => me != target && Obscured(ColliderCentre(me), ColliderCentre(target));

    /// <summary>Whether smoke hides <paramref name="target"/> from <paramref name="me"/> (only a car is ever hidden).</summary>
    private bool Obscured(Vehicle me, object? target) => target is Vehicle tv && Obscured(me, tv);

    /// <summary>
    /// The cloud's placement: under the dropper's muzzle (the car's back), on the ground cars drive on, its frame level and
    /// turned along the wind it drifts in. No rand() draws of its own beyond the common three.
    /// </summary>
    private (Vector3 Pos, Rows Rot) SmokePlace(Vector3 pos)
    {
        pos.Y = World.Ground.Query(pos.X, pos.Y, pos.Z).Height;
        var f = new Vector3(Wind.Direction.X, 0, Wind.Direction.Y);
        return (pos, new Rows(Vector3.Cross(Vector3.UnitY, f), Vector3.UnitY, f));
    }

    /// <summary>
    /// One tick of a cloud: it drifts along the wind (its frame's forward) at <see cref="SmokeDrift"/>, on the ground it
    /// passes over; its age is the distance it has drifted. Only its life running out ends it.
    /// </summary>
    private bool StepSmoke(Round r, float dt)
    {
        r.PrevPos = r.Pos;
        r.Age += dt;
        r.Settled = true;
        var p = r.Pos + r.Rot.Forward * (SmokeDrift * dt);
        p.Y = World.Ground.Query(p.X, r.Pos.Y + 2f, p.Z).Height;
        r.Pos = p;
        r.Travelled = r.Age * SmokeDrift;
        return false;
    }
}
