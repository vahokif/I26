using System.Numerics;
using I76.Editor;
using I76.Formats.Assembly;
using I76.Formats.Mission.Edit;
using I76.Formats.Vfs;
using I76.Net;
using I76.Server;
using I76.Sim.Missions;
using I76.Sim.Session;
using Xunit;

namespace I76.Net.Tests;

/// <summary>
/// A network melee on an arena with vehicles of its own (a placed car, a gun emplacement): the server makes them as the original's
/// object loader does, gives them no order and holds the gun's fire; a client's mirror has the same vehicles under the server's
/// serials, built by its own mission build (the gun with its collider), not as plain cars.
/// </summary>
public sealed class MapVehicleNetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "i26-netmapveh-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private static string? NitroDir =>
        Environment.GetEnvironmentVariable("I76_NITRO_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    /// <summary>A scratch Nitro install (links) whose addon holds a flat arena with a police car 60 m ahead of the spawn and a gun 45 m to its right.</summary>
    private string? Install(out string car, out string gun)
    {
        car = gun = "";
        if (NitroDir is not { } real) return null;
        var dir = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(dir, "addon"));
        foreach (var e in Directory.EnumerateFileSystemEntries(real))
        {
            string name = Path.GetFileName(e);
            if (name.Equals("addon", StringComparison.OrdinalIgnoreCase)) continue;
            if (Directory.Exists(e)) Directory.CreateSymbolicLink(Path.Combine(dir, name), e); else File.CreateSymbolicLink(Path.Combine(dir, name), e);
        }
        var vfs = new AssetVfs(new GameInstall(dir));
        car = new[] { "vcpolic1", "vppirna1" }.First(n => vfs.Exists(n + ".vcf"));
        gun = new[] { "vxturr1", "mg3turr", "c4turr" }.First(n => vfs.Exists(n + ".vcf"));
        var addon = Path.Combine(dir, "addon");
        var (project, _) = NewMap.CreateFlat(addon, "netveh", "Net vehicles", 2, 10, nitro: true);
        var spawn = project.Mission.Objects.First().Position;
        project.Mission.Objects.Add(MapObject.Create(car, 1, spawn + new Vector3(0, 0, 60), MathF.PI, 0x20000));
        project.Mission.Objects.Add(MapObject.Create(gun, 8, spawn + new Vector3(45, 0, 10), 0));
        project.SaveTo(addon);
        return dir;
    }

    [Fact]
    public void TheServerMakesTheArenasVehiclesAndTheClientMirrorsThem()
    {
        if (Install(out var car, out var gun) is not { } dir) return;
        var host = new MeleeHost(new ServerOptions { Install = dir, Arena = "netveh" });
        var me = host.Join("me", "vppirna1.vcf", 0);
        var world = host.Setup.World;
        var hc = world.Vehicles.Single(v => string.Equals(v.Definition, car + ".vcf", StringComparison.OrdinalIgnoreCase));
        var hg = world.Vehicles.Single(v => string.Equals(v.Definition, gun + ".vcf", StringComparison.OrdinalIgnoreCase));
        Assert.True(hg.IsEmplacement);
        var accept = host.AcceptFor(me);
        var arena = accept.Cars.Where(c => c.Owner < 0).Select(c => c.Def.ToLowerInvariant()).Order().ToList();
        Assert.Equal(new[] { car + ".vcf", gun + ".vcf" }.Order(), arena);

        // the client: its own build of the arena, the server's serials
        var install = new GameInstall(dir);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var mirrorSetup = MissionSetup.Build(vfs, new MissionWorld(vfs, asm, install.FindMission("netveh")!), asm, melee: [], meleeRules: new MeleeRules { Network = true });
        var built = mirrorSetup.World.Vehicles.ToList();
        var mirror = new ClientWorld(mirrorSetup, accept);
        int gunSerial = hg.NetId & 0xffffff, carSerial = hc.NetId & 0xffffff;
        Assert.Contains(mirror.Cars[gunSerial].Vehicle, built);
        Assert.Contains(mirror.Cars[carSerial].Vehicle, built);
        Assert.NotNull(mirror.Cars[gunSerial].Vehicle.Emplacement?.Collider);
        Assert.Null(mirror.Cars[gunSerial].StandInFor);

        // the server's game: no orders, the gun holds its fire, the car stands
        var at0 = hc.Pos.ToVector3();
        bool fired = false;
        for (uint t = 1; t <= 200; t++)
        {
            me.Inputs.Add(new InputMessage(t, [new CarInput { Commands = t is >= 10 and <= 20 ? CarCommands.StartEngine : 0 }]));
            host.Step();
            fired |= host.Setup.Combat.Rounds.Any(r => r.Shooter == hg);
        }
        var h = host.Setup.Script!.Host;
        Assert.Null(h.Of(hc)!.Order);
        Assert.False(fired);
        Assert.True(Vector3.Distance(at0, hc.Pos.ToVector3()) < 1);
    }
}
