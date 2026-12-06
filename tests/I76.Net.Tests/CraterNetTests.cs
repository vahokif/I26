using System.Numerics;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using I76.Net;
using I76.Server;
using I76.Sim.Session;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

public partial class CombatEffectsTests
{
    /// <summary>The car's Landmines swapped for the Craterizer in place (the server's car and the client's copy of it alike).</summary>
    private static void Craterizer(Vehicle car, GizmoDef def)
    {
        var a = car.Armory!;
        int i = a.LoadOrder.FindIndex(w => w.Def.Kind == 0xf);
        Assert.True(i >= 0, "the car has no Landmines");
        a.LoadOrder[i] = Armory.Mount(def, a.LoadOrder[i].Hardpoint);
        a.Sort();
    }

    /// <summary>
    /// A Craterizer bomb dropped in a network melee (the Craterizer, docs/deviations.md): the server blows it and stamps the crater; the
    /// client hears of it by the blast's impact alone (no message of its own) and stamps the same crater in its copy of the arena, so
    /// its own car's prediction drives on the same ground: the two grounds agree to the bit round it.
    /// </summary>
    [Fact]
    public void AClientStampsTheServersCrater()
    {
        if (HostTests.InstallDir is not { } install) return;
        var vfs = new AssetVfs(new GameInstall(install));
        var def = GizmoDef.Read(CutWeapons.CraterizerFile, vfs.Read(CutWeapons.CraterizerFile))!;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3 });
        var seat = host.Join("a", "vppirna1.vcf", 0);
        var c = Connect(host, seat, HostTests.Mirror("m01"));
        var rig = new Rig(host, late: 4);
        rig.Clients.Add(c);
        Craterizer(seat.Player.Car, def);
        rig.Tick(_ => default);
        Craterizer(c.Mirror.Own!.Vehicle, def);
        var key = Key(seat.Player.Car, w => w.Def.Kind == Combat.CraterKind);
        int t = 0;
        CarInput Input(Client _) => new() { Buttons = CarButtons.ThrottleUp | (t is 10 or 11 ? key : 0) };
        for (; t < 140; t++) rig.Tick(Input);
        var server = host.Setup.World.Craters!;
        var client = c.Mirror.Setup.World.Craters!;
        var crater = Assert.Single(server.Stamps);
        Assert.Equal(server.Stamps, client.Stamps);
        Assert.Contains(rig.Impacts[c], i => i.Kind == Combat.CraterKind);
        for (float dx = -9; dx <= 9; dx += 1.5f)
            for (float dz = -9; dz <= 9; dz += 1.5f)
            {
                double x = crater.X + dx, z = crater.Z + dz;
                Assert.Equal(host.Setup.World.Ground.Query(x, 200, z), c.Mirror.Setup.World.Ground.Query(x, 200, z));
            }
        output.WriteLine($"crater at {crater.X:0.00}, {crater.Z:0.00} on the server and the client");
    }
}
