using System.Numerics;
using I76.Editor;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Mission.Edit;
using I76.Formats.Vfs;
using I76.Sim.Fsm;
using I76.Sim.Missions;
using I76.Sim.Rng;
using I76.Sim.Session;
using I76.Sim.Vehicles;
using Xunit;
using Xunit.Abstractions;

namespace I76.Sim.Tests;

/// <summary>
/// A melee arena's own vehicles (placed cars, helicopters, gun emplacements). The original's object loader makes them in a melee
/// as in a mission; a single-player melee orders every AI car to attack the player each frame (its guns fire at the player), and
/// a network melee gives them no order and holds its guns' fire.
/// </summary>
public class MeleeMapVehicleTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "i26-meleeveh-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private static string? Dir(string v) => Environment.GetEnvironmentVariable(v) is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static Placement P(string name, uint type, string? def, uint flags = 0)
    {
        var raw = new byte[0x64];
        BitConverter.GetBytes(type).CopyTo(raw, 0x5c);
        BitConverter.GetBytes(flags).CopyTo(raw, 0x60);
        return new Placement(new PlacedObject(name, 0, [1, 0, 0, 0, 1, 0, 0, 0, 1], Vector3.Zero, raw), def);
    }

    [Fact]
    public void AnArenaMakesItsVcfPlacementsButNotItsKeywordsOrThePlayersCar()
    {
        Assert.True(MissionSetup.MapVehicle(P("vcpolic1", 1, "vcpolic1.vcf", 0x20000)));
        Assert.True(MissionSetup.MapVehicle(P("vxturr1", 8, "vxturr1.vcf")));
        Assert.True(MissionSetup.MapVehicle(P("VXUFO1", 9, "VXUFO1.vcf")));
        Assert.True(MissionSetup.MapVehicle(P("vxturr1", 1, "vxturr1.vcf")));   // a gun placed as a car (clonecyn.cbt) is made too
        // the loader's tables, not objects
        Assert.False(MissionSetup.MapVehicle(P("spawn", 1, null)));
        Assert.False(MissionSetup.MapVehicle(P("#spawn2", 1, null)));
        Assert.False(MissionSetup.MapVehicle(P("SPAWN", 1, "spawn.vcf")));
        Assert.False(MissionSetup.MapVehicle(P("regen", 1, "regen.vcf")));
        Assert.False(MissionSetup.MapVehicle(P("check7", 1, "check7.vcf")));
        // scenery, a class id the loader makes nothing of, and a player's placement (the melee builds the player at a spawn)
        Assert.False(MissionSetup.MapVehicle(P("bhbarn1", 2, "bhbarn1.sdf")));
        Assert.False(MissionSetup.MapVehicle(P("vcpolic1", 0x30, "vcpolic1.vcf")));
        Assert.False(MissionSetup.MapVehicle(P("vppirna1", 1, "vppirna1.vcf", 0x10010)));
        // a .vcf placed with a scenery class id: the loader opens its name's .sdf and makes nothing (DIVER's BeAsT map, a sign)
        foreach (uint scenery in new uint[] { 2, 3, 4, 7, 0xa, 0xb, 0xc })
            Assert.False(MissionSetup.MapVehicle(P("vcpolic1", scenery, "vcpolic1.vcf", 0x20000)));
    }

    /// <summary>
    /// A synthetic arena as a custom map can have it: the police car placed with the sign's class id (4) and a building's (2) beside
    /// one placed as a car, and a street light placed with a car's class id (1). The original's loader adds the extension by the
    /// class id (.vcf for 1, 8 and 9, .sdf for the rest) and makes nothing when that file is not there: the sign-class car is not
    /// drawn, not solid, no vehicle and no script object, in a melee and in a mission alike.
    /// </summary>
    [Fact]
    public void AVehiclePlacedWithASceneryClassIdIsNeverMade()
    {
        if (Dir("I76_NITRO_INSTALL") is not { } real) return;
        var install = new GameInstall(Scratch(real));
        var addon = Path.Combine(_root, "install", "addon");
        var (project, _) = NewMap.CreateFlat(addon, "signcar", "Sign car", 2, 10, nitro: true);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var spawn = project.Mission.Objects.First().Position;
        project.Mission.Objects.Add(MapObject.Create("vcpolic1", 4, spawn + new Vector3(0, 0, 40), 0, 0x20000));
        project.Mission.Objects.Add(MapObject.Create("vcpolic1", 2, spawn + new Vector3(20, 0, 40), 0, 0x20000));
        project.Mission.Objects.Add(MapObject.Create("vcpolic1", 1, spawn + new Vector3(-20, 0, 40), 0, 0x20000));
        project.Mission.Objects.Add(MapObject.Create("bczlite3", 1, spawn + new Vector3(0, 0, -40)));
        string mission = project.SaveTo(addon).First(f => f.EndsWith(".cbt"));

        var w = new MissionWorld(vfs, asm, mission);
        var refused = w.Placements.Where(p => p.Refused).Select(p => (p.Object.Name, p.Object.ObjectType, p.Definition)).ToList();
        Assert.Equal([("vcpolic1", 4u, "vcpolic1.vcf"), ("vcpolic1", 2u, "vcpolic1.vcf"), ("bczlite3", 1u, "bczlite3.sdf")], refused);

        foreach (bool melee in new[] { true, false })
        {
            var setup = MissionSetup.Build(vfs, new MissionWorld(vfs, asm, mission), asm, "vppirna1.vcf", script: false, rand: new CrtRand(1),
                melee: melee ? [] : null, seed: 1);
            var police = setup.World.Vehicles.Where(v => string.Equals(v.Definition, "vcpolic1.vcf", StringComparison.OrdinalIgnoreCase)).ToList();
            log.WriteLine($"{(melee ? "melee" : "mission")}: {setup.World.Vehicles.Count} vehicles, police at x {string.Join(", ", police.Select(v => $"{v.Pos.X - spawn.X:0}"))}");
            Assert.Single(police);
            Assert.InRange(police[0].Pos.X - spawn.X, -21, -19);                                           // the one placed as a car
            Assert.DoesNotContain(setup.Statics.Objects, o => o.Name.Equals("vcpolic1", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(setup.Statics.Objects, o => o.Name.Equals("bczlite3", StringComparison.OrdinalIgnoreCase));
            Assert.Single(setup.Entities, e => e.Name == "vcpolic1");
            Assert.DoesNotContain(setup.Entities, e => e.Name == "bczlite3");
            if (melee) Assert.Single(setup.Melee!.MapCars);
        }
    }

    private string Scratch(string real)
    {
        var dir = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(dir, "addon"));
        foreach (var e in Directory.EnumerateFileSystemEntries(real))
        {
            string name = Path.GetFileName(e);
            if (name.Equals("addon", StringComparison.OrdinalIgnoreCase)) continue;
            if (Directory.Exists(e)) Directory.CreateSymbolicLink(Path.Combine(dir, name), e); else File.CreateSymbolicLink(Path.Combine(dir, name), e);
        }
        return dir;
    }

    private sealed record Arena(AssetVfs Vfs, ModelAssembler Asm, string Mission, Vector3 Spawn, string Car, string Gun, string Heli);

    /// <summary>A flat Nitro arena made by the editor: a spawn, an enemy car 60 m ahead, a gun emplacement 45 m to the right, a helicopter 80 m to the left.</summary>
    private Arena? MakeArena()
    {
        if (Dir("I76_NITRO_INSTALL") is not { } real) return null;
        var install = new GameInstall(Scratch(real));
        var addon = Path.Combine(_root, "install", "addon");
        var (project, _) = NewMap.CreateFlat(addon, "mapveh", "Map vehicles", 2, 10, nitro: true);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        string Pick(params string[] names) => names.First(n => vfs.Exists(n + ".vcf"));
        string car = Pick("vcpolic1", "vppirna1"), gun = Pick("vxturr1", "mg3turr", "c4turr"), heli = Pick("vxufo1", "vhelif", "vuchuey1");
        var spawn = project.Mission.Objects.First().Position;
        project.Mission.Objects.Add(MapObject.Create(car, 1, spawn + new Vector3(0, 0, 60), MathF.PI, 0x20000));
        project.Mission.Objects.Add(MapObject.Create(gun, 8, spawn + new Vector3(45, 0, 10), 0));
        project.Mission.Objects.Add(MapObject.Create(heli, 9, spawn + new Vector3(-80, 0, 20), 0, 0x20000));
        string mission = project.SaveTo(addon).First(f => f.EndsWith(".cbt"));
        return new Arena(vfs, asm, mission, spawn, car, gun, heli);
    }

    private static MissionSetup Build(Arena a, IReadOnlyList<string> roster, MeleeRules? rules = null) =>
        MissionSetup.Build(a.Vfs, new MissionWorld(a.Vfs, a.Asm, a.Mission), a.Asm, "vppirna1.vcf", script: false, rand: new CrtRand(1), melee: roster, meleeRules: rules, seed: 1);

    private static Vehicle Of(MissionSetup s, string def) =>
        s.World.Vehicles.Single(v => string.Equals(v.Definition, def + ".vcf", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void ASinglePlayerMeleeMakesTheArenasVehiclesAndTheyAttackThePlayer()
    {
        if (MakeArena() is not { } a) return;
        var setup = Build(a, []);
        var game = setup.Melee!;
        var car = Of(setup, a.Car);
        var gun = Of(setup, a.Gun);
        var heli = Of(setup, a.Heli);
        Assert.True(gun.IsEmplacement);
        Assert.True(heli.IsHeli);
        // the AI's list: the car and the helicopter, not the gun
        Assert.Equal([car, heli], game.MapCars.Select(e => e.Vehicle!).OrderBy(v => v == heli));
        Assert.Contains(setup.Cars, c => c.Item3 == car);
        game.Start();
        var s = new SimSession(setup, SessionOptions.SinglePlayer, SimRate.FromLabel(28));
        var player = setup.World.Player!;
        s.AddDriver(player);
        var host = setup.Script!.Host;
        double gap0 = Vector3.Distance(car.Pos.ToVector3(), player.Pos.ToVector3());
        bool gunFired = false;
        for (int f = 1; f <= 28 * 12; f++)
        {
            var i = new CarInput();
            if (f is >= 10 and <= 20) i.Commands = CarCommands.StartEngine;   // the guns aim at a player whose engine runs
            s.Tick([i]);
            setup.Damage.Events.Clear();
            gunFired |= setup.Combat.Rounds.Any(r => r.Shooter == gun);
        }
        double gap = Vector3.Distance(car.Pos.ToVector3(), player.Pos.ToVector3());
        log.WriteLine($"car {gap0:0.0} m -> {gap:0.0} m, order {host.Of(car)!.Order}; heli order {host.Of(heli)!.Order}, height {heli.Pos.Y - a.Spawn.Y:0.0}; gun fired {gunFired}");
        Assert.Equal(AiOrder.Attack, host.Of(car)!.Order);
        Assert.Equal(AiOrder.Attack, host.Of(heli)!.Order);
        Assert.Null(host.Of(gun)!.Order);
        Assert.True(gap < gap0 - 10 || car.Speed > 3, $"the car came no nearer: {gap0:0.0} -> {gap:0.0} m");
        Assert.True(gunFired, "the gun emplacement never fired at the player");
        Assert.Equal(3, game.Aggression);
    }

    [Fact]
    public void AnArenaCarsWreckLeavesAndCountsTowardTheWave()
    {
        if (MakeArena() is not { } a) return;
        var setup = Build(a, ["vppirna1.vcf"]);
        var game = setup.Melee!;
        game.Start();
        var s = new SimSession(setup, SessionOptions.SinglePlayer, SimRate.FromLabel(28));
        s.AddDriver(setup.World.Player!);
        var car = Of(setup, a.Car);
        var removed = new List<Vehicle>();
        game.Removed += removed.Add;
        s.Tick([new CarInput()]);
        setup.Damage.Destroy(car);
        // the opponents' rule: the wreck leaves 10 s after the death, and the last of a wave's count to leave brings the next wave
        for (int f = 0; f < 28 * 9; f++) { s.Tick([new CarInput()]); setup.Damage.Events.Clear(); }
        Assert.DoesNotContain(car, removed);
        for (int f = 0; f < 28 * 3; f++) { s.Tick([new CarInput()]); setup.Damage.Events.Clear(); }
        Assert.Contains(car, removed);
        Assert.True(game.MapCars.Single(e => e.Vehicle == car).Removed);
        Assert.Equal(2, game.Aggression);   // one roster car alive, one arena car gone: the count reached 0, the roster came again
        Assert.Equal(0, game.Kills);         // nobody's kill
    }

    [Fact]
    public void ANetworkMeleeMakesTheArenasVehiclesButGivesThemNoOrders()
    {
        if (MakeArena() is not { } a) return;
        var setup = Build(a, [], new MeleeRules { Network = true });
        var game = setup.Melee!;
        var car = Of(setup, a.Car);
        var gun = Of(setup, a.Gun);
        var heli = Of(setup, a.Heli);
        Assert.Null(setup.World.Player);
        Assert.True(gun.IsEmplacement);
        Assert.Equal(20f, heli.Heli!.Height);   // a network session's post-load lifts a helicopter at once
        game.Start();
        var s = new SimSession(setup, SessionOptions.Network, SimRate.FromLabel(20));
        var p = game.AddPlayer("vppirna1.vcf", "one");
        s.AddDriver(p.Car);
        var at0 = car.Pos.ToVector3();
        bool gunFired = false;
        for (int f = 1; f <= 20 * 10; f++)
        {
            var i = new CarInput();
            if (f is >= 10 and <= 20) i.Commands = CarCommands.StartEngine;
            s.Tick([i]);
            setup.Damage.Events.Clear();
            gunFired |= setup.Combat.Rounds.Any(r => r.Shooter == gun);
        }
        var host = setup.Script!.Host;
        Assert.Null(host.Of(car)!.Order);
        Assert.Null(host.Of(heli)!.Order);
        Assert.False(gunFired);
        Assert.True(Vector3.Distance(at0, car.Pos.ToVector3()) < 1, $"the car moved {Vector3.Distance(at0, car.Pos.ToVector3()):0.00} m");
    }
}
