using I76.Formats.Assembly;
using I76.Formats.Bwd2;
using I76.Formats.Mission;
using I76.Formats.Vfs;
using I76.Sim.Missions;
using I76.Sim.Save;
using I76.Sim.Session;
using I76.Sim.Trip;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// The hand-held weapons that replace the cockpit's .45 (docs/hidden-content.md §6, docs/deviations.md): the variant's hand slot,
/// each weapon's fire through the whole session tick on m01's ground, the server's checks and the restrictions' rows.
/// </summary>
public class HandHeldTests(Xunit.Abstractions.ITestOutputHelper log)
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    /// <summary>The stock Piranha with <paramref name="hand"/> in its hand slot, served as an addon file of its own (tests run side by side).</summary>
    private static string Variant(AssetVfs vfs, HandKind hand)
    {
        var car = TripCar.FromVcf(vfs.TryRead("vppirna1.vcf")!);
        car.Hand = HandWeapons.Of(hand).Key;
        var name = $"hh{(int)hand}pirn1.vcf";
        AssetVfs.Addon[name] = car.ToVcf();
        return name;
    }

    [Fact]
    public void TheHandSlotRoundTripsAndAStockCarStaysByteForByte()
    {
        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        var stock = vfs.TryRead("vppirna1.vcf")!;
        var car = TripCar.FromVcf(stock);
        Assert.Equal("", car.Hand);
        // the .45 writes no HAND chunk: the file is the shell's
        Assert.Null(new Bwd2File(car.ToVcf()).First("HAND"));
        foreach (var h in HandWeapons.All.Skip(1))
        {
            car.Hand = h.Key;
            var file = car.ToVcf();
            Assert.Equal(h.Key, TripCar.FromVcf(file).Hand);
            Assert.Equal(h.Kind, VehicleFactory.HandOf(file));
            // through the garage's inventory and back (DONE writes inv.ToCar())
            var inv = TripInventory.FromCar(TripCar.FromVcf(file), PartsDatabase.Build(vfs), vfs);
            Assert.Equal(h.Key, inv.ToCar().Hand);
        }
        car.Hand = "handgn";
        Assert.Null(new Bwd2File(car.ToVcf()).First("HAND"));
    }

    /// <summary>The garage's Hand slot (the 3D garage's HAND page, the 2D form's row): a pick is an edit, and DONE's file carries it.</summary>
    [Fact]
    public void TheGaragesHandSlotIsSavedWithTheVariant()
    {
        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        var db = PartsDatabase.Build(vfs);
        var m = new ChassisModel(TripCar.FromVcf(vfs.TryRead("vppirna1.vcf")!), db, vfs, nitro: false, hidden: true);
        Assert.Equal(HandKind.Pistol, m.Hand);
        m.SetHand(HandKind.M79);
        Assert.True(m.Changed);
        Assert.Equal(HandKind.M79, m.Hand);
        var file = ChassisRules.VariantFile(m.Inv, m.MakeModel, false, out var car);
        Assert.Equal("hm79", car.Hand);
        Assert.Equal(HandKind.M79, VehicleFactory.HandOf(file));
        m.SetHand(HandKind.Pistol);
        Assert.Null(new Bwd2File(ChassisRules.VariantFile(m.Inv, m.MakeModel, false, out _)).First("HAND"));
    }

    [Fact]
    public void ANetworkCarIsBuiltWithItsHandHeldOnBothArms()
    {
        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        foreach (var h in HandWeapons.All)
        {
            var name = Variant(vfs, h.Kind);
            var v = VehicleFactory.Create(vfs, name, bodySound: true);
            VehicleFactory.AddDriverHandguns(vfs, name, v);
            var guns = v.Armory!.Handguns;
            Assert.NotNull(guns[0]);
            foreach (var g in guns.OfType<Weapon>())
            {
                Assert.Equal(h.Key, g.Def.File);
                Assert.Equal(1u, g.Def.Class);
                Assert.Equal(0x0fffffff, g.Ammo);
            }
        }
    }

    /// <summary>
    /// The server's checks: a hand-held needs the host's Hidden Weapons &amp; Cars (the .45 never does), a key no weapon has is
    /// refused, and WEAPON RESTRICTIONS names them (class 1, the kind as tier; All Weapons covers them, the .45 never).
    /// </summary>
    [Fact]
    public void TheServerChecksTheHandSlot()
    {
        Assert.Null(HiddenContent.CheckHand("", false));
        Assert.Null(HiddenContent.CheckHand("handgn", false));
        Assert.Contains("Hidden Weapons & Cars off", HiddenContent.CheckHand("hsawoff", false));
        Assert.Null(HiddenContent.CheckHand("hsawoff", true));
        Assert.Contains("unknown", HiddenContent.CheckHand("hbazooka", true));

        var w = WeaponRestrictions.Parse("sawedoff,m79", null, out var err)!;
        Assert.Equal("", err);
        Assert.Equal("Sawed-Off Shotgun", w.RestrictsHand("hsawoff")!.Name);
        Assert.Null(w.RestrictsHand("hingram"));
        Assert.Null(WeaponRestrictions.Everything.RestrictsHand("handgn"));
        Assert.NotNull(WeaponRestrictions.Everything.RestrictsHand("hmolotov"));
        var all = WeaponRestrictions.Parse("handhelds", null, out _)!;
        Assert.Equal([(1, -1)], all.Pairs);
        Assert.NotNull(all.RestrictsHand("hingram"));
        Assert.Equal(all, WeaponRestrictions.Parse(all.ToSpec(), null, out _));

        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        var car = TripCar.FromVcf(vfs.TryRead("vppirna1.vcf")!);
        car.Hand = "hmolotov";
        var db = PartsDatabase.Build(vfs);
        Assert.Null(CarConfigCheck.Check(vfs, db, "vppirna", car.ToVcf(), out var why, allowHidden: false));
        Assert.Contains("Molotov Slingshot", why);
        var ok = CarConfigCheck.Check(vfs, db, "vppirna", car.ToVcf(), out why, allowHidden: true);
        Assert.NotNull(ok);
        Assert.Equal("hmolotov", TripCar.FromVcf(ok!).Hand);
    }

    /// <summary>The checklist's hand-held group (on the SPECIALS page): a header carrying its rows, and the list it makes.</summary>
    [Fact]
    public void TheHandHeldRowsClickAsAGroup()
    {
        var c = new SpecialChecklist(true);
        int head = c.Rows.ToList().FindIndex(r => r.Class == 1 && r.IsHeader);
        int saw = c.Rows.ToList().FindIndex(r => r.Class == 1 && r.Tier == (int)HandKind.SawedOff);
        Assert.True(head > 0 && saw > head);
        Assert.Equal(c.Rows.Count, c.Rows.Select(r => (r.Column, r.Row)).Distinct().Count());
        c.Toggle(saw);
        var list = c.Apply(WeaponRestrictions.None);
        Assert.Equal([(1, 1)], list.Pairs);
        Assert.Empty(list.Specials);
        c.Toggle(head);
        Assert.True(c.Rows.Select((r, i) => (r, i)).Where(x => x.r.Class == 1).All(x => c.Checked[x.i]));
        Assert.Equal([(1, -1)], c.Apply(WeaponRestrictions.None).Pairs);
        c.Toggle(saw);                                   // a row off clears the header, not NO SPECIALS's
        Assert.False(c.Checked[head]);
        Assert.Equal(3, c.Apply(WeaponRestrictions.None).Pairs.Count);
        Assert.Empty(c.Build());
        // a kept list ticks them back; All Weapons stays the weapons page's box
        var d = new SpecialChecklist(false);
        d.Load(c.Apply(WeaponRestrictions.None).WithSpecials([2]));
        Assert.Equal(c.Apply(WeaponRestrictions.None).WithSpecials([2]), d.Apply(WeaponRestrictions.None));
        d.Load(WeaponRestrictions.Everything);
        Assert.DoesNotContain(d.Rows.Select((r, i) => (r, i)), x => x.r.Class == 1 && d.Checked[x.i]);
    }

    private sealed record Run(int Shots, int Rounds /* the most in the air at once */, float FoeHealth, int Patches, int Blasts, bool Killed, float MyHealth);

    /// <summary>
    /// The player in the cockpit, the right arm raised, holds fire for <paramref name="seconds"/> at a melee opponent kept abeam at
    /// <paramref name="dist"/> m on m01: what the hand-held did.
    /// </summary>
    private Run Fire(HandKind hand, float dist, float seconds, bool keepStill = true)
    {
        var install = new GameInstall(InstallDir!);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var w = new MissionWorld(vfs, asm, install.Resolve("miss16", "m01.msn")!);
        var setup = MissionSetup.Build(vfs, w, asm, "vppirna1.vcf", melee: ["vppirna1.vcf"], seed: 7);
        setup.Melee?.Start();
        var s = new SimSession(setup);
        var me = setup.World.Player!;
        s.AddDriver(me);
        me.Armory!.AddHandguns(new Bwd2File(vfs.TryRead("vppirnha.vdf")!), true, true, hand, vfs);
        var gun = me.Armory.Handguns[0]!;
        Vehicle? foe = null;
        int shots = 0, rounds = 0, patches = 0, blasts = 0;
        bool killed = false;
        float start = 100;
        int ticks = (int)(seconds / s.TickSeconds);
        for (int t = 0; t < 30 + ticks; t++)
        {
            if (t == 5)
            {
                foe = setup.World.Vehicles.First(v => v != me && !v.IsEmplacement);
                start = foe.Health!.HealthPercent();
            }
            if (foe is not null && (keepStill || t == 5))
            {
                var p = me.Pos.ToVector3() + me.Rot.ToWorld(gun.MuzzlePos) + me.Rot.ToWorld(gun.BaseRot.Forward) * dist;
                foe.Pos = new I76.Sim.Math.Double3(p.X, t == 5 ? setup.World.Ground.BareHeight(p.X, p.Z) + 0.5 : foe.Pos.Y, p.Z);
                foe.Vel = default; foe.Speed = 0;
            }
            s.Tick([new CarInput { Buttons = CarButtons.Cockpit | CarButtons.RaiseRightArm | (t >= 30 ? CarButtons.Fire : 0) }]);
            var shot = setup.Combat.Events.OfType<ShotFired>().Where(e => e.Shooter == me && e.Weapon == gun).ToList();
            shots += shot.Count;
            rounds = System.Math.Max(rounds, setup.Combat.Rounds.Count(r => r.Shooter == me && r.Kind != 0x11));
            blasts += setup.Combat.Events.OfType<Explosion>().Count();
            patches = System.Math.Max(patches, setup.Combat.Rounds.Count(r => r.Shooter == me && r.Kind == 0x11));
            killed |= setup.Damage.Events.OfType<I76.Sim.Damage.VehicleKilled>().Any(k => k.Vehicle == foe);
            setup.Damage.Events.Clear();
            setup.Combat.Events.Clear();
        }
        float health = foe!.Health!.HealthPercent(), mine = 100 - me.Health!.HealthPercent();
        log.WriteLine($"{hand} at {dist} m for {seconds} s: {shots} shots, {rounds} rounds, foe {start:0.0}% -> {health:0.0}%, patch drops {patches}, blasts {blasts}, killed {killed}, own car lost {mine:0.0}%");
        return new Run(shots, rounds, start - health, patches, blasts, killed, mine);
    }

    [Fact]
    public void EverySawedOffPelletCountsAsAShotForTheHostsReports()
    {
        if (InstallDir is null) return;
        var install = new GameInstall(InstallDir!);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var w = new MissionWorld(vfs, asm, install.Resolve("miss16", "m01.msn")!);
        var setup = MissionSetup.Build(vfs, w, asm, "vppirna1.vcf", melee: ["vppirna1.vcf"], seed: 7);
        setup.Melee?.Start();
        var s = new SimSession(setup);
        var me = setup.World.Player!;
        s.AddDriver(me);
        me.Armory!.AddHandguns(new Bwd2File(vfs.TryRead("vppirnha.vdf")!), true, true, HandKind.SawedOff, vfs);
        var gun = me.Armory.Handguns[0]!;
        var foe = setup.World.Vehicles.First(v => v != me && !v.IsEmplacement);
        int fired = 0, hit = 0, shots = 0, launched = 0;
        setup.Combat.BulletStat = (v, n, isHit) => { if (v != me) return; if (isHit) hit += n; else fired += n; };
        setup.Combat.LaunchFlight = (r, _, dt, _) => { if (r.Shooter == me && dt == 0) launched++; };
        for (int t = 0; t < 30 + 60; t++)
        {
            var p = me.Pos.ToVector3() + me.Rot.ToWorld(gun.MuzzlePos) + me.Rot.ToWorld(gun.BaseRot.Forward) * 6f;
            foe.Pos = new I76.Sim.Math.Double3(p.X, t == 0 ? setup.World.Ground.BareHeight(p.X, p.Z) + 0.5 : foe.Pos.Y, p.Z);
            foe.Vel = default; foe.Speed = 0;
            s.Tick([new CarInput { Buttons = CarButtons.Cockpit | CarButtons.RaiseRightArm | (t >= 30 ? CarButtons.Fire : 0) }]);
            shots += setup.Combat.Events.OfType<ShotFired>().Count(e => e.Shooter == me && e.Weapon == gun);
            setup.Damage.Events.Clear();
            setup.Combat.Events.Clear();
        }
        log.WriteLine($"{shots} shots, {fired} pellets reported fired, {launched} launched, {hit} hits");
        Assert.True(shots > 0);
        Assert.Equal(shots * HandWeapons.Pellets, fired);
        Assert.Equal(fired, launched);
        Assert.InRange(hit, 1, fired);
    }

    [Fact]
    public void TheSawedOffFiresANineRoundConeOnceASecondHardCloseAndNotFar()
    {
        if (InstallDir is null) return;
        var close = Fire(HandKind.SawedOff, 6f, 3f);
        Assert.InRange(close.Shots, 3, 4);
        var far = Fire(HandKind.SawedOff, 70f, 3f);
        Assert.Equal(HandWeapons.Pellets, far.Rounds);   // nine in the air at once, one shot's
        Assert.Equal(0f, far.FoeHealth);   // gone after 0.35 s, about 40 m
        var pistol = Fire(HandKind.Pistol, 6f, 3f);
        Assert.True(close.FoeHealth > pistol.FoeHealth, $"shotgun {close.FoeHealth} vs .45 {pistol.FoeHealth}");
    }

    [Fact]
    public void TheIngramRattlesAtTenAShotLightRounds()
    {
        if (InstallDir is null) return;
        var r = Fire(HandKind.Ingram, 10f, 3f);
        Assert.InRange(r.Shots, 27, 31);     // not held to the .45's three by the shot strip
        Assert.True(r.FoeHealth > 0);
    }

    [Fact]
    public void TheM79LobsAGrenadeThatBurstsAtTheCarAbeam()
    {
        if (InstallDir is null) return;
        var r = Fire(HandKind.M79, 20f, 4.5f);
        Assert.InRange(r.Shots, 2, 3);
        Assert.True(r.Blasts >= 1);
        Assert.True(r.FoeHealth > 0, "the grenade's burst reaches the car");
        Assert.Equal(0f, r.MyHealth);   // its splash does not reach the window it left
    }

    [Fact]
    public void TheMolotovLeavesAFirePatchThatBurnsTheCarInIt()
    {
        if (InstallDir is null) return;
        var r = Fire(HandKind.Molotov, 15f, 3f);
        Assert.InRange(r.Shots, 1, 2);
        Assert.Equal(HandWeapons.PatchDrops, r.Patches % HandWeapons.PatchDrops == 0 ? HandWeapons.PatchDrops : -1);
        Assert.True(r.FoeHealth > 0, "the car in the fire burns");
    }

    /// <summary>
    /// A savestate taken with a Molotov's fire burning and a grenade in flight restores into a fresh session that goes on
    /// exactly as the first (a network melee, whose players' cars carry their variants' hand-helds).
    /// </summary>
    [Theory]
    [InlineData(HandKind.Molotov)]
    [InlineData(HandKind.M79)]
    [InlineData(HandKind.SawedOff)]
    public void ASavestateKeepsTheHandHeldsRounds(HandKind hand)
    {
        if (SnapshotRig.Install is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        var car = Variant(l.Vfs, hand);
        var b = SnapshotRig.BuildOf(dir, "m01", melee: [], rules: new MeleeRules { Network = true });
        var players = new[] { (car, 0), ("vppirna1.vcf", 0) };
        CarInput In(SimSession s, int t)
        {
            // the second player stands abeam of the first's right window
            var me = s.Drivers[0].Car; var foe = s.Drivers[1].Car;
            var gun = me.Armory!.Handguns[0]!;
            var p = me.Pos.ToVector3() + me.Rot.ToWorld(gun.MuzzlePos) + me.Rot.ToWorld(gun.BaseRot.Forward) * 12f;
            if (t < 40) { foe.Pos = new I76.Sim.Math.Double3(p.X, s.World.Ground.BareHeight(p.X, p.Z) + 0.5, p.Z); foe.Vel = default; foe.Speed = 0; }
            return new CarInput { Buttons = CarButtons.Cockpit | CarButtons.RaiseRightArm | (t >= 20 ? CarButtons.Fire : 0) };
        }
        void Step(SimSession s) { s.Tick([In(s, s.Ticks), new CarInput()]); SnapshotRig.TakeEvents(s); }
        var (a, _) = SnapshotRig.Make(l, b, SimRate.R20, 7, players);
        Assert.Equal(HandWeapons.Of(hand).Key, a.Drivers[0].Car.Armory!.Handguns[0]!.Def.File);
        byte[]? snap = null; string? dump = null; int at = 0;
        for (int t = 0; t < 200; t++)
        {
            Step(a);
            bool busy = hand == HandKind.Molotov ? a.Combat!.Rounds.Any(r => r.Kind == 0x11) : a.Combat!.Rounds.Any(r => r.Shooter == a.Drivers[0].Car);
            if (snap is null && busy && t > 25) { snap = a.Snapshot(); dump = StateDump.Of(a); at = a.Ticks; }
        }
        Assert.NotNull(snap);
        var after = StateDump.Of(a);
        var (fresh, _) = SnapshotRig.Make(l, b, SimRate.R20, 77, players);
        fresh.Restore(snap!);
        Assert.Null(StateDump.FirstDifference(dump!, StateDump.Of(fresh)));
        while (fresh.Ticks < a.Ticks) Step(fresh);
        Assert.Null(StateDump.FirstDifference(after, StateDump.Of(fresh)));
        log.WriteLine($"{hand}: snapshot at tick {at}, {snap!.Length} bytes");
    }
}
