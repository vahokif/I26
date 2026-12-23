using System.Numerics;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using I76.Sim.Damage;
using I76.Sim.Math;
using I76.Sim.Rng;
using I76.Sim.Terrain;
using I76.Sim.Trip;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// The PARTS CATALOG's cut specials the port restored behind Hidden Weapons &amp; Cars (docs/hidden-content.md §6.8): the Fuzz-Buster (12),
/// the Dobbs Pipe (13) and the Spiked Hubs (14): the garage's lists, the server's check, the restrictions, the Fuzz-Buster's warning
/// and the Spiked Hubs' sideswipe.
/// </summary>
public class CutSpecialsTests
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;
    private static string? NitroDir =>
        Environment.GetEnvironmentVariable("I76_NITRO_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static readonly string[] Cut = ["Fuzz-Buster", "Dobbs Pipe", "Spiked Hubs"];

    [Fact]
    public void TheTypesFollowNitrosElevenOnBothGames()
    {
        Assert.Equal([12, 13, 14], new[] { PartsDatabase.FuzzBuster, PartsDatabase.DobbsPipe, PartsDatabase.SpikedHubs });
        Assert.Equal(Cut, PartsDatabase.SpecialNames[11..14]);
        Assert.Equal(15, WeaponRestrictions.MaxSpecial);      // the Christmas special after them (ChristmasTests)
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9], PartsDatabase.SpecialTypes(nitro: false, hidden: false));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 13, 14], PartsDatabase.SpecialTypes(nitro: false, hidden: true));
        Assert.Equal(Enumerable.Range(1, 14), PartsDatabase.SpecialTypes(nitro: true, hidden: true));
        // the base game's catalogue has no Dashboard Mary or Tire Covers, and no special past the restored ones
        Assert.False(PartsDatabase.KnownSpecial(10, nitro: false));
        Assert.True(PartsDatabase.KnownSpecial(14, nitro: false));
        Assert.False(PartsDatabase.KnownSpecial(16, nitro: true));
    }

    [Fact]
    public void TheyHaveCommandLineNamesAndChecklistRows()
    {
        Assert.Equal(12, WeaponRestrictions.SpecialByName("fuzz"));
        Assert.Equal(12, WeaponRestrictions.SpecialByName("Fuzz-Buster"));
        Assert.Equal(13, WeaponRestrictions.SpecialByName("pipe"));
        Assert.Equal(14, WeaponRestrictions.SpecialByName("hubs"));
        Assert.Equal(14, WeaponRestrictions.SpecialByName("spc14"));
        var r = WeaponRestrictions.Parse("fuzz,spikes", null, out _)!;
        Assert.Equal([12, 14], r.Specials);
        Assert.Equal(Enumerable.Range(1, 15), WeaponRestrictions.Parse("specials", null, out _)!.Specials);
        foreach (bool nitro in new[] { false, true })
        {
            var rows = SpecialChecklist.ChecklistRows(nitro);
            Assert.Equal(Cut, rows.Where(x => x.Tier >= 12).Select(x => x.Name));
            // every row a box of its own on the art's grid, the cut ones last down the right half
            Assert.Equal(rows.Count, rows.Select(x => (x.Column, x.Row)).Distinct().Count());
            Assert.All(rows.Where(x => x.Tier >= 12), x => Assert.Equal(3, x.Column));
            var page = new SpecialChecklist(nitro);
            page.Toggle(rows.FindIndex(x => x.Tier == 14));
            Assert.Equal([14], page.Build());
        }
    }

    [Fact]
    public void TheGarageOffersThemOnlyWithHiddenContent()
    {
        foreach (var (dir, nitro) in new[] { (InstallDir, false), (NitroDir, true) })
        {
            if (dir is null) continue;
            var db = PartsDatabase.Build(new AssetVfs(new GameInstall(dir)));
            var off = ChassisRules.Catalogue(db, 0xc, nitro, hidden: false, "").Select(n => n.Part.Id).ToList();
            var on = ChassisRules.Catalogue(db, 0xc, nitro, hidden: true, "").Select(n => n.Part.Id).ToList();
            Assert.Equal(nitro ? 11 : 9, off.Count);
            Assert.DoesNotContain(off, Cut.Contains);
            Assert.Equal(off.Concat(Cut), on);
            Assert.Equal("spc14", db.ByStem("spc14")!.Stem);
        }
    }

    /// <summary>The server's check of a player's variant: a cut special is refused with Hidden Weapons &amp; Cars off, saying so, and taken with it on.</summary>
    [Fact]
    public void TheServerTakesThemOnlyWithHiddenContent()
    {
        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        var db = PartsDatabase.Build(vfs);
        var car = TripCar.FromVcf(vfs.Read("vppirna1.vcf"));
        car.Variant = "Spiky";
        car.Specials = [PartsDatabase.SpikedHubs, PartsDatabase.FuzzBuster, PartsDatabase.DobbsPipe];
        var vcf = car.ToVcf();
        Assert.Null(CarConfigCheck.Check(vfs, db, "vppirna", vcf, out var why));
        Assert.Contains("hidden special", why);
        Assert.Contains("Hidden Weapons & Cars off", why);
        Assert.NotNull(CarConfigCheck.Check(vfs, db, "vppirna", vcf, out why, allowHidden: true));
        var offered = I76.Formats.Shell.CarTable.OfferedStems(vfs.Install);
        Assert.Contains("hidden specials (Spiked Hubs, Fuzz-Buster, Dobbs Pipe)", HiddenContent.Check(vfs, offered, false, allow: false, "vppirna", [], car.Specials));
        Assert.Null(HiddenContent.Check(vfs, offered, false, allow: true, "vppirna", [], car.Specials));
        Assert.Contains("unknown special", HiddenContent.Check(vfs, offered, false, allow: true, "vppirna", [], [16]));
        // a stock car passes as before
        Assert.Null(HiddenContent.Check(vfs, offered, false, allow: false, "vppirna", [], [1, 2, 0]));
    }

    // ---- the cars ----

    private sealed class Flat : IGround
    {
        public (float Height, Vector3 Normal) Query(double x, double y, double z) => (0, Vector3.UnitY);
        public int SurfaceId(double x, double z) => 0;
        public Surface Surface(int id) => new(2f, 0.03f, 0, 0, 0);
    }

    /// <summary>A four-wheeled car with 100-point tyres (wheels at (±1, 0.5, ±1.5)), 1000 of armour and chassis a side, its engine running, at <paramref name="at"/>.</summary>
    private static Vehicle Car(SimWorld world, Vector3 at, params int[] specials)
    {
        var car = new Vehicle { Pos = new Double3(at.X, at.Y, at.Z) };
        car.Flags |= VehicleFlags.EngineOn;
        var d = car.Health = new VehicleDamage(car, false);
        (Wheel W, int Slot, float X, float Z)[] wheels = [(car.FrontRight, 0, 1, 1.5f), (car.FrontLeft, 1, -1, 1.5f), (car.RearRight, 4, 1, -1.5f), (car.RearLeft, 5, -1, -1.5f)];
        foreach (var (w, slot, x, z) in wheels)
        {
            w.Offset = new Vector3(x, 0.5f, z);
            w.InitSuspension();
            w.Grip = 1f; w.Rolling = 1f;
            d.Slots[slot] = new WheelPart(w, 100);
        }
        for (int i = 0; i < specials.Length; i++) d.Slots[17 + i] = new SpecialPart(specials[i]);
        for (int z = 0; z < 4; z++) { d.Armour[z] = d.ArmourMax[z] = d.ArmourMirror[z] = 1000; d.Chassis[z] = d.ChassisMax[z] = d.ChassisMirror[z] = 1000; }
        world.Vehicles.Add(car);
        return car;
    }

    private static (SimWorld World, Combat Combat, DamageModel Damage) World()
    {
        var world = new SimWorld(new Flat(), new CrtRand(1));
        var combat = new Combat(world, _ => null);
        return (world, combat, new DamageModel(world, combat));
    }

    // ---- the Fuzz-Buster ----

    [Fact]
    public void TheFuzzBusterHearsARadarThatHoldsTheCarAndItsBearing()
    {
        var (world, combat, _) = World();
        var me = Car(world, Vector3.Zero, PartsDatabase.FuzzBuster);
        var plain = Car(world, new Vector3(50, 0, 0));
        var enemy = Car(world, new Vector3(100, 0, 100));     // ahead and to the right
        combat.Frame(0.05f);
        Assert.Empty(combat.Fuzz);

        combat.RadarTarget[enemy] = me;
        combat.RadarTarget[me] = plain;
        combat.Frame(0.05f);
        var f = Assert.Single(combat.Fuzz);
        Assert.Same(me, f.Key);
        Assert.Equal(1, f.Value.Level);
        Assert.Equal(MathF.PI / 4, f.Value.Bearing, 3);

        // a police car's radar, or a radar-armed car's, is a missile ready: level 2
        enemy.HornLoops = true;
        combat.Frame(0.05f);
        Assert.Equal(2, combat.Fuzz[me].Level);

        // out of the radar's 600 m it holds nothing; dead, nothing either
        enemy.Pos = new Double3(700, 0, 0);
        combat.Frame(0.05f);
        Assert.Empty(combat.Fuzz);
        enemy.Pos = new Double3(100, 0, 100);
        enemy.Flags |= VehicleFlags.Dead;
        combat.Frame(0.05f);
        Assert.Empty(combat.Fuzz);
    }

    [Fact]
    public void OnlyAWorkingFuzzBusterHears()
    {
        var (world, combat, _) = World();
        var me = Car(world, Vector3.Zero, PartsDatabase.FuzzBuster);
        var other = Car(world, new Vector3(0, 0, 50));      // no Fuzz-Buster: never warned
        var enemy = Car(world, new Vector3(0, 0, -100));
        combat.RadarTarget[enemy] = me;
        combat.RadarTarget[me] = other;
        combat.Frame(0.05f);
        Assert.Equal(MathF.PI, MathF.Abs(combat.Fuzz[me].Bearing), 3);   // dead astern
        combat.RadarTarget[enemy] = other;
        combat.Frame(0.05f);
        Assert.Empty(combat.Fuzz);
        combat.RadarTarget[enemy] = me;
        ((SpecialPart)me.Health!.Slots[17]!).Hp = 0;
        combat.Frame(0.05f);
        Assert.Empty(combat.Fuzz);
    }

    /// <summary>A radar missile (the DrRadar, kind 8) flying at the car is the loudest warning, its bearing the missile's, until a jam drops it.</summary>
    [Fact]
    public void ARadarMissileInTheAirIsLevelThree()
    {
        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        var (world, combat, _) = World();
        var me = Car(world, Vector3.Zero, PartsDatabase.FuzzBuster);
        var shooter = Car(world, new Vector3(0, 0, 300));
        var def = GizmoDef.Read("gsradar.gdf", vfs.Read("gsradar.gdf"))!;
        var r = new Round
        {
            Kind = 8, Shooter = shooter, Def = def, Ord = def.Ordnance!, Pos = new Vector3(-200, 1, 0), Rot = Rows.Identity, LocalVel = Vector3.Zero, Life = 10, Target = me,
        };
        combat.Rounds.Add(r);
        combat.RadarTarget[shooter] = me;
        combat.Frame(0.05f);
        var f = combat.Fuzz[me];
        Assert.Equal(3, f.Level);
        Assert.Equal(-MathF.PI / 2, f.Bearing, 2);   // the missile, off to the left, not its shooter ahead
    }

    // ---- the Spiked Hubs ----

    /// <summary>A sideswipe at 15 m/s: the attacker's left flank by its front wheel along the victim's right front.</summary>
    private static (Vehicle Victim, Vehicle Attacker, DamageModel Dm, Contact Rec) Sideswipe(params int[] attackerSpecials)
    {
        var (world, _, dm) = World();
        var victim = Car(world, Vector3.Zero);
        var attacker = Car(world, new Vector3(2.2f, 0, 0.5f), attackerSpecials);
        attacker.Vel = new Vector3(0, 0, 15);
        // the victim's contact, in its frame, on its right side by the front wheel; the normal across the cars
        var rec = new Contact { Hit = true, Other = attacker, OtherMass = attacker.P.Mass, OtherVel = attacker.Vel, C = new Vector3(1f, 0.5f, 1.4f), N = new Vector3(-1, 0, 0), RelVel = attacker.Vel };
        return (victim, attacker, dm, rec);
    }

    [Fact]
    public void SpikesInASideswipeShredTheNearestTyreAndWearDown()
    {
        var (victim, attacker, dm, rec) = Sideswipe(PartsDatabase.SpikedHubs);
        var tyre = (WheelPart)victim.Health!.Slots[0]!;      // front right
        var spikes = (SpecialPart)attacker.Health!.Slots[17]!;
        dm.CarContact(victim, attacker, rec);
        Assert.Equal(100 - (int)(Specials.SpikeTyrePerSpeed * 15), tyre.Hp);
        Assert.Equal(9, spikes.Hp);
        // the side takes 1 a metre a second as an impact (the chassis), the ram itself nothing (the cars do not close)
        Assert.Equal(4000 - (int)(Specials.SpikeArmourPerSpeed * 15), victim.Health.Chassis.Sum());
        Assert.All(new[] { 1, 4, 5 }, s => Assert.Equal(100, victim.Health.Slots[s]!.Hp));
        // the tyre blows at a quarter; the spikes are worn out after ten bites and do nothing more
        for (int i = 0; i < 9; i++) dm.CarContact(victim, attacker, rec);
        Assert.Equal(0, spikes.Hp);
        Assert.True(victim.FrontRight.Blown);
        var rl = (WheelPart)victim.Health.Slots[5]!;
        var back = rec with { C = new Vector3(-1f, 0.5f, -1.4f) };
        attacker.Pos = new Double3(-2.2f, 0, -2.0f);
        dm.CarContact(victim, attacker, back);
        Assert.Equal(100, rl.Hp);
    }

    [Fact]
    public void ARamOrABareHubDoesNothingExtra()
    {
        // no spikes: the sideswipe takes nothing from the tyre
        var (victim, attacker, dm, rec) = Sideswipe();
        dm.CarContact(victim, attacker, rec);
        Assert.Equal(100, victim.Health!.Slots[0]!.Hp);
        // spikes, but a ram across (the cars closing sideways): the spikes miss
        (victim, attacker, dm, rec) = Sideswipe(PartsDatabase.SpikedHubs);
        attacker.Vel = new Vector3(-8, 0, 2);
        dm.CarContact(victim, attacker, rec with { OtherVel = attacker.Vel, RelVel = attacker.Vel });
        Assert.Equal(100, victim.Health!.Slots[0]!.Hp);
        Assert.Equal(10, attacker.Health!.Slots[17]!.Hp);
        // spikes, a slow scrape under 3 m/s: nothing
        attacker.Vel = new Vector3(0, 0, 2.5f);
        dm.CarContact(victim, attacker, rec);
        Assert.Equal(100, victim.Health!.Slots[0]!.Hp);
        // the front of the attacker (no hub there) against the victim's flank: nothing
        attacker.Vel = new Vector3(0, 0, 15);
        attacker.Pos = new Double3(1.2f, 0, -1.4f);
        dm.CarContact(victim, attacker, rec);
        Assert.Equal(100, victim.Health!.Slots[0]!.Hp);
    }

    [Fact]
    public void TheSideswipeTestIsTheAttackersFlankByAHub()
    {
        var (world, _, _) = World();
        var a = Car(world, Vector3.Zero);
        Assert.Equal(15f, Specials.SideswipeSpeed(a, new Vector3(1.1f, 0.5f, 1.2f), new Vector3(0, 0, -15)));   // right flank by the front wheel
        Assert.Equal(15f, Specials.SideswipeSpeed(a, new Vector3(-1.1f, 0.5f, -2.0f), new Vector3(0, 0, 15)));  // left flank by the rear wheel
        Assert.Equal(0f, Specials.SideswipeSpeed(a, new Vector3(1.1f, 0.5f, 0f), new Vector3(0, 0, 15)));       // mid-door: between the hubs
        Assert.Equal(0f, Specials.SideswipeSpeed(a, new Vector3(0.2f, 0.5f, 2.2f), new Vector3(0, 0, 15)));     // the nose
        Assert.Equal(0f, Specials.SideswipeSpeed(a, new Vector3(1.1f, 0.5f, 1.5f), new Vector3(12, 0, 10)));    // closing faster than passing
    }

    /// <summary>The pipe shows in the cockpit view with the 3D dash alone, while fitted and whole: not with the 2D dash, not in the binoculars, not from any other eye.</summary>
    [Fact]
    public void ThePipeShowsInTheCockpitViewAlone()
    {
        Assert.True(I76.Sim.Views.OwnCar.PipeShown(cockpitEye: true, dash3D: true, binoculars: false, fitted: true));
        Assert.False(I76.Sim.Views.OwnCar.PipeShown(cockpitEye: true, dash3D: false, binoculars: false, fitted: true));  // the 2D dash
        Assert.False(I76.Sim.Views.OwnCar.PipeShown(cockpitEye: true, dash3D: true, binoculars: true, fitted: true));
        Assert.False(I76.Sim.Views.OwnCar.PipeShown(cockpitEye: false, dash3D: true, binoculars: false, fitted: true));   // chase, hood, script camera
        Assert.False(I76.Sim.Views.OwnCar.PipeShown(cockpitEye: true, dash3D: true, binoculars: false, fitted: false));
        // a pipe broken by a hit (no hit points left) is no longer "whole"
        var (world, _, _) = World();
        var car = Car(world, Vector3.Zero, PartsDatabase.DobbsPipe);
        Assert.NotNull(Specials.Working(car, PartsDatabase.DobbsPipe));
        ((SpecialPart)car.Health!.Slots[17]!).Hp = 0;
        Assert.Null(Specials.Working(car, PartsDatabase.DobbsPipe));
    }

    /// <summary>
    /// A savestate keeps the specials' state: the worn spikes' and a broken Fuzz-Buster's hit points come back, and the restored game runs
    /// on as the original does (the Fuzz-Buster's warning is a per-frame output, made again by the next tick).
    /// </summary>
    [Fact]
    public void ASavestateKeepsTheirWear()
    {
        if (InstallDir is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        var car = TripCar.FromVcf(l.Vfs.Read("vppirna1.vcf"));
        car.Variant = "Worn";
        car.Specials = [PartsDatabase.FuzzBuster, PartsDatabase.DobbsPipe, PartsDatabase.SpikedHubs];
        AssetVfs.Addon["vppirna8.vcf"] = car.ToVcf();
        try
        {
            var b = SnapshotRig.BuildOf(dir, "m01", "vppirna8.vcf", melee: ["s05vdl02.vcf"]);
            var (s, setup) = SnapshotRig.Make(l, b, I76.Sim.Session.SimRate.R20, 5);
            for (int t = 0; t < 40; t++) { SnapshotRig.Tick(s); SnapshotRig.TakeEvents(s); }
            var me = setup.World.Player!;
            var slots = me.Health!.Slots;
            Assert.Equal([12, 13, 14], slots.Skip(17).OfType<SpecialPart>().Select(x => x.Type));
            ((SpecialPart)slots[19]!).Hp = 3;
            ((SpecialPart)slots[17]!).Hp = 0;
            var snap = s.Snapshot();
            var (fresh, freshSetup) = SnapshotRig.Make(l, b, I76.Sim.Session.SimRate.R20, 99);
            fresh.Restore(snap);
            var back = freshSetup.World.Player!.Health!.Slots;
            Assert.Equal((0, slots[18]!.Hp, 3), (back[17]!.Hp, back[18]!.Hp, back[19]!.Hp));
            for (int t = 0; t < 20; t++) { SnapshotRig.Tick(s); SnapshotRig.Tick(fresh); SnapshotRig.TakeEvents(s); SnapshotRig.TakeEvents(fresh); }
            Assert.Equal(s.StateHash(), fresh.StateHash());
        }
        finally { AssetVfs.Addon.TryRemove("vppirna8.vcf", out _); }
    }
}
