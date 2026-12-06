using System.Numerics;
using I76.Formats.Bwd2;
using I76.Formats.Vegetation;
using I76.Formats.Vfs;
using I76.Sim.Math;
using I76.Sim.Rng;
using I76.Sim.Save;
using I76.Sim.Session;
using I76.Sim.Terrain;
using I76.Sim.Trip;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>The restored Smoke Screen (Combat.Smoke.cs, CutWeapons; docs/hidden-content.md §6): its definition, the cloud, and what smoke hides.</summary>
public class SmokeScreenTests
{
    private static string? Dir(string v) => Environment.GetEnvironmentVariable(v) is { Length: > 0 } d && Directory.Exists(d) ? d : null;
    private static string? Base => Dir("I76_INSTALL");
    private static string? Nitro => Dir("I76_NITRO_INSTALL");
    private const float Dt = 102f / 2048f;

    private sealed class Flat : IGround
    {
        public (float Height, Vector3 Normal) Query(double x, double y, double z) => (0, Vector3.UnitY);
        public int SurfaceId(double x, double z) => 0;
        public Surface Surface(int id) => new(2f, 0.03f, 0, 0, 0);
    }

    private sealed class Sink : IDamageSink
    {
        public readonly List<object> Hits = [];
        public void Apply(object victim, DamagePacket p, Vector3 hitLocal) => Hits.Add(victim);
    }

    private static GizmoDef Smoke(AssetVfs vfs) => GizmoDef.Read(CutWeapons.SmokeScreen, vfs.Read(CutWeapons.SmokeScreen))!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDefinitionIsMadeFromTheOilSlickAndOfferedOnlyWithHiddenContent(bool nitro)
    {
        if ((nitro ? Nitro : Base) is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        Assert.True(vfs.Exists("gsmoke.gdf"));
        Assert.Contains("gsmoke.gdf", vfs.Names, StringComparer.OrdinalIgnoreCase);
        Assert.False(vfs.InArchive("gsmoke.gdf"));
        var g = Smoke(vfs);
        Assert.Equal(("Smoke Screen", 6u, 1u, Combat.SmokeKind, 10u, 10f, 1f), (g.Name, g.Class, g.Tier, g.Kind, g.Ammo, g.Life, g.Rate));
        Assert.Equal(("doil.wav", 0u, "3smokescrn_on", "3smokescrn_off"), (g.FireSound, g.SoundMode, g.PlateOn, g.PlateOff));
        Assert.Equal((Combat.SmokeKind, 0u), (g.Ordnance!.Kind, g.Ordnance.Mask));
        Assert.Equal(0u, g.Damage);
        // the garage's part: a dropper, the cloud blueprint, its weight
        var part = PartsDatabase.Build(vfs).ByStem("gsmoke.gdf")!;
        Assert.Equal(("Smoke Screen", 8, "drp02", 6, 1, 55f), (part.Id, part.Type, part.Code, part.Class, part.Tier, part.Weight));
        Assert.Equal((6, 1), WeaponRestrictions.KeyOf(vfs, "gsmoke.gdf"));
        Assert.Equal("Smoke Screen", HiddenContent.WeaponName(vfs, "gsmoke"));
        // hidden by both front ends' stock pickers, natk or not; the setting offers it
        Assert.True(HiddenContent.ShellHides("gsmoke.gdf", nitro));
        Assert.True(HiddenContent.ShellHides("gsmoke.gdf", nitro, natk: true));
        Assert.True(HiddenContent.IsComplete("gsmoke"));
        var db = PartsDatabase.Build(vfs);
        Assert.DoesNotContain(ChassisRules.Catalogue(db, 8, nitro, hidden: false, "car"), n => n.Part.Id == "Smoke Screen");
        Assert.Contains(ChassisRules.Catalogue(db, 8, nitro, hidden: true, "car"), n => n.Part.Id == "Smoke Screen");
        // the server's rule: refused with the setting off, let in with it on
        var offered = new HashSet<string>(["vppirna"], StringComparer.OrdinalIgnoreCase);
        Assert.Contains("hidden weapons (Smoke Screen)", HiddenContent.Check(vfs, offered, nitro, false, "vppirna", ["goilslck.gdf", "gsmoke.gdf"]));
        Assert.Null(HiddenContent.Check(vfs, offered, nitro, true, "vppirna", ["gsmoke.gdf"]));
        // the restrictions: by its name, (6, 1), and the droppers
        Assert.True(WeaponRestrictions.Parse("gsmoke", vfs, out _)!.Restricts(6, 1));
        Assert.True(WeaponRestrictions.Parse("droppers", vfs, out _)!.Restricts(6, 1));
        Assert.False(WeaponRestrictions.Parse("goilslck", vfs, out _)!.Restricts(6, 1));
    }

    /// <summary>
    /// WEAPON RESTRICTIONS: on neither game's weapons page (the base game's droppers keep their place, the Car-E-Racer too) but on
    /// the restored weapons' page (MORE), under its droppers' header.
    /// </summary>
    [Fact]
    public void TheChecklistPutsItOnTheRestoredWeaponsPage()
    {
        foreach (var dir in new[] { Base, Nitro })
        {
            if (dir is null) continue;
            var vfs = new AssetVfs(new GameInstall(dir));
            bool nitro = vfs.Install.IsNitro;
            var main = RestrictionChecklist.FromInstall(vfs, nitro);
            Assert.DoesNotContain(main, r => r is { Class: 6, Tier: 1 });
            if (!nitro)
            {
                Assert.Equal(12, main.Single(r => r.IsHeader && r.Class == 6).Row);
                Assert.Contains(main, r => r is { Class: 6, Tier: 6 });
            }
            var more = RestrictionChecklist.RestoredRows(vfs);
            var smoke = Assert.Single(more, r => r is { Class: 6, Tier: 1 });
            Assert.Equal(("Smoke Screen", 4), (smoke.Name, smoke.Column));
            Assert.Contains(more, r => r.IsHeader && r.Class == 6 && r.Column == 3 && r.Row < smoke.Row);
        }
    }

    /// <summary>A car with the Smoke Screen on its dropper mount (the Piranha's oil slick taken off), the only human, on flat ground.</summary>
    private static (SimWorld World, Vehicle Car, Combat Combat, AssetVfs Vfs, int Index) Rig(string dir)
    {
        var vfs = new AssetVfs(new GameInstall(dir));
        var world = new SimWorld(new Flat(), new CrtRand(1));
        var car = VehicleFactory.Create(vfs, "vppirna3.vcf");
        world.Vehicles.Add(car);
        world.Player = car;
        var a = car.Armory!;
        var oil = a.Weapons.First(w => w.Def.Kind == 0xc);
        var smoke = Armory.Mount(Smoke(vfs), oil.Hardpoint);
        a.Weapons[a.Weapons.IndexOf(oil)] = smoke;
        a.LoadOrder[a.LoadOrder.IndexOf(oil)] = smoke;
        var combat = new Combat(world, n => vfs.TryRead(n) is { } d ? EffectDef.Read(n, d) : null) { Damage = new Sink() };
        return (world, car, combat, vfs, a.Weapons.IndexOf(smoke));
    }

    /// <summary>
    /// Held, it lays a cloud a second (at the tick the key goes down, then every second), each behind the car on the ground,
    /// one charge each, with the oil's hiss once a cloud; ten charges, then it clicks dry.
    /// </summary>
    [Fact]
    public void HeldItLaysACloudASecondBehindTheCarUntilItsTenChargesAreGone()
    {
        if (Base is not { } dir) return;
        var (_, car, combat, _, i) = Rig(dir);
        var a = car.Armory!;
        var keys = new bool[5]; keys[i] = true;
        var laid = new List<int>();
        int shots = 0;
        for (int t = 0; t < (int)(14 / Dt); t++)
        {
            a.PlayerTriggers(false, keys);
            int before = combat.Rounds.Count(r => r.Kind == Combat.SmokeKind);
            combat.Frame(Dt);
            shots += combat.Events.OfType<ShotFired>().Count(s => s.Weapon.Def.FireSound == "doil.wav");
            if (combat.Rounds.Count(r => r.Kind == Combat.SmokeKind) > before) laid.Add(t);
            if (t == 0)
            {
                var c = Assert.Single(combat.Rounds);
                Assert.Equal(0f, c.Pos.Y);
                Assert.True(c.Pos.Z < -1.5f, $"behind: {c.Pos}");
                Assert.True(c.Settled);
            }
            combat.Events.Clear();
        }
        Assert.Equal(10, laid.Count);
        Assert.Equal(10, shots);
        Assert.Equal(0, a.Weapons[i].Ammo);
        Assert.All(laid.Zip(laid.Skip(1)), p => Assert.InRange((p.Second - p.First) * Dt, 0.95f, 1.06f));
    }

    /// <summary>
    /// A cloud grows from a third of its radius to all of it in 2 s, drifts with the breeze, and thins away over its last
    /// 3 s; its life over, it is gone. Its age is the distance it drifted (what the snapshot carries).
    /// </summary>
    [Fact]
    public void ACloudGrowsDriftsAndThinsAwayOverItsLife()
    {
        Assert.Equal(Combat.SmokeRadius * Combat.SmokeStart, Combat.SmokeRadiusAt(0, 10));
        Assert.Equal(Combat.SmokeRadius, Combat.SmokeRadiusAt(2, 10));
        Assert.Equal(Combat.SmokeRadius, Combat.SmokeRadiusAt(7, 10));
        Assert.Equal(Combat.SmokeRadius / 2, Combat.SmokeRadiusAt(8.5f, 10), 4);
        Assert.Equal(0f, Combat.SmokeRadiusAt(10, 10));
        if (Base is not { } dir) return;
        var (_, car, combat, _, i) = Rig(dir);
        var keys = new bool[5]; keys[i] = true;
        car.Armory!.PlayerTriggers(false, keys);
        combat.Frame(Dt);
        var c = Assert.Single(combat.Rounds);
        var start = c.Pos;
        int n = (int)(5 / Dt);
        for (int t = 0; t < n; t++) combat.Frame(Dt);
        var drift = c.Pos - start;
        var wind = new Vector3(Wind.Direction.X, 0, Wind.Direction.Y);
        Assert.Equal(Wind.Breeze * n * Dt, drift.Length(), 2);
        Assert.True(Vector3.Dot(Vector3.Normalize(drift), wind) > 0.9999f);
        Assert.Equal(c.Age, Combat.SmokeAge(c), 3);
        Assert.Equal(Combat.SmokeRadius, Combat.SmokeRadiusOf(c));
        for (int t = 0; t < (int)(6 / Dt); t++) combat.Frame(Dt);
        Assert.Empty(combat.Rounds);
    }

    /// <summary>A full-grown cloud of the rig's shooter at a point on the ground, as if laid 2 s ago.</summary>
    private static Round Cloud(Vehicle owner, GizmoDef def, Vector3 at) => new()
    {
        Kind = Combat.SmokeKind, Shooter = owner, Def = def, Ord = def.Ordnance!, Pos = at, PrevPos = at,
        Rot = new Rows(new Vector3(-Wind.Direction.Y, 0, Wind.Direction.X), Vector3.UnitY, new Vector3(Wind.Direction.X, 0, Wind.Direction.Y)),
        Life = def.Life - 2, Age = 2, Travelled = 2 * Combat.SmokeDrift, Settled = true,
    };

    private static Weapon Front(GizmoDef def) => new()
    {
        Def = def, Hardpoint = new Hardpoint("front", 1, 1, 1, new Transform([1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 1, 2])),
        MountKind = 1, MuzzlePos = new(0, 1, 2), BaseRot = Rows.Identity, Hp = 10, MaxHp = 10, Damage = (int)def.Damage, Ammo = 10,
    };

    /// <summary>A shooter with one missile on its front, a target ahead driving away, and the smoke definition.</summary>
    private static (SimWorld World, Combat C, Vehicle Shooter, Vehicle Target, Weapon W, GizmoDef Smoke) Missile(AssetVfs vfs, string gdf)
    {
        var world = new SimWorld(new Flat(), new CrtRand(1));
        var shooter = VehicleFactory.Create(vfs, "vppirna1.vcf");
        var target = VehicleFactory.Create(vfs, "vppirna1.vcf");
        world.Vehicles.Add(shooter); world.Vehicles.Add(target);
        world.Player = shooter;
        target.Pos = new Double3(0, 0, 60);
        target.Flags |= VehicleFlags.EngineOn;
        var w = Front(GizmoDef.Read(gdf, vfs.Read(gdf))!);
        shooter.Armory!.Weapons.Clear();
        shooter.Armory.Weapons.Add(w);
        shooter.Armory.Selected = 0;
        var combat = new Combat(world, n => vfs.TryRead(n) is { } d ? EffectDef.Read(n, d) : null) { Damage = new Sink() };
        return (world, combat, shooter, target, w, Smoke(vfs));
    }

    /// <summary>An Aim-Nein (heat, kind 3) picks no car through smoke at launch, and one locked in flight is let go when smoke comes between.</summary>
    [Fact]
    public void AHeatSeekerNeitherPicksNorKeepsACarThroughSmoke()
    {
        if (Base is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        var (_, combat, shooter, target, w, smoke) = Missile(vfs, "gsheat.gdf");
        combat.Rounds.Add(Cloud(target, smoke, new Vector3(0, 0, 30)));
        w.Trigger = true;
        combat.Frame(Dt);
        var m = Assert.Single(combat.Rounds, r => r.Kind == 3);
        Assert.Null(m.Target);

        (_, combat, shooter, target, w, smoke) = Missile(vfs, "gsheat.gdf");
        w.Trigger = true;
        combat.Frame(Dt);
        m = Assert.Single(combat.Rounds, r => r.Kind == 3);
        Assert.Same(target, m.Target);
        combat.Rounds.Add(Cloud(target, smoke, new Vector3(0, 0, 40)));
        combat.Frame(Dt);
        Assert.Null(m.Target);
    }

    /// <summary>A Dr. Radar (kind 8) lets its target go when smoke comes between, as it lets a jammer go.</summary>
    [Fact]
    public void ARadarMissileLetsGoWhenSmokeComesBetween()
    {
        if (Base is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        var (_, combat, shooter, target, w, smoke) = Missile(vfs, "gsradar.gdf");
        combat.RadarTarget[shooter] = target;
        w.Trigger = true;
        combat.Frame(Dt);
        var m = Assert.Single(combat.Rounds, r => r.Kind == 8);
        Assert.Same(target, m.Target);
        for (int t = 0; t < 5; t++) combat.Frame(Dt);
        Assert.Same(target, m.Target);
        combat.Rounds.Add(Cloud(target, smoke, new Vector3(0, 0, 45)));
        combat.Frame(Dt);
        Assert.Null(m.Target);
    }

    /// <summary>
    /// The radar's target list skips a car in smoke (T, E, Q), and a selected target is dropped the tick smoke comes between;
    /// the scope still lists it as a contact. Smoke beside the line hides nothing.
    /// </summary>
    [Fact]
    public void TheRadarSkipsACarInSmokeAndDropsItsTarget()
    {
        if (Base is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        var (_, combat, shooter, target, _, smoke) = Missile(vfs, "gsradar.gdf");
        combat.Team = v => v == target ? 1 : 0;
        combat.MeleeActive = true;
        Assert.Same(target, combat.NearestEnemy(shooter));
        combat.RadarTarget[shooter] = target;
        var beside = Cloud(target, smoke, new Vector3(20, 0, 30));
        combat.Rounds.Add(beside);
        combat.Frame(Dt);
        Assert.Same(target, combat.RadarTarget[shooter]);
        Assert.Same(target, combat.FrontalTarget(shooter));
        combat.Rounds.Remove(beside);
        combat.Rounds.Add(Cloud(target, smoke, new Vector3((float)target.Pos.X, 0, (float)target.Pos.Z)));
        Assert.True(combat.Obscured(shooter, target));
        Assert.Null(combat.NearestEnemy(shooter));
        Assert.Null(combat.FrontalTarget(shooter));
        Assert.DoesNotContain(target, combat.Contacts(shooter));
        Assert.True(combat.IsContact(shooter, target));
        combat.Frame(Dt);
        Assert.Null(combat.RadarTarget[shooter]);
    }

    /// <summary>
    /// An A.I. radar holds no target through smoke (its turrets fall off it); its fire decision fires no guided missile
    /// through it, and its guns fire less often (a quarter of the skill, half the accuracy: at skill 1 about half as often).
    /// </summary>
    [Fact]
    public void TheAiHoldsNoTargetAndFiresNoGuidedMissileThroughSmoke()
    {
        if (Base is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        var (world, combat, ai, target, w, smoke) = Missile(vfs, "gsradar.gdf");
        world.Player = target;
        combat.RadarTarget[ai] = target;
        Assert.Same(target, combat.TargetFor(ai, 4));
        int Fires(Weapon weapon) => Enumerable.Range(0, 3000).Count(_ => combat.AiShouldFire(ai, target, weapon, 1f, 1f));
        int guided = Fires(w);
        var gun = Front(GizmoDef.Read("gmlight.gdf", vfs.Read("gmlight.gdf"))!);
        target.Pos = new Double3(0, 0, 20);
        int guns = Fires(gun);
        target.Pos = new Double3(0, 0, 60);
        combat.Rounds.Add(Cloud(target, smoke, new Vector3(0, 0, 30)));
        Assert.Null(combat.TargetFor(ai, 4));
        Assert.Equal(0, Fires(w));
        target.Pos = new Double3(0, 0, 20);
        combat.Rounds[0].Pos = new Vector3(0, 0, 10);
        int gunsInSmoke = Fires(gun);
        Assert.True(guided > 100, $"guided {guided}");
        Assert.True(gunsInSmoke < guns * 3 / 4 && gunsInSmoke > 0, $"guns {guns}, in smoke {gunsInSmoke}");
    }

    /// <summary>The 4Get-U-Not's lock (Nitro) does not build on a car behind smoke; with the smoke gone it locks in 1.6 s.</summary>
    [Fact]
    public void TheFourGetUNotsLockDoesNotBuildThroughSmoke()
    {
        if (Nitro is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        var (_, combat, shooter, target, w, smoke) = Missile(vfs, "gs4get.gdf");
        var cloud = Cloud(target, smoke, new Vector3(0, 0, 30));
        combat.Rounds.Add(cloud);
        for (int t = 0; t < 40; t++) combat.Frame(Dt);
        Assert.Equal(0f, w.LockTime);
        combat.Rounds.Remove(cloud);
        for (int t = 0; t < 40; t++) combat.Frame(Dt);
        Assert.True(w.LockTime >= Combat.LockSeconds, $"lock {w.LockTime}");
    }

    /// <summary>
    /// The savestate: a session whose car laid clouds (the Smoke Screen swapped onto t01's car's dropper mount) stores and
    /// restores them, and the restored session goes on tick for tick as the first (no new state: the cloud is a round).
    /// </summary>
    [Fact]
    public void CloudsRoundTripThroughASnapshot()
    {
        if (SnapshotRig.Install is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        var (s, _) = SnapshotRig.Make(l, SnapshotRig.BuildOf(dir, "m01", car: "vppirna3.vcf"), SimRate.R20, 3);
        var p = s.World.Player!;
        var oil = p.Armory!.LoadOrder.First(w => w.Def.Kind == 0xc);
        Assert.NotNull(DevTools.SwapWeapon(s, p, oil.Hardpoint.Id, Smoke(l.Vfs)));
        int i = p.Armory.Weapons.FindIndex(w => w.Def.Kind == Combat.SmokeKind);
        var key = (CarButtons)((uint)CarButtons.Hardpoint1 << i);
        void Tick(bool press)
        {
            var input = SnapshotRig.Input(s.Ticks, 0, hotkeys: false);
            input.Buttons = (input.Buttons & ~(CarButtons)((uint)CarButtons.Hardpoint1 * 31u)) | (press ? key : 0);
            s.Tick([input]);
            SnapshotRig.TakeEvents(s);
        }
        for (int t = 0; t < 60; t++) Tick(t is 10 or 40);
        Assert.Equal(2, s.Combat!.Rounds.Count(r => r.Kind == Combat.SmokeKind));
        var snap = s.Snapshot();
        var dump = StateDump.Of(s);
        List<ulong> Go(int n)
        {
            var list = new List<ulong>();
            for (int t = 0; t < n; t++) { Tick(t == 30); list.Add(s.StateHash()); }
            return list;
        }
        var first = Go(250);
        s.Restore(snap);
        SnapshotRig.TakeEvents(s);
        Assert.Null(StateDump.FirstDifference(dump, StateDump.Of(s)));
        Assert.Equal(2, s.Combat.Rounds.Count(r => r.Kind == Combat.SmokeKind));
        Assert.Equal(first, Go(250));
    }
}
