using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Vfs;
using I76.Sim.Damage;
using I76.Sim.Math;
using I76.Sim.Missions;
using I76.Sim.Rng;
using I76.Sim.Session;
using I76.Sim.Terrain;
using I76.Sim.Vehicles;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// A blown tyre in the attitude. The original keeps a wheel's mount (its rest height, where the wheel sits on the body)
/// apart from its tyre's radius (where it meets the ground), and a blow-out shrinks the radius alone, × 0.688: the
/// blown corner's contact sits 0.312 r higher on an unchanged mount. The attitude takes that contact for its lift and
/// its contact mask, but snaps the car to the plane through its wheels at ground − travel (no radius) whenever that
/// plane is nearer the car's up than its eased turn, so on flat ground the corner does not sag. Measured in the
/// original (Auto Melee m01, the Piranha at its spawn on flat ground at 100, the front-left tyre blown with the flflat
/// code, a fixed 36 ms step): at rest nothing moves, body or wheel; dropped 1 m onto the same ground, the car rolls up
/// to 0.095° for a few frames after the landing (the flat tyre's bump) and settles level 14 frames on. I26 kept one
/// height for both and scaled it, so the contact cancelled: the same drop held 0.003° of roll after its settle.
/// </summary>
public class BlownTyreSagTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private sealed class Flat : IGround
    {
        public (float Height, Vector3 Normal) Query(double x, double y, double z) => (0, Vector3.UnitY);
        public int SurfaceId(double x, double z) => 0;
        public Surface Surface(int id) => new(2f, 0f, 0, 0, 0);
    }

    private static Vehicle Car()
    {
        var v = new Vehicle();
        foreach (var (w, x, z) in new[] { (v.FrontRight, 0.8f, 1.4f), (v.FrontLeft, -0.8f, 1.4f), (v.RearRight, 0.8f, -1.3f), (v.RearLeft, -0.8f, -1.3f) })
        {
            w.Grip = 1f; w.Rolling = 1f; w.Offset = new Vector3(x, 0.33f, z);
            w.InitSuspension();
        }
        v.P.Wheelbase = 2.7f; v.P.Track = 1.6f;
        v.Flags = VehicleFlags.EngineOn;
        return v;
    }

    /// <summary>The body's roll in degrees, positive when the right row points down.</summary>
    private static double Roll(Vehicle v) => System.Math.Asin(-v.Rot.Right.Y) * 180 / System.Math.PI;

    [Fact]
    public void ABlowOutShrinksTheTyreAndKeepsTheMount()
    {
        var v = Car();
        var fl = v.FrontLeft;
        var mount = fl.Mount;
        Assert.True(new WheelPart(fl, 80).BlowOut());
        Assert.True(fl.Blown);
        Assert.Equal(0.33f * 0.688f, fl.Radius, 6);
        Assert.Equal(0.33f, fl.Rest);
        Assert.Equal(mount, fl.Mount);
        Assert.Equal((0.25f * 0.33f, -0.25f * 0.33f), (fl.TravelMax, fl.TravelMin));   // the travel limits stay the whole tyre's
        Assert.False(new WheelPart(fl, 80).BlowOut());   // once
        Assert.Equal(0.33f * 0.688f, fl.Radius, 6);
    }

    /// <summary>On flat ground the car stays level after its tyre blows (as the original's: the plane snap wins).</summary>
    [Fact]
    public void AtRestOnFlatGroundTheCarStaysLevel()
    {
        var step = new VehicleStep(new Flat(), new CrtRand(1));
        var v = Car();
        for (int i = 0; i < 40; i++) step.Frame(v, 0.036f, isPlayer: false);
        var (pos, rot) = (v.Pos, v.Rot);
        new WheelPart(v.FrontLeft, 80).BlowOut();
        for (int i = 0; i < 40; i++) step.Frame(v, 0.036f, isPlayer: false);
        Assert.Equal(pos.Y, v.Pos.Y, 6);
        Assert.Equal(rot.Up.Y, v.Rot.Up.Y, 6);
        Assert.Equal(0, Roll(v), 4);
    }

    /// <summary>
    /// The original's numbers: the Piranha dropped 1 m at its m01 spawn, its front-left tyre blown beforehand. Roll in
    /// degrees on the frames after the landing frame (the original's at a fixed 36 ms, frames of 73 and 74 quanta).
    /// </summary>
    [Fact]
    public void ThePiranhaDroppedOnABlownTyreRollsAsTheOriginals()
    {
        if (InstallDir is not { } dir) return;
        double[] real = [0.074, 0.095, 0.085, 0.063, 0.038, 0.018, 0.004, -0.003, -0.006, -0.006, -0.005, -0.004, -0.002, -0.001, 0];
        foreach (bool blow in new[] { false, true })
        {
            var install = new GameInstall(dir);
            var vfs = new AssetVfs(install);
            var asm = new ModelAssembler(vfs);
            var w = new MissionWorld(vfs, asm, install.FindMission("m01")!);
            var setup = MissionSetup.Build(vfs, w, asm, "vppirna1.vcf", script: false, rand: new CrtRand(1), melee: new List<string>(), seed: 1);
            setup.Melee?.Start();
            var s = new SimSession(setup, SessionOptions.SinglePlayer, SimRate.FromLabel(28));
            var v = setup.World.Player!;
            s.AddDriver(v);
            setup.World.Vehicles.RemoveAll(x => x != v);
            double a = 114 * 0.017445918;
            var rot = new Rows(new Vector3((float)System.Math.Cos(a), 0, (float)-System.Math.Sin(a)), Vector3.UnitY, new Vector3((float)System.Math.Sin(a), 0, (float)System.Math.Cos(a)));
            void Place(double y) { v.Pos = new Double3(1762.5, y, 50427.5); v.Rot = rot; v.Vel = Vector3.Zero; v.AngVel = Vector3.Zero; v.Speed = 0; }
            double ground = setup.Ground.Query(1762.5, 200, 50427.5).Height;
            Place(ground);
            for (int f = 0; f < 60; f++) s.Tick([new CarInput()]);
            float mount = v.FrontLeft.Mount.Y;
            if (blow) setup.Damage!.FlattenTyre(v, 1);
            for (int f = 0; f < 60; f++) s.Tick([new CarInput()]);
            Assert.Equal(0, Roll(v), 4);   // at rest: level, blown or not
            Assert.Equal(mount, v.FrontLeft.Mount.Y, 5);   // and the wheel on its mount (the original's wheel object stays at 0.327875)
            Place(ground + 1);
            int landed = -1;
            var roll = new List<double>();
            for (int f = 0; f < 60; f++)
            {
                bool air = (v.Flags & VehicleFlags.Airborne) != 0;
                s.Tick([new CarInput()]);
                setup.Damage?.Events.Clear();
                if (landed < 0 && f > 0 && air && (v.Flags & VehicleFlags.Airborne) == 0) landed = f;
                else if (landed >= 0) roll.Add(Roll(v));
            }
            output.WriteLine($"{(blow ? "blown" : "whole")}: landed on frame {landed}, roll after it " + string.Join(" ", roll.Take(16).Select(r => r.ToString("+0.000;-0.000;0.000"))));
            Assert.True(landed > 0, "the car landed");
            if (!blow) { Assert.All(roll, r => Assert.Equal(0, r, 4)); continue; }
            for (int i = 0; i < real.Length; i++) Assert.True(System.Math.Abs(roll[i] - real[i]) < 0.002, $"frame {i + 1} after the landing: roll {roll[i]:0.0000}°, the original's {real[i]}°");
            Assert.All(roll.Skip(real.Length), r => Assert.True(System.Math.Abs(r) < 0.002, $"roll {r:0.0000}° once settled"));   // the old single height held -0.003°
        }
    }
}
