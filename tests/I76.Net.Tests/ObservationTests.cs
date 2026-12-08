using I76.Server;
using Xunit;

namespace I76.Net.Tests;

public class ObservationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void SpectatorConsoleIsTheHudFeedWithItsBurstLimit()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0 });
        var host = server.Host;
        var alice = host.Join("Alice", "vppirna1.vcf", 0);
        var bob = host.Join("Bob", "vppirna1.vcf", 0);
        int killer = alice.CarSerial, victim = bob.CarSerial;
        foreach (var attacker in new[] { killer, 0, victim, killer, killer })
            ((IModeHost)host).Emit(new KillEvent(victim, attacker, 0));
        server.Step();
        var feed = ObservationCapture.Capture(server).Feed!;
        // NetHud.OnNews: joins count towards the same cap as kills (four a two-second window)
        Assert.Equal(new[] { "*** Alice has joined the game", "*** Bob has joined the game", "*** Bob was killed by Alice", "*** Bob has been killed" },
            feed.Lines.Select(l => l.Text));
        Assert.Equal(new[] { "Join", "Join", "Kill", "Kill" }, feed.Lines.Select(l => l.Kind));
        Assert.Equal(3, feed.More);
        Assert.NotNull(feed.MoreAt);
        var kill = feed.Lines[2];
        Assert.Equal(("Alice", "Bob", killer, victim), (kill.Who, kill.What, kill.Killer, kill.Victim));
        Assert.Null(feed.Lines[3].Who);
        Assert.Contains(feed.Seats, s => s.Slot == alice.Slot && s.Car == killer);
        Assert.Equal(feed.Lines, ObservationCapture.Capture(server).Feed!.Lines);
    }

    [Fact]
    public void SpectatorConsoleKeepsEachDriversOwnLinesAndBothVerdicts()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, MaxScore = 5000 });
        var host = server.Host;
        var alice = host.Join("Alice", "vppirna1.vcf", 0);
        var bob = host.Join("Bob", "vppirna1.vcf", 0);
        server.Step();
        host.Chat(bob, "hi all");
        ((IModeHost)host).Emit(new RenewedEvent(alice.CarSerial, false));
        ((IModeHost)host).Emit(new RenewedEvent(bob.CarSerial, true));
        ((IModeHost)host).Emit(new EndEvent(false, (sbyte)alice.Slot, 0, 5000));
        server.Step();
        var lines = ObservationCapture.Capture(server).Feed!.Lines;
        var chat = Assert.Single(lines, l => l.Kind == "Chat");
        Assert.Equal(("From Bob: hi all", "Bob", "hi all", bob.Slot), (chat.Text, chat.Who, chat.What, chat.From));
        var own = Assert.Single(lines, l => l.Kind == "Own");
        Assert.Equal(("regenerated  +400", alice.Slot), (own.Text, own.To));
        var end = Assert.Single(lines, l => l.Won != null);
        Assert.Equal("*** Alice has reached the maximum score!", end.Text);
        Assert.Equal("*** You have reached the maximum score! You win!", end.Won);
        Assert.Equal("*** Alice has reached the maximum score! You lose, chump!", end.Lost);
        Assert.Equal(alice.Slot, end.WinSlot);
    }

    [Fact]
    public void ScriptMovieIsVisibleWithoutAdvancingSimulationTime()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Coop = "t05", Port = 0 });
        var tick = server.Host.Tick;
        server.Host.Setup.Script!.Host.PlayMovie("ang05f01.smk");
        var observation = ObservationCapture.Capture(server);
        Assert.Equal(tick, observation.Tick);
        Assert.Equal("ang05f01.smk", observation.Mission!.Movie!.Name);
        Assert.True(observation.Mission.Movie.Started <= observation.At);
    }

    [Fact]
    public void OnlySharedMissionCameraOwnsTheSpectatorView()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Coop = "t01", Port = 0 });
        var view = server.Host.Setup.Script!.Host.View;
        view.Mirror(true, new(1, 2, 3), null, new(4, 5, 6), new(7, 8, 9), null);
        var shot = ObservationCapture.Capture(server).Mission!.Camera!;
        Assert.Equal(new float[] { 1, 2, 3 }, shot.PreviousEye);
        Assert.Equal(new float[] { 4, 5, 6 }, shot.Eye);
        Assert.Equal(new float[] { 7, 8, 9 }, shot.LookAt);
        view.Personal = true;
        Assert.Null(ObservationCapture.Capture(server).Mission!.Camera);
        view.Personal = false; view.Mirror(false, default, null, default, null, null);
        Assert.Null(ObservationCapture.Capture(server).Mission!.Camera);
    }
    [Fact]
    public void SpectatorAimUsesGunHardpointAndCurrentSlew()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Seed = 76 });
        var car = server.Host.Join("driver", "vcpolic1.vcf", 0).Player.Car;
        var gun = Assert.Single(car.Armory!.Weapons, w => w.Style == 3);
        gun.AimYaw = .7f; gun.AimPitch = .15f;
        var observed = ObservationCapture.Capture(server).Cars.Single(c => c.Id == car.NetId);
        Assert.Equal(new ObservedTurret(gun.Hardpoint.Id, .7f, .15f), Assert.Single(observed.Animation!.Turrets!));
    }
    [Fact]
    public void SpectatorSeesMineDetonateAndVictimRiseAndRotate()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Seed = 76 });
        var h = server.Host; var victim = h.Join("victim", "vppirna1.vcf", 0).Player.Car;
        for (int i = 0; i < 20; i++) h.Step();
        var mine = victim.Armory!.Weapons.First(w => w.Def.Kind == 15).Def;
        var p = victim.Pos.ToVector3();
        h.Setup.Combat.Rounds.Add(new() { Def = mine, Ord = mine.Ordnance!, Kind = 15, Shooter = victim, Pos = p, PrevPos = p, Age = 3, Life = 30, Settled = true, Launched = true });
        var start = ObservationCapture.Capture(server).Cars.Single(c => c.Id == victim.NetId);
        Assert.Contains(15f, ObservationCapture.CombatMarks(h.Setup.Combat));
        var snapshots = new List<Observation>();
        for (int i = 0; i < 12; i++) { h.Step(); if (i % 2 == 1) snapshots.Add(ObservationCapture.Capture(server)); }
        Assert.Contains(snapshots.SelectMany(s => s.Effects!), e => e.Kind == "explosion" && e.Definition.Equals("xmine1.xdf", StringComparison.OrdinalIgnoreCase));
        var poses = snapshots.Select(s => s.Cars.Single(c => c.Id == victim.NetId)).ToArray();
        Assert.Contains(poses, c => c.Position[1] > start.Position[1] + .5 && !c.Rotation.SequenceEqual(start.Rotation));
        output.WriteLine($"Mine: observed xmine1, peak sampled rise {poses.Max(c => c.Position[1]) - start.Position[1]:F2} m during the first 12 ticks.");
    }
    [Fact]
    public void BulletThatHitsBetweenCapturesEndsAtTerrainAndOtherRoundKeepsItsId()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Seed = 76 });
        var h = server.Host; var car = h.Join("driver", "vppirna1.vcf", 0).Player.Car;
        var def = car.Armory!.Weapons.First(w => w.Def.Kind == 1).Def;
        var p = car.Pos.ToVector3(); p.X += 15; p.Y = h.Setup.Ground.BareHeight(p.X, p.Z) + 1;
        I76.Sim.Weapons.Round Bullet(System.Numerics.Vector3 start, float vy) => new()
        {
            Def = def,
            Ord = def.Ordnance!,
            Kind = 1,
            Shooter = car,
            Pos = start,
            PrevPos = start,
            Life = 5,
            Rot = I76.Sim.Math.Rows.Identity,
            LocalVel = new(0, vy, 0)
        };
        var high = Bullet(p + new System.Numerics.Vector3(0, 100, 0), 0);
        h.Setup.Combat.Rounds.Add(high); h.Step();
        var id = Assert.Single(ObservationCapture.Capture(server).FlightIds!);
        h.Setup.Combat.Rounds.Add(Bullet(p, -150)); h.Step(); h.Step();
        var next = ObservationCapture.Capture(server);
        Assert.Equal(id, Assert.Single(next.FlightIds!)); Assert.True(id > 0);
        var flight = next.FinishedFlights!;
        Assert.Equal(8, flight.Length); Assert.Equal(1f, flight[0]);
        Assert.Equal(p.X, flight[2]); Assert.Equal(p.Y, flight[3]); Assert.Equal(p.Z, flight[4]);
        Assert.InRange(flight[6], h.Setup.Ground.BareHeight(flight[5], flight[7]) - .1f, p.Y - .5f);
        Assert.Null(ObservationCapture.Capture(server).FinishedFlights);
    }
    [Fact]
    public void FlameMarkUsesTheFirstAndLastBuiltRingCentres()
    {
        var combat = new I76.Sim.Weapons.Combat(null!, _ => null);
        var stream = new I76.Sim.Weapons.Flame { Owner = null!, Weapon = null!, Style = 2, Count = 3, Built = true };
        stream.Cross[0] = new(1, 2, 4); stream.Cross[1] = new(4, 2, 4); stream.Cross[2] = new(1, 5, 4);
        stream.Cross[6] = new(2, 4, 31); stream.Cross[7] = new(8, 4, 31); stream.Cross[8] = new(2, 10, 31);
        combat.Flames.Add(stream);
        Assert.Equal(new float[] { -1, 2, 3, 4, 4, 6, 31 }, ObservationCapture.CombatMarks(combat));
    }
    [Fact]
    public void ChemicalShellBecomesCloudOnlyWhenSettled()
    {
        var combat = new I76.Sim.Weapons.Combat(null!, _ => null);
        var r = new I76.Sim.Weapons.Round { Kind = 22, Shooter = null!, Def = null!, Ord = null! }; combat.Rounds.Add(r);
        Assert.Equal(22f, ObservationCapture.CombatMarks(combat)[0]);
        r.Settled = true; Assert.Equal(23f, ObservationCapture.CombatMarks(combat)[0]);
        combat.Rounds.Clear(); Assert.Empty(ObservationCapture.CombatMarks(combat));
    }
    [Fact]
    public void MachineGunMarksCarryTheirOwnPaletteIndexOnly()
    {
        var combat = new I76.Sim.Weapons.Combat(null!, _ => null);
        foreach (var (kind, index) in new (uint, uint)[] { (1, 108), (1, 240), (1, 223), (1, 215), (1, 0), (1, 256), (6, 108) })
            combat.Rounds.Add(new() { Kind = kind, Def = null!, Shooter = null!, Ord = new(kind, 0, 0, 0, index, [], []) });
        var marks = ObservationCapture.CombatMarks(combat);
        Assert.Equal(new float[] { 364, 496, 479, 471, 1, 1, 6 }, marks.Where((_, i) => i % 7 == 0));
    }
    [Fact]
    public void CoopObservationExposesObjectiveStatesWithoutRevealingHiddenText()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Coop = "t01", Port = 0, Ai = 0, Seed = 76 });
        var objectives = server.Host.Setup.Script!.Host.Objectives;
        if (objectives.Flags.Length == 0) return;
        objectives.Flags[0] = 1; var hidden = ObservationCapture.Capture(server);
        Assert.Equal("Hidden objective", hidden.Mission!.Objectives[0].Text);
        objectives.Flags[0] = 2; var complete = ObservationCapture.Capture(server);
        Assert.Equal("succeeded", complete.Mission!.Objectives[0].State);
        Assert.Equal(objectives.Text.Objectives[0].Text, complete.Mission.Objectives[0].Text);
        Assert.True(complete.Resources!.MemoryBytes > 0); Assert.True(complete.Resources.CpuMilliseconds >= 0);
    }
    [Fact]
    public void SpectatorsGetTheCurrentMissionLineWithItsPlaybackOffset()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Coop = "t01", Port = 0, Ai = 0, Seed = 76 });
        var cb = server.Host.Setup.Script!.Host.Cb;
        cb.Play("01sgc06", null, 1);
        cb.Update(cb.NowMs + 125);
        var line = ObservationCapture.Capture(server).Mission!.Radio;
        Assert.NotNull(line);
        Assert.Equal("01sgc06", line.Name); Assert.Equal(125, line.ElapsedMs);
        cb.Kill(); Assert.Null(ObservationCapture.Capture(server).Mission!.Radio);
    }
    [Fact]
    public void EffectsAreBoundedAndObservationDoesNotConsumeMultiplayerEvents()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Ai = 0, Seed = 76 });
        for (int i = 0; i < 300; i++) server.Host.Setup.Combat.Explode("x1_carx1", new(10000 + i, 5, 10000), null);
        server.Host.Step();
        var first = ObservationCapture.Capture(server); var second = ObservationCapture.Capture(server);
        Assert.Equal(256, first.Effects!.Length);
        Assert.Equal(first.Effects.Select(e => e.Id), second.Effects!.Select(e => e.Id));
        Assert.Equal(256, first.Effects.Select(e => e.Id).Distinct().Count());
        Assert.Contains(first.Effects, e => e.Kind == "explosion" && e.Size == 6 && e.Life == 3.2f);
        Assert.True(server.Host.TakeEvents().OfType<ExplosionEvent>().Count() >= 300);
    }
    [Fact]
    public void CaptureDoesNotAdvanceSimulationAndPreservesNativePose()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Ai = 2, Seed = 76 });
        var tick = server.Host.Tick; var before = server.Host.Session.World.Vehicles.Select(v => v.Pos).ToArray();
        var sample = ObservationCapture.Capture(server);
        Assert.Equal(tick, server.Host.Tick); Assert.NotEmpty(sample.Cars);
        Assert.Equal(sample.Cars.Length, sample.Cars.Select(c => c.Id).Distinct().Count());
        for (int i = 0; i < before.Length; i++) Assert.Equal(before[i], server.Host.Session.World.Vehicles[i].Pos);
        var car = server.Host.Session.World.Vehicles.First(v => v.NetId == sample.Cars[0].Id);
        var observed = sample.Cars[0];
        if (sample.Models[observed.Model].Config is { } config)
        {
            var body = I76.Formats.Shell.CarNames.BodyOf(config)!;
            Assert.False(string.IsNullOrWhiteSpace(observed.VehicleTitle));
            Assert.Equal(I76.Formats.Shell.CarNames.Of(server.Host.Vfs, body), observed.VehicleTitle);
        }
        Assert.Equal(new[] { car.Pos.X, car.Pos.Y, car.Pos.Z }, sample.Cars[0].Position);
        Assert.Equal(car.Rot.Forward.Z, sample.Cars[0].Rotation[8]);
        Assert.All(sample.Cars, c => Assert.True(sample.Models.ContainsKey(c.Model)));
        car.Paint = new I76.Formats.Imaging.CarPaint(new(200, 30, 60), new(20, 80, 210));
        var painted = ObservationCapture.Capture(server);
        var paintedCar = painted.Cars.Single(c => c.Id == car.NetId);
        Assert.NotEqual(sample.Cars[0].Model, paintedCar.Model);
        Assert.Equal(car.Paint.ToBytes(), painted.Models[paintedCar.Model].Paint);
        car.FrontRight.SteerAngle = .3f; car.FrontRight.Spin = 12.5f; car.FrontRight.Travel = .1f;
        var wheel = ObservationCapture.Capture(server).Cars.Single(c => c.Id == car.NetId).Animation!.Wheels.Single(w => w.Slot == 0);
        Assert.Equal(.3f, wheel.Steer); Assert.Equal(12.5f, wheel.Roll); Assert.Equal(.1f, wheel.Travel);
        car.Flags |= I76.Sim.Vehicles.VehicleFlags.Lights;
        Assert.True(ObservationCapture.Capture(server).Cars.Single(c => c.Id == car.NetId).Animation!.Lights);
        car.Flags |= I76.Sim.Vehicles.VehicleFlags.Dead;
        Assert.False(car.Wreck);
        var dead = ObservationCapture.Capture(server);
        var wreck = dead.Cars.Single(c => c.Id == car.NetId);
        Assert.True(wreck.Wreck);
        Assert.False(wreck.Animation!.Lights);
        Assert.True(dead.Models[wreck.Model].Wreck);
        Assert.NotEqual(paintedCar.Model, wreck.Model);
    }

    [Fact]
    public void TheServersLinesAreNoticesOrChatFromServerAsTheHudShowsThem()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0 });
        server.Host.Join("Alice", "vppirna1.vcf", 0);
        server.Chat("*** The flag is home");
        server.Chat("welcome");
        server.Step();
        var lines = ObservationCapture.Capture(server).Feed!.Lines;
        var notice = Assert.Single(lines, l => l.Kind == "Notice");
        Assert.Equal(("*** The flag is home", null), (notice.Text, notice.Who));
        var chat = Assert.Single(lines, l => l.Kind == "Chat");
        Assert.Equal(("From Server: welcome", "Server", "welcome", (int?)null), (chat.Text, chat.Who, chat.What, chat.From));
    }

    [Fact]
    public void AWreckBlastCarriesItsCarsGenerationAndLocalOrigin()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0 });
        var host = server.Host;
        var car = host.Join("Wreck", "vppirna1.vcf", 1).Actor.Car;
        var offset = new System.Numerics.Vector3(1, .5f, -2);
        var at = car.Pos.ToVector3() + car.Rot.ToWorld(offset);
        host.Setup.Damage.Die(car, true);
        host.Setup.Combat.Explode("x1_cars1", at, car, wreck: car);
        host.Step();
        var effects = ObservationCapture.Capture(server).Effects!;
        Assert.Contains(effects, e => e.Definition == "xcarx1.xdf" && e.WreckBlast?.Car == car.NetId);
        var small = effects.Single(e => e.Definition == "xcars1.xdf" && e.WreckBlast?.Car == car.NetId && e.Position.SequenceEqual([at.X, at.Y, at.Z])).WreckBlast!;
        Assert.Equal(car.NetGeneration, small.Generation);
        Assert.InRange(System.Numerics.Vector3.Distance(offset, new(small.Offset[0], small.Offset[1], small.Offset[2])), 0, .01f);
    }

    [Fact]
    public void SceneryDamageFollowsItsPlacementAndStays()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "a01", Port = 0 });
        var host = server.Host;
        Assert.Null(ObservationCapture.Capture(server).Scenery);
        var cactus = host.Setup.PlacementOf.First(x => x.Key.Name == "nsaguar1");
        int arm = cactus.Key.Nodes.FindIndex(n => n.Name == "NS1_ARL1");
        var hit = new I76.Sim.Weapons.DamagePacket { Mask = 2 }; hit.Ch[1] = 100;
        host.Setup.Damage.StructureSlot(cactus.Key, arm, hit);
        host.Step();
        var first = ObservationCapture.Capture(server).Scenery!;
        var state = Assert.Single(first, s => s.Placement == cactus.Value.MapIndex);
        Assert.Equal("only:NS1_ARL1", state.Variant);
        host.Step();
        // unchanged: the same array, which --observe-scenery-changes leaves out
        Assert.Same(first, ObservationCapture.Capture(server).Scenery);
    }

    [Fact]
    public void AGuardrailHitMarksOnlyTheLinkThatWasHit()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "t05", Port = 0 });
        var h = server.Host;
        var rail = h.Setup.LinksOf.First(kv => kv.Value.Count > 2);
        var hit = new I76.Sim.Weapons.DamagePacket { Mask = 2 }; hit.Ch[1] = 1000;
        h.Setup.Damage.StructureSlot(rail.Key, 1, hit);
        h.Step();
        var states = ObservationCapture.Capture(server).Scenery!;
        Assert.Contains(states, s => s.Placement == rail.Value[1].MapIndex && s.Variant == "link");
        Assert.DoesNotContain(states, s => s.Placement == rail.Value[0].MapIndex || s.Placement == rail.Value[2].MapIndex);
    }

    [Fact]
    public void AThrownBillboardKeepsItsEarlierDamageAndItsLaunch()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m10", Port = 0 });
        var h = server.Host;
        var board = h.Setup.PlacementOf.First(p => p.Key.Name == "aobilbd2" && p.Key.Type == 4);
        int post = board.Key.Nodes.FindIndex(n => n.Name == "AO1_PS12");
        var round = new I76.Sim.Weapons.DamagePacket { Mask = 2 }; round.Ch[1] = 60;
        h.Setup.Damage.Apply(board.Key, round, System.Numerics.Vector3.Zero, post);
        h.Setup.Combat.Explode("x1_gren1", board.Key.Centre + new System.Numerics.Vector3(8, 0, 0), null);
        h.Step();
        var sample = Assert.Single(ObservationCapture.Capture(server).Scenery!, s => s.Placement == board.Value.MapIndex);
        Assert.True(sample.Gone); Assert.NotNull(sample.ThrownAt); Assert.Equal(3, sample.Velocity!.Length);
        Assert.Contains("AO1_PS12", sample.Variant);
        Assert.StartsWith("only:", sample.Variant);
    }

    /// <summary>
    /// The observer hooks only read: the same melee of bots, observed and captured every tick or not, is the same game tick for
    /// tick (StateHash), and the observed one did count the fight.
    /// </summary>
    [Fact]
    public void ObservingAndCapturingEveryTickChangesNothingInTheGame()
    {
        var install = HostTests.InstallDir; if (install is null) return;
        ServerOptions Options(bool observe) => new()
        {
            Observe = observe, Install = install, Arena = "m01", Port = 0, Ai = 0, Bots = 4, BotSkill = I76.Sim.Missions.BotSkill.Hard, Seed = 11,
        };
        using var plain = new NetMeleeServer(Options(false));
        using var observed = new NetMeleeServer(Options(true));
        ReportChannel ranking = new("rank"), vitals = new("vitals");
        for (int tick = 0; tick < 1200; tick++)
        {
            plain.Step();
            observed.Step();
            ObservationCapture.Capture(observed);
            RosterCapture.Capture(observed, telemetry: true, prefixes: tick % 2 == 0, ranking, vitals);
            if (tick % 50 == 0 || tick == 1199)
                Assert.True(plain.Host.Session.StateHash() == observed.Host.Session.StateHash(), $"tick {tick}: the observed game is another");
        }
        Assert.Contains(observed.Host.Bots, b => b.Tally.Fired > 0);
    }

    // a dedicated server still keeps its drivers' tallies, for the chat's /stats and /last; a listen host keeps nothing
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutTheOptionTheHostKeepsNothing(bool listenHost)
    {
        var install = HostTests.InstallDir; if (install is null) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0, Seed = 76, ListenHost = listenHost });
        var h = server.Host;
        var seat = h.Join("driver", "vppirna1.vcf", 0);
        Assert.Equal(listenHost, h.Setup.Combat.BulletStat is null); Assert.Null(h.Setup.Combat.LaunchFlight); Assert.Null(h.Setup.Combat.FlightEnded);
        h.Setup.Combat.Explode("x1_carx1", seat.Player.Car.Pos.ToVector3(), null);
        h.Setup.Damage.Destroy(seat.Player.Car);
        h.Step();
        Assert.Equal(listenHost ? 0 : 1, seat.Tally.Deaths);
        var sample = ObservationCapture.Capture(server);
        Assert.Empty(sample.Effects!); Assert.Null(sample.Feed); Assert.Null(sample.Scenery);
        Assert.Empty(server.RecentJoins);
    }
}
