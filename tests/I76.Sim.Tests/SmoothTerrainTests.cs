using I76.Formats.Assembly;
using I76.Formats.Vfs;
using I76.Sim.Missions;
using I76.Sim.Session;
using I76.Sim.Terrain;
using I76.Sim.Vehicles;
using Xunit;
using Xunit.Abstractions;

namespace I76.Sim.Tests;

/// <summary>
/// Smooth Terrain (docs/deviations.md): off, the ground is the original's heightfield to the bit; on, every height and normal
/// the simulation asks of the terrain is the modern look's drawn triangles (DrawnGround), the cars stand on them, a snapshot carries
/// the rule, and a game on it replays tick for tick.
/// </summary>
public class SmoothTerrainTests(ITestOutputHelper output)
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static (MissionSetup Setup, MissionWorld World) Build(string mission, bool smooth, IReadOnlyList<string>? melee = null, MeleeRules? rules = null)
    {
        var install = new GameInstall(InstallDir!);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var w = new MissionWorld(vfs, asm, install.Resolve("miss16", mission + ".msn")!);
        return (MissionSetup.Build(vfs, w, asm, melee: melee, meleeRules: rules, seed: 7, smoothTerrain: smooth), w);
    }

    private static TerrainGround Terrain(MissionSetup s) => SimWorld.TerrainOf(s.World.Ground)!;

    [Fact]
    public void OffTheGroundIsTheOriginalsToTheBit()
    {
        if (InstallDir is null) return;
        var (setup, w) = Build("m13", smooth: false);
        var t = Terrain(setup);
        Assert.False(setup.World.SmoothTerrain);
        Assert.False(t.Smooth);
        Assert.Null(t.Drawn);
        var bare = new TerrainGround(w.Terrain, new Surface[8], w.Outside);
        var rng = new Random(2);
        var p = setup.World.Player!.Pos;
        for (int k = 0; k < 5000; k++)
        {
            double x = p.X + (rng.NextDouble() - 0.5) * 2000, z = p.Z + (rng.NextDouble() - 0.5) * 2000;
            Assert.Equal(bare.Height(x, z), t.Height(x, z));
            Assert.Equal(bare.Normal(x, z), t.Normal(x, z));
        }
    }

    /// <summary>
    /// On, the terrain's height and normal are the drawn ground's grid's (at random points about M13's spawn pit, whose canyon walls the
    /// modern look moves furthest), the car starts standing on it, and it is not the heightfield there.
    /// </summary>
    [Fact]
    public void OnTheCarsStandOnTheDrawnGround()
    {
        if (InstallDir is null) return;
        var (setup, w) = Build("m13", smooth: true);
        var t = Terrain(setup);
        Assert.True(setup.World.SmoothTerrain);
        // the drawn ground as integers (GroundGrid: docs/multiplayer.md "The ground"), not the float pages
        var drawn = t.Grid!;
        Assert.Null(t.Drawn);
        var bare = new TerrainGround(w.Terrain, new Surface[8], w.Outside);
        var rng = new Random(4);
        var p = setup.World.Player!.Pos;
        double far = 0;
        for (int k = 0; k < 5000; k++)
        {
            double x = p.X + (rng.NextDouble() - 0.5) * 300, z = p.Z + (rng.NextDouble() - 0.5) * 300;
            Assert.True(drawn.TryQuery(x, z, out float h, out var n));
            Assert.Equal(h, t.Height(x, z));
            Assert.Equal(n, t.Normal(x, z));
            Assert.Equal((h, n), setup.World.Ground.Query(x, -1000, z));   // under any structure
            far = System.Math.Max(far, System.Math.Abs(h - bare.Height(x, z)));
        }
        output.WriteLine($"m13: drawn ground up to {far:0.00} m off the heightfield within 150 m of the spawn");
        Assert.True(far > 1, "the drawn ground differs from the heightfield on the canyon's walls");
        var car = setup.World.Player!;
        Assert.True(drawn.TryQuery(car.Pos.X, car.Pos.Z, out float ch, out _));
        Assert.Equal(ch, (float)car.Pos.Y, 3);
        // and back off: the original's at once
        setup.World.SmoothTerrain = false;
        Assert.Equal(bare.Height(p.X + 40, p.Z + 25), t.Height(p.X + 40, p.Z + 25));
    }

    /// <summary>
    /// A Craterizer's crater is in the ground the cars stand on with Smooth Terrain (the grid's height and normal with the crater on top,
    /// Query through the mission's ground as Height and Normal), deepest in its middle, nothing past its foot; and back to the grid's
    /// own once it is gone; a savestate carries it.
    /// </summary>
    [Fact]
    public void ACraterIsInTheGridsGround()
    {
        if (InstallDir is null) return;
        var (setup, _) = Build("t01", smooth: true);
        var t = Terrain(setup);
        var grid = t.Grid!;
        var p = setup.World.Player!.Pos;
        double x = p.X + 12.3, z = p.Z + 20.6;
        Assert.True(grid.TryQuery(x, z, out float h0, out var n0));
        Assert.True(grid.TryQuery(x + 3, z, out float hs, out var ns));
        float far = t.Height(x + 40, z);
        Assert.Equal((h0, n0), setup.World.Ground.Query(x, h0 + 0.5, z));
        var c = I76.Sim.Weapons.Combat.StampCrater(setup.World.Craters, new System.Numerics.Vector3((float)x, h0, (float)z), true);
        Assert.NotNull(c);
        Assert.Same(t.Craters, setup.World.Craters);
        var (h1, n1) = setup.World.Ground.Query(x, h0 + 0.5, z);
        Assert.Equal(h0 - I76.Sim.Weapons.Combat.CraterDepth, h1, 3);
        Assert.Equal(h1, t.Height(x, z));
        Assert.Equal(h1, setup.World.Ground.BareHeight(x, z));
        Assert.Equal(far, t.Height(x + 40, z));
        // the bowl's side leans toward the middle
        var side = setup.World.Ground.Query(x + 3, hs + 0.5, z).Normal;
        Assert.True(side.X < ns.X - 0.2f, $"{side} against {ns}");
        Assert.Equal(side, t.Normal(x + 3, z));
        output.WriteLine($"t01 grid {h0:0.000} -> {h1:0.000}, side normal {ns} -> {side}");
        // a savestate carries it onto a fresh build's grid
        var snap = new SimSession(setup).Snapshot();
        var (fresh, _) = Build("t01", smooth: true);
        new SimSession(fresh).Restore(snap);
        Assert.Equal(setup.World.Craters!.Stamps, fresh.World.Craters!.Stamps);
        Assert.Equal((h1, n1), fresh.World.Ground.Query(x, h0 + 0.5, z));
        setup.World.Craters!.Clear();
        Assert.Equal((h0, n0), setup.World.Ground.Query(x, h0 + 0.5, z));
    }

    private static readonly MeleeRules Network = new() { Network = true };

    private static (SimSession Session, MissionSetup Setup) Melee(bool smooth)
    {
        var (setup, _) = Build("m13", smooth, ["vppirna1.vcf", "vcgcour1.vcf"], Network);
        var game = setup.Melee!;
        game.AddPlayer("valepre1.vcf", "p0");
        game.AddPlayer("vppirna1.vcf", "p1");
        game.Start();
        var s = new SimSession(setup, SessionOptions.Network);
        foreach (var pl in game.Players) s.AddDriver(pl.Car);
        return (s, setup);
    }

    private static CarInput Keys(int t, int who)
    {
        var b = CarButtons.None;
        int u = t + who * 97;
        if (u % 400 < 330) b |= CarButtons.ThrottleUp;
        if (u % 250 is > 60 and < 110) b |= who == 0 ? CarButtons.SteerLeft : CarButtons.SteerRight;
        if (u % 120 < 50) b |= CarButtons.Fire;
        return new CarInput { Buttons = b, Steer = 0, Throttle = 25000 };
    }

    /// <summary>
    /// The game's default is on, the simulation's is not: a mission built without the rule (the headless tools, an older caller) is on the
    /// original's ground, and its snapshot says off, so a savestate never made with the rule reads as off.
    /// </summary>
    [Fact]
    public void ABuildWithoutTheRuleIsOff()
    {
        if (InstallDir is null) return;
        var install = new GameInstall(InstallDir);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var setup = MissionSetup.Build(vfs, new MissionWorld(vfs, asm, install.Resolve("miss16", "a01.msn")!), asm, seed: 7);
        Assert.False(setup.World.SmoothTerrain);
        Assert.False(I76.Sim.Save.SnapshotHeader.Read(new SimSession(setup).Snapshot()).SmoothTerrain);
    }

    /// <summary>
    /// A snapshot's header says its rule (format 20), so the game builds the mission's drawing for it (the smoothed terrain or the classic
    /// one) before restoring the body, which carries it too.
    /// </summary>
    [Fact]
    public void TheHeaderSaysTheRule()
    {
        if (InstallDir is null) return;
        foreach (bool smooth in new[] { false, true })
        {
            var (setup, _) = Build("a01", smooth);
            var snap = new SimSession(setup).Snapshot();
            Assert.Equal(smooth, I76.Sim.Save.SnapshotHeader.Read(snap).SmoothTerrain);
        }
    }

    /// <summary>
    /// A network melee on M13 with the rule on: two scripted humans and two AI cars for 30 s hash the same tick for tick when the
    /// inputs are played again on a fresh build; a snapshot taken half way, restored into a session built with the rule off, turns
    /// it back on and goes on exactly as the first did. The cars meet the drawn ground (their wheels' ground is off the heightfield's).
    /// </summary>
    [Fact]
    public void AGameOnTheDrawnGroundReplaysTickForTick()
    {
        if (InstallDir is null) return;
        int ticks = (int)(30 / SimRate.Default.TickSeconds), half = ticks / 2;
        var (a, sa) = Melee(smooth: true);
        var bare = new TerrainGround(Terrain(sa).Tiles, new Surface[8], Terrain(sa).Outside);
        var hashes = new List<ulong>();
        byte[]? snap = null;
        double off = 0;
        for (int t = 0; t < ticks; t++)
        {
            if (t == half) snap = a.Snapshot();
            a.Tick([Keys(t, 0), Keys(t, 1)]);
            sa.Combat.Events.Clear(); sa.Damage.Events.Clear();
            hashes.Add(a.StateHash());
            foreach (var v in sa.World.Vehicles)
                foreach (var wh in v.Wheels)
                    if (wh.Ground != 0) off = System.Math.Max(off, System.Math.Abs(wh.Ground - bare.Height(v.Pos.X, v.Pos.Z)));
        }
        output.WriteLine($"wheels' ground up to {off:0.00} m off the heightfield under their car");

        var (b, sb) = Melee(smooth: true);
        for (int t = 0; t < ticks; t++)
        {
            b.Tick([Keys(t, 0), Keys(t, 1)]);
            sb.Combat.Events.Clear(); sb.Damage.Events.Clear();
            Assert.True(hashes[t] == b.StateHash(), $"tick {t}: the replay diverged");
        }

        var (c, sc) = Melee(smooth: false);
        c.Restore(snap!);
        Assert.True(sc.World.SmoothTerrain);
        Assert.True(Terrain(sc).Smooth);
        for (int t = half; t < ticks; t++)
        {
            c.Tick([Keys(t, 0), Keys(t, 1)]);
            sc.Combat.Events.Clear(); sc.Damage.Events.Clear();
            Assert.True(hashes[t] == c.StateHash(), $"tick {t}: the restored game diverged");
        }
    }

    /// <summary>
    /// Driving straight at 20 m/s over level or gently rolling ground away from the roads, the body pitches and rolls no more with
    /// Smooth Terrain on than off (a tester's report: on, the car nodded up and down many times a second on flat ground). The drawn ground
    /// carried a fractal relief of up to 35 cm wherever it was gentle, cars' ground included: on T02's level plain the pitch rate was 29
    /// to 34°/s RMS where the original's ground gives 0, on M01 and A01 4 to 8 times the original's. Where a car drives the relief is
    /// gone and the ground is the samples' B-spline (the monotone cubic terraced the samples' 10 cm steps).
    /// </summary>
    [Theory]
    [InlineData("t02", 7786, 41242, 90)]     // level
    [InlineData("m01", 2289, 49397, 270)]    // nearly level
    [InlineData("m01", 1766, 50676, 225)]    // rolling: 8.6 m over 300 m
    [InlineData("a01", 1895, 48811, 270)]
    public void DrivingOnGentleGroundIsAsCalmOnAsOff(string mission, double x, double z, double heading)
    {
        if (InstallDir is null) return;
        var (offPitch, offRoll) = Cruise(mission, x, z, heading, smooth: false);
        var (onPitch, onRoll) = Cruise(mission, x, z, heading, smooth: true);
        output.WriteLine($"{mission} {x},{z}: pitch rate RMS {offPitch:0.00} off, {onPitch:0.00} on; roll {offRoll:0.00}, {onRoll:0.00} deg/s");
        Assert.True(onPitch <= offPitch + 0.25, $"pitch rate {onPitch:0.00}°/s on against {offPitch:0.00} off");
        Assert.True(onRoll <= offRoll + 0.25, $"roll rate {onRoll:0.00}°/s on against {offRoll:0.00} off");
    }

    /// <summary>The player's car alone, cruising at 20 m/s along a line through (x, z) from 60 m before it: the RMS of its pitch and roll rates (°/s) over the 250 m after.</summary>
    private static (double Pitch, double Roll) Cruise(string mission, double x, double z, double heading, bool smooth)
    {
        var install = new GameInstall(InstallDir!);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var w = new MissionWorld(vfs, asm, install.Resolve("miss16", mission + ".msn")!);
        var setup = MissionSetup.Build(vfs, w, asm, script: false, seed: 7, smoothTerrain: smooth);
        var world = setup.World;
        var v = world.Player!;
        world.Vehicles.RemoveAll(o => o != v);
        var session = new SimSession(setup);
        session.AddDriver(v);
        double a = heading * System.Math.PI / 180;
        var fwd = new System.Numerics.Vector3((float)System.Math.Sin(a), 0, (float)System.Math.Cos(a));
        double sx = x - fwd.X * 60, sz = z - fwd.Z * 60;
        v.Pos = new I76.Sim.Math.Double3(sx, world.Ground.Query(sx, 1e4, sz).Height + 0.3, sz);
        v.Rot = new I76.Sim.Math.Rows(System.Numerics.Vector3.Cross(System.Numerics.Vector3.UnitY, fwd), System.Numerics.Vector3.UnitY, fwd);
        v.Vel = fwd * 20;
        VehicleStep.PrimeWheels(v, world.Ground);
        session.FrameStarting += () =>
        {
            float signed = v.Speed * (System.Numerics.Vector3.Dot(v.Vel, v.Rot.Forward) < 0 ? -1 : 1);
            v.Throttle = System.Math.Clamp((20 - signed) * 0.6f, -1f, 0.9999f);
            // steer at the line 30 m ahead
            float along = (float)((v.Pos.X - sx) * fwd.X + (v.Pos.Z - sz) * fwd.Z);
            var aim = new System.Numerics.Vector3((float)(sx - v.Pos.X) + fwd.X * (along + 30), 0, (float)(sz - v.Pos.Z) + fwd.Z * (along + 30));
            v.Steer = System.Math.Clamp(System.Numerics.Vector3.Dot(System.Numerics.Vector3.Normalize(aim), DetNeg(v.Rot.Right)) * 3f, -1f, 1f);
        };
        var pitch = new List<double>();
        var roll = new List<double>();
        for (int t = 0; t < 400; t++)
        {
            session.Tick([new CarInput()]);
            double along = (v.Pos.X - sx) * fwd.X + (v.Pos.Z - sz) * fwd.Z;
            if (along < 60) continue;
            if (along > 310) break;
            pitch.Add(System.Math.Asin(System.Math.Clamp(v.Rot.Forward.Y, -1, 1)));
            roll.Add(System.Math.Asin(System.Math.Clamp(v.Rot.Right.Y, -1, 1)));
        }
        Assert.True(pitch.Count > 200, "the car got along the line");
        double Rms(List<double> s) => System.Math.Sqrt(Enumerable.Range(0, s.Count - 1).Average(i => System.Math.Pow((s[i + 1] - s[i]) / session.TickSeconds * 180 / System.Math.PI, 2)));
        return (Rms(pitch), Rms(roll));
    }

    private static System.Numerics.Vector3 DetNeg(System.Numerics.Vector3 v) => new(-v.X, -v.Y, -v.Z);
}
