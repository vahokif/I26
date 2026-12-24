using System.Numerics;
using I76.Formats;
using I76.Sim.Math;

namespace I76.Sim.Vehicles;

/// <summary>
/// The Reindeer Dust special's flight (the port's Christmas special, docs/hidden-content.md §7): while <see cref="VehicleFlags.Weightless"/> is on, gravity
/// leaves the car alone and its driver flies it with the controls he has: throttle and brake along the nose by the car's own engine (so its top speed is about the
/// car's), steering turns it, the handbrake climbs, and with the brake sinks. It needs no state but the flag: height, speed and attitude are the car's own.
/// </summary>
public sealed partial class VehicleStep
{
    /// <summary>How high above the ground under it a car may fly, how near it comes, and how fast it climbs and sinks at the most (metres, metres a second).</summary>
    public const float FlyCeiling = 60f, FlyFloor = 1.6f, FlyClimb = 11f;
    /// <summary>The turn at full lock, radians a second.</summary>
    public const float FlyTurn = 1.25f;
    private const float FlyPush = 10f, FlyBrake = 14f, FlyMaxSpeed = 75f;

    /// <summary>One substep of a flying car; the flag is on and the car alive.</summary>
    private void Fly(Vehicle v, float dt)
    {
        // no vector is held across a call here, only numbers: .NET 8's ARM64 code can lose a vector's z there (tools/arm64-vector-check.py)
        float px = (float)v.Pos.X, py = (float)v.Pos.Y, pz = (float)v.Pos.Z;
        var vel = v.Vel;
        if (!float.IsFinite(vel.X + vel.Y + vel.Z)) vel = Vector3.Zero;
        var fwd = Level(v.Rot.Forward, v.Rot.Up);
        float fx = fwd.X, fz = fwd.Z, vy = vel.Y;   // (level: its right is (fz, 0, -fx))

        // ahead: the engine as on the road, without the tyres' grip; the brake; the air. Sideways drift dies away
        float ahead = vel.X * fx + vel.Z * fz, across = vel.X * fz - vel.Z * fx;
        bool lift = v.Handbrake != 0;
        float throttle = lift && v.Throttle < 0 ? 0 : v.Throttle;
        if (throttle > 0 && (v.Flags & VehicleFlags.EngineOn) != 0 && v.GearLever is not (0 or 2))
        {
            // (the engine's best power less a fifth, and no more push than good tyres would give: no gears to run up through)
            float push = 0.8f * v.Engine.PeakForce * v.Engine.Damage * v.P.DriveScale * v.P.EngineScale * ((v.Flags & VehicleFlags.TurboDrive) != 0 ? 5 : 1) * (v.Speed > 1 ? v.InvSpeed : 1);
            ahead += MathF.Min(push, FlyPush) * throttle * v.Gear * dt;
        }
        else if (throttle < 0) ahead = Toward(ahead, 0, FlyBrake * -throttle * dt);
        // (coasting it slows gently; under power the air's drag alone, as on the road)
        ahead -= ahead * ((throttle > 0 ? 0.01f : 0.12f) + v.P.Drag * 0.1f * MathF.Abs(ahead)) * dt;
        ahead = System.Math.Clamp(ahead, -FlyMaxSpeed, FlyMaxSpeed);
        across -= across * MathF.Min(1, 2.2f * dt);

        // up and down: held where it is but for the driver's word, never into the ground here or just ahead, never past the ceiling
        float vx = fx * ahead + fz * across, vz = fz * ahead - fx * across;
        float here = ground.Query(px, py, pz).Height;
        float below = MathF.Max(here, ground.Query(px + vx * 0.7f, py, pz + vz * 0.7f).Height);
        float climb = !lift ? 0 : v.Throttle < -0.1f ? -FlyClimb : FlyClimb;
        climb = MathF.Max(climb, (below + FlyFloor - py) * 2.5f);
        climb = MathF.Min(climb, (here + FlyCeiling - py) * 1.5f);
        climb = System.Math.Clamp(climb, -FlyClimb, FlyClimb * 2);
        float up = vy + (climb - vy) * MathF.Min(1, 3f * dt);

        vy = up;
        px += vx * dt; py += vy * dt; pz += vz * dt;
        float g = ground.Query(px, py, pz).Height;
        if (py < g + 0.3f) { py = g + 0.3f; vy = MathF.Max(vy, 0); }

        // the attitude: a knock's spin dies away as the car comes level, banked into its turn and its nose with the climb
        float turn = Ease(v.AngVel.Y, System.Math.Clamp(v.Steer, -1f, 1f) * FlyTurn, 4f * dt);
        var spin = new Vector3(v.AngVel.X, 0, v.AngVel.Z);
        spin -= spin * MathF.Min(1, 3.5f * dt);
        v.AngVel = new Vector3(Bound(spin.X, 2f), Bound(turn, 3f), Bound(spin.Z, 2f));
        var rot = Rotate(v.Rot, v.AngVel, dt);
        fwd = Level(rot.Forward, rot.Up);
        var right = Vector3.Cross(Vector3.UnitY, fwd);
        float lean = System.Math.Clamp(-turn * MathF.Abs(ahead) * 0.022f, -0.45f, 0.45f), nose = System.Math.Clamp(up / MathF.Max(12f, MathF.Abs(ahead)) * 0.6f, -0.35f, 0.35f);
        var wantFwd = Vector3.Normalize(fwd + Vector3.UnitY * nose);
        var wantUp = Vector3.Normalize(Vector3.UnitY + right * lean);
        float k = MathF.Min(1, 3f * dt);
        var newUp = rot.Up + (wantUp - rot.Up) * k;
        // on its back the way round is over its side
        if (Vector3.Dot(rot.Up, wantUp) < -0.9f) newUp += rot.Right * (2 * k);
        var newFwd = rot.Forward + (wantFwd - rot.Forward) * k;
        v.Rot = new Rows(Vector3.Cross(newUp, newFwd), newUp, newFwd).Orthonormalized();

        v.Accel = Vector3.Zero;
        v.Vel = new Vector3(vx, vy, vz);
        v.Pos = Double3.From(new Vector3(px, py, pz));
        // what a fall from here is counted from, once the dust is off
        v.HeightAboveGround = py - g;
        v.GroundHeight = py;
        v.Speed = v.Vel.Length();
        v.Flags = (v.Flags & ~(VehicleFlags.Sliding | VehicleFlags.Blending | VehicleFlags.Settling | (VehicleFlags)0x10)) | VehicleFlags.Airborne;
        Skid(v.RearLeft, false);
        Skid(v.RearRight, false);
        foreach (var w in v.Wheels.Concat(v.MiddleWheels)) Suspension(v, w, true, 0, 0);
        // the dials and the engine's note as on the road at this speed, not a car's off its wheels
        v.Engine.Update(v.Throttle, ahead, v.Flags & ~VehicleFlags.Airborne, v.Gear < 0, v.GearLever, FrameDelta);
    }

    /// <summary>A forward row laid level; pointing straight up or down, the way the roof faces away from or to.</summary>
    private static Vector3 Level(Vector3 forward, Vector3 up)
    {
        var f = new Vector3(forward.X, 0, forward.Z);
        if (f.LengthSquared() < 1e-4f) f = new Vector3(up.X, 0, up.Z) * (forward.Y > 0 ? -1f : 1f);
        return f.LengthSquared() < 1e-8f ? Vector3.UnitZ : f / f.Length();
    }

    private static float Toward(float x, float to, float by) => MathF.Abs(to - x) <= by ? to : x + (to > x ? by : -by);

    private static float Bound(float x, float most) => float.IsFinite(x) ? System.Math.Clamp(x, -most, most) : 0;
}
