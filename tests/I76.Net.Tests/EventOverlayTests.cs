using System.Numerics;
using I76.Server;
using I76.Sim.Damage;
using I76.Sim.Math;
using I76.Sim.Session;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

/// <summary>The observation's event overlays (ObservedOverlay): read from the sim without changing it.</summary>
public class EventOverlayTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static string? Nitro =>
        Environment.GetEnvironmentVariable("I76_NITRO_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static ObservedOverlay? Observe(MeleeHost host, Vehicle car)
    {
        host.PrepareOverlays();
        return host.ObserveOverlay(car, false);
    }

    [Fact]
    public void TheObservationShowsADeathThenARespawnForTheSameCar()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76, Port = 0 });
        var host = server.Host;
        var seat = host.Join("driver", "vppirna1.vcf", 0);
        var car = seat.Player.Car;
        ObservedCar Read() => ObservationCapture.Capture(server).Cars.Single(c => c.Id == car.NetId);
        host.Step();
        var joined = Read();
        Assert.Null(joined.Overlay?.Lifecycle);

        host.Setup.Damage.Destroy(car);
        host.Step();
        var dead = Read();
        var death = Assert.IsType<ObservedDriverLifecycle>(dead.Overlay?.Lifecycle);
        Assert.False(death.Respawn);
        Assert.False(death.Regen);
        Assert.Null(death.Cause);
        Assert.Equal(death, Read().Overlay?.Lifecycle);

        for (int i = 0; i < (int)(host.Options.RespawnDelay / host.Session.TickSeconds) + 10; i++) host.Step();
        Assert.Null(host.Game.RequestRespawn(seat.Player));
        for (int i = 0; i < 20 && car.NetGeneration == dead.Generation; i++) host.Step();
        var returned = Read();
        Assert.NotEqual(dead.Generation, returned.Generation);
        Assert.False(returned.Wreck);
        var respawn = Assert.IsType<ObservedDriverLifecycle>(returned.Overlay?.Lifecycle);
        Assert.True(respawn.Respawn);
        Assert.False(respawn.Regen);
        Assert.True(respawn.At >= death.At);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KillCueFollowsTheDriversCredit(bool selfInflicted)
    {
        var install = HostTests.InstallDir; if (install is null) return;
        var host = new MeleeHost(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76 });
        var killer = host.Join("killer", "vppirna1.vcf", 0);
        var victim = host.Join("victim", "vppirna1.vcf", 0);
        host.Step();
        var car = victim.Player.Car;
        // rounds until the car dies: the killing one carries the credit
        for (int i = 0; i < 500 && !DamageModel.IsDead(car); i++)
        {
            var hit = new DamagePacket { Attacker = selfInflicted ? car : killer.Player.Car, Mask = 1, Kind = DamageKind.Round };
            hit.Ch[0] = 200;
            host.Setup.Damage.Apply(car, hit, Vector3.Zero);
        }

        Assert.True(DamageModel.IsDead(car));
        Assert.Equal(selfInflicted ? 0 : 1, killer.Tally.Kills);
        Assert.Equal(1, victim.Tally.Deaths);
        Assert.Equal(!selfInflicted, Observe(host, killer.Player.Car)?.KillAt is not null);
        Assert.Null(Observe(host, car)?.KillAt);
    }

    [Theory]
    [InlineData(false, "fall")]
    [InlineData(true, "rollover")]
    public void DeathCueUsesTheFatalPhysicsBranch(bool rollover, string cause)
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76, Port = 0 });
        var host = server.Host;
        var car = host.Join("driver", "vppirna1.vcf", 0).Player.Car;
        host.Step();
        if (rollover)
        {
            car.Rot = new Rows(-Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ);
            car.GroundNormal = Vector3.UnitY;
            car.AngVel = Vector3.Zero;
            car.Flags &= ~(VehicleFlags.Airborne | VehicleFlags.JustLanded);
            host.Setup.World.Step.Step(car, (float)host.Session.TickSeconds, true);
        }
        else host.Setup.Damage.FallKill(car);
        host.Step();
        var observed = ObservationCapture.Capture(server).Cars.Single(c => c.Id == car.NetId);
        var cue = Assert.IsType<ObservedDriverLifecycle>(observed.Overlay?.Lifecycle);
        Assert.Equal(cause, cue.Cause);
        Assert.False(cue.Respawn);
        Assert.False(cue.Regen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UprightCueRequiresASuccessfulReset(bool allowed)
    {
        var install = HostTests.InstallDir; if (install is null) return;
        var host = new MeleeHost(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76, AllowCarReset = allowed });
        var driver = host.Join("driver", "vppirna1.vcf", 0);
        var car = driver.Player.Car;
        int generation = car.NetGeneration;
        driver.Inputs.Add(new InputMessage(1, [new CarInput { Commands = CarCommands.ResetUpright }]));
        host.Step();
        Assert.Equal(allowed, car.NetGeneration != generation);
        Assert.Equal(allowed, Observe(host, car)?.UprightAt is not null);
        Assert.Null(Observe(host, car)?.Lifecycle);

        host.Setup.Damage.Destroy(car);
        host.Step();
        Assert.Null(Observe(host, car)?.UprightAt);
    }

    [Fact]
    public void NitroAndTheJammerReportTheirTimeLeft()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        var host = new MeleeHost(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76 });
        var car = host.Join("driver", "vppirna1.vcf", 0).Player.Car;
        for (int i = 0; i < 20; i++) host.Step();
        Assert.Null(Observe(host, car));
        car.Health!.Slots[17] = new SpecialPart(1);
        car.Health.Slots[18] = new SpecialPart(2);
        float now = host.Session.World.Time;
        Assert.Equal("cjamm.wav", Specials.Activate(car, 0, now));
        Assert.Equal("bnitro.wav", Specials.Activate(car, 1, now));
        var first = Observe(host, car)!;
        Assert.Equal(Specials.JamSeconds, first.Jammer!.Value, 3);
        Assert.Equal(Specials.NitroSeconds, first.Nitro!.Value, 3);
        Assert.False(first.LaunchWarning);
        Assert.Null(first.Acquire);
        int ticks = 20;
        for (int i = 0; i < ticks; i++) host.Step();
        float spent = (float)(ticks * host.Session.TickSeconds);
        var later = Observe(host, car)!;
        Assert.Equal(Specials.JamSeconds - spent, later.Jammer!.Value, 1);
        Assert.Equal(Specials.NitroSeconds - spent, later.Nitro!.Value, 1);
        // Reading it never ends a jam (the sim's own test does, as a side effect).
        Assert.True((car.Flags & VehicleFlags.Jamming) != 0);
        for (int i = 0; i < 300; i++) host.Step();
        var after = Observe(host, car);
        Assert.Null(after?.Jammer);
        Assert.Null(after?.Nitro);
        // Absent fields stay out of the feed.
        var json = System.Text.Json.JsonSerializer.Serialize(new ObservedOverlay(Nitro: 3));
        Assert.Equal("{\"Nitro\":3}", json);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartingAndBoostShareTheTimerAndKeepTheirOwnStartOrder(bool nitroFirst)
    {
        var install = HostTests.InstallDir; if (install is null) return;
        var host = new MeleeHost(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76 });
        var seat = host.Join("driver", "vppirna1.vcf", 0);
        var car = seat.Player.Car;
        car.Flags &= ~VehicleFlags.EngineOn;
        car.Health!.Slots[17] = new SpecialPart(2);
        var ignitionTime = host.Setup.Damage.Ignition(car).Length;
        Assert.True(ignitionTime > 0);
        seat.Inputs.Add(new InputMessage(1, [new CarInput { Commands = nitroFirst ? CarCommands.Special1 : CarCommands.StartEngine }]));
        host.Step();
        seat.Inputs.Add(new InputMessage(2, [new CarInput { Commands = nitroFirst ? CarCommands.StartEngine : CarCommands.Special1 }]));
        host.Step();
        var overlay = Assert.IsType<ObservedOverlay>(host.ObserveOverlay(car, false));
        var ignition = Assert.IsType<ObservedIgnition>(overlay.Ignition);
        Assert.Equal(car.Timer, ignition.Left);
        Assert.Equal(overlay.Nitro, ignition.Left);
        Assert.Equal(nitroFirst ? ignitionTime : Specials.NitroSeconds, ignition.Duration);
        Assert.True(ignition.Nitro);
        Assert.False(ignition.Oil);
        Assert.Equal(nitroFirst, overlay.Starts!["nitro"] < overlay.Starts["ignition"]);

        host.Setup.Damage.Timer(car, car.Timer);
        Assert.Null(host.ObserveOverlay(car, false)?.Ignition);
        Assert.Null(host.ObserveOverlay(car, false)?.Nitro);
        Assert.False(car.Flags.HasFlag(VehicleFlags.EngineOn));
    }

    [Fact]
    public void OilContactAndRefreshSetTheObservedCrankDurationWithoutReorderingIt()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        var host = new MeleeHost(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76 });
        var shooter = host.Join("oiler", "vppirna3.vcf", 0).Player.Car;
        var car = host.Join("driver", "vppirna1.vcf", 0).Player.Car;
        car.Flags &= ~VehicleFlags.EngineOn;
        host.Setup.Damage.Ignite(car);
        var started = host.ObserveOverlay(car, false)!.Starts!["ignition"];

        var combat = host.Setup.Combat;
        var armory = shooter.Armory!;
        int oil = armory.Weapons.FindIndex(w => w.Def.Kind == 0xc);
        Assert.True(oil >= 0);
        var triggers = new bool[5];
        triggers[oil] = true;
        armory.PlayerTriggers(false, triggers);
        combat.Frame(host.Session.TickSeconds);
        var slick = Assert.Single(combat.Rounds);
        car.Pos = new Double3(slick.Pos.X, slick.Pos.Y, slick.Pos.Z);
        for (int contact = 0; contact < 2; contact++)
        {
            combat.Frame(host.Session.TickSeconds);
            var overlay = Assert.IsType<ObservedOverlay>(host.ObserveOverlay(car, false));
            var ignition = Assert.IsType<ObservedIgnition>(overlay.Ignition);
            Assert.Equal(Combat.OilSeconds, ignition.Left);
            Assert.Equal(Combat.OilSeconds, ignition.Duration);
            Assert.True(ignition.Oil);
            Assert.False(ignition.Nitro);
            Assert.Equal(started, overlay.Starts!["ignition"]);
            host.Setup.Damage.Timer(car, host.Session.TickSeconds);
        }
        host.Setup.Damage.Timer(car, car.Timer);
        Assert.Null(host.ObserveOverlay(car, false)?.Ignition);
        Assert.False(car.Flags.HasFlag(VehicleFlags.EngineOn));
    }

    [Fact]
    public void ARadarMissileWarnsItsHumanTargetUntilTheJammerSilencesIt()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        var host = new MeleeHost(new ServerOptions { Observe = true, Install = install, Arena = "m01", Seed = 76 });
        var shooter = host.Join("shooter", "vppirna1.vcf", 0).Player.Car;
        var victim = host.Join("victim", "vppirna1.vcf", 0).Player.Car;
        for (int i = 0; i < 20; i++) host.Step();
        var def = shooter.Armory!.Weapons.First(w => w.Def.Ordnance is not null).Def;
        Round Missile() { var p = shooter.Pos.ToVector3(); return new() { Kind = 8, Shooter = shooter, Def = def, Ord = def.Ordnance!, Target = victim, Pos = p, PrevPos = p, Life = 10 }; }
        var combat = host.Setup.Combat;
        var round = Missile();
        combat.Rounds.Add(round);
        Assert.True(Observe(host, victim)!.LaunchWarning);
        Assert.Null(Observe(host, shooter));
        // The jammer's click stops the warning for this round for good.
        victim.Health!.Slots[17] = new SpecialPart(1);
        Specials.Activate(victim, 0, host.Session.World.Time);
        Assert.False(Observe(host, victim)!.LaunchWarning);
        victim.Flags &= ~VehicleFlags.Jamming;
        Assert.Null(Observe(host, victim));
        // A new round warns again; a gone round no longer does.
        var second = Missile();
        combat.Rounds.Add(second);
        Assert.True(Observe(host, victim)!.LaunchWarning);
        combat.Rounds.Remove(second);
        combat.Rounds.Remove(round);
        Assert.Null(Observe(host, victim));
        // Heat-seekers give no warning.
        var heat = Missile(); heat.Kind = 7;
        combat.Rounds.Add(heat);
        Assert.Null(Observe(host, victim));
        combat.Rounds.Remove(heat);
    }

    [Fact]
    public void TheFourGetUNotShowsAcquiringThenTheHeldLockAndItsTarget()
    {
        if (Nitro is null) return;
        var host = new MeleeHost(new ServerOptions { Observe = true, Install = Nitro, Arena = "N01.CBT", Seed = 3 });
        var a = host.Join("a", "vwclown1.vcf", 0);
        var b = host.Join("b", "vppirna1.vcf", 0);
        var me = a.Player.Car;
        var msl = me.Armory!.Weapons.Single(w => w.Def.Kind == 0x14);
        me.Armory.Selected = me.Armory.Weapons.IndexOf(msl);
        var ground = host.Setup.World.Ground;
        var ahead = me.Pos.ToVector3() + me.Rot.Forward * 50f;
        b.Player.Car.Pos = new Double3(ahead.X, ground.BareHeight(ahead.X, ahead.Z) + 0.5f, ahead.Z);
        b.Player.Car.Rot = me.Rot;
        me.Vel = b.Player.Car.Vel = default;
        var progress = new List<float>();
        ObservedOverlay? held = null;
        for (int t = 0; t < 60 && held is null; t++)
        {
            host.Step();
            var o = Observe(host, me);
            if (o?.Acquire is { } p) progress.Add(p);
            if (o?.LockTarget is not null) held = o;
        }
        output.WriteLine($"acquiring over {progress.Count} ticks: {string.Join(" ", progress.Select(p => p.ToString("0.00")))}");
        Assert.NotEmpty(progress);
        Assert.Equal(progress.OrderBy(p => p), progress);
        Assert.All(progress, p => Assert.InRange(p, 0f, 1f));
        Assert.NotNull(held);
        Assert.Equal(b.Player.Car.NetId, held!.LockTarget);
        Assert.Null(held.Acquire);
        Assert.True(Observe(host, b.Player.Car)!.LockedOn);
    }
}
