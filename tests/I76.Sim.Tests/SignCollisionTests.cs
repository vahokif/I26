using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Vfs;
using I76.Sim.Collision;
using I76.Sim.Math;
using I76.Sim.Missions;
using I76.Sim.Session;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// Road signs struck by cars, measured in the original (a training map with sh70e_1 placed with each class id, cars
/// driven straight at it at 10 u/s):
/// - placed as Struct1 (box per part), a contact the car's own mid-height probes find throws the sign and the car feels
///   nothing; one the sign's post finds, its centre height entering the car's box (a roof above it, the post off the
///   car's probes), throws the sign and throws the car back as from a wall, with its own collision damage (the Street
///   Van from +10 to −4 u/s), as the sign's callback runs before the car's;
/// - every object a car touches in one frame takes its contact;
/// - placed as a Sign, a low car whose roof passes under the board met the post in the original only now and then (the
///   board's growth of the car's box swallowed the post's centre: the Rattler 5 of 24 runs); I26 meets it every time
///   (docs/deviations.md).
/// </summary>
public class SignCollisionTests
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    /// <summary>sh70e_1's single post stands 3.385 m along the placement's x.</summary>
    private const float Post = 3.385f;

    private static (MissionSetup Setup, SimSession Session) Build(string car, params (string Name, uint Type, float X, float Z, float Yaw)[] extra)
    {
        var install = new GameInstall(InstallDir!);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var w = new MissionWorld(vfs, asm, install.Resolve("miss16", "t01.msn")!);
        foreach (var (name, type, x, z, yaw) in extra) w.Placements.Add(ClassIdTests.Place(asm, name, type, x, z, yaw));
        var setup = MissionSetup.Build(vfs, w, asm, car, script: false, rand: new I76.Sim.Rng.CrtRand(1));
        var s = new SimSession(setup);
        s.AddDriver(setup.World.Player!);
        return (setup, s);
    }

    /// <summary>
    /// A run along +z from (x, z0) as the measurement made it: put down, then held at <paramref name="speed"/> and
    /// straight until the first contact, then left alone: the first object hit, the lowest velocity along +z after it,
    /// the armour and chassis lost in the contact's tick.
    /// </summary>
    private static (string? Hit, float MinVz, int ArmourLost) Ram(MissionSetup setup, SimSession s, float x, float z0, float speed = 10, int ticks = 60)
    {
        var car = setup.World.Player!;
        var hp = car.Health!;
        car.Pos = new Double3(x, setup.Ground.BareHeight(x, z0) + 0.5f, z0);
        car.Rot = Rows.Identity; car.Vel = default; car.AngVel = default;
        for (int i = 0; i < 10; i++) s.Tick([default]);
        string? hit = null;
        float minVz = float.MaxValue;
        int lost = 0;
        for (int i = 0; i < ticks; i++)
        {
            if (hit is null)
            {
                car.Rot = Rows.Identity; car.AngVel = default;
                car.Vel = new Vector3(0, car.Vel.Y, speed); car.Speed = speed;
            }
            int before = hp.Armour.Sum() + hp.Chassis.Sum();
            bool first = hit is null;
            s.Tick([default]);
            foreach (var h in setup.World.Step.ObjectHits) if (h.Self == car) hit ??= h.Name;
            if (first && hit is not null) lost = before - hp.Armour.Sum() - hp.Chassis.Sum();   // the contact's own damage
            if (hit is not null) minVz = MathF.Min(minVz, car.Vel.Z);
        }
        return (hit, minVz, lost);
    }

    [Fact]
    public void AStruct1SignsPostOffTheVansProbesThrowsTheVanBackAndFlies()
    {
        if (InstallDir is null) return;
        var (setup, s) = Build("vcvan1.vcf", ("sh70e_1", 2u, 4035, 36660, 0));
        var sign = ClassIdTests.At(setup, "sh70e_1", 4038, 36660);
        var van = setup.World.Player!;
        Assert.Equal(2.118f, van.BoxY[3], 3);
        // the post 0.5 m right of the van's middle: none of its probes (corners, middles) on it, its centre (1.5 m up) under the roof
        var r = Ram(setup, s, 4035 + Post + 0.5f, 36645);
        Assert.Equal("sh70e_1", r.Hit);
        Assert.True(sign.Knocked);
        Assert.True(r.MinVz < -2f, $"not thrown back: {r.MinVz}");
        Assert.True(r.ArmourLost > 0, "no collision damage");
    }

    [Fact]
    public void AStruct1SignsPostOnTheCarsMiddleProbeFliesAndTheCarFeelsNothing()
    {
        if (InstallDir is null) return;
        var (setup, s) = Build("vcvan1.vcf", ("sh70e_1", 2u, 4035, 36660, 0));
        var sign = ClassIdTests.At(setup, "sh70e_1", 4038, 36660);
        var r = Ram(setup, s, 4035 + Post, 36645);
        Assert.Equal("sh70e_1", r.Hit);
        Assert.True(sign.Knocked);
        Assert.True(r.MinVz > 5f, $"slowed: {r.MinVz}");
        Assert.Equal(0, r.ArmourLost);
    }

    /// <summary>Two Struct1 signs side by side, both posts across the van's front: both fly in the same frame.</summary>
    [Fact]
    public void TwoSignsTouchedInOneFrameBothTakeTheirContact()
    {
        if (InstallDir is null) return;
        var (setup, s) = Build("vcvan1.vcf", ("sh70e_1", 2u, 4035, 36660, 0), ("sh70e_1", 2u, 4036.2f, 36660, 0));
        var a = ClassIdTests.At(setup, "sh70e_1", 4035 + Post, 36660);
        var b = ClassIdTests.At(setup, "sh70e_1", 4036.2f + Post, 36660);
        Assert.NotSame(a, b);
        var van = setup.World.Player!;
        int frame = -1, aAt = -1, bAt = -1;
        van.Pos = new Double3(4035.6f + Post, setup.Ground.BareHeight(4035.6f + Post, 36645) + 0.5f, 36645);
        van.Rot = Rows.Identity;
        for (int i = 0; i < 10; i++) s.Tick([default]);
        for (int i = 0; i < 60 && (aAt < 0 || bAt < 0); i++)
        {
            van.Rot = Rows.Identity; van.AngVel = default;
            van.Vel = new Vector3(0, van.Vel.Y, 10); van.Speed = 10;
            s.Tick([default]);
            frame++;
            if (aAt < 0 && a.Knocked) aAt = frame;
            if (bAt < 0 && b.Knocked) bAt = frame;
        }
        Assert.True(aAt >= 0 && bAt >= 0, $"knocked: {aAt} {bAt}");
        Assert.Equal(aAt, bAt);
    }

    /// <summary>
    /// Deviation: the Rattler (roof 1.22) placed straight at sh70e_1's post, the sign placed as a Sign, at 10 u/s from
    /// twelve start points a twelfth of a tick's travel apart: the post is met every time.
    /// </summary>
    [Fact]
    public void ALowCarMeetsAHighwaySignsPostEveryTime()
    {
        if (InstallDir is null) return;
        float[] xs = [3960, 3985, 4010, 4035, 4060, 4085];
        var signs = xs.SelectMany(x => new[] { ("sh70e_1", 4u, x, 36660f, 0f), ("sh70e_1", 4u, x, 36700f, 0f) }).ToArray();
        var (setup, s) = Build("vfratlr1.vcf", signs);
        var rattler = setup.World.Player!;
        Assert.Equal(1.219f, rattler.BoxY[3], 3);
        float step = 10 * 102 / 2048f;
        int k = 0, met = 0;
        foreach (var (_, _, x, z, _) in signs)
        {
            var sign = ClassIdTests.At(setup, "sh70e_1", x + Post, z);
            var (hit, _, _) = Ram(setup, s, x + Post, z - 14 - step * k++ / signs.Length);
            if (hit == "sh70e_1" && sign.Knocked) met++;
        }
        Assert.Equal(signs.Length, met);
    }

}
