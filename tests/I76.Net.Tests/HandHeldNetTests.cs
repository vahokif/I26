using I76.Formats.Vfs;
using I76.Net;
using I76.Server;
using I76.Sim.Session;
using I76.Sim.Trip;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

/// <summary>
/// The hand-held weapons online (docs/hidden-content.md §6): a joiner's variant with one is refused unless the host allows hidden
/// content, and allowed, the client's own car carries it as the server's does, and the glance and the fire key work it: the server's
/// shots, the client's predicted ones drawn at once.
/// </summary>
public partial class CombatEffectsTests
{
    private static byte[] HandVariant(string install, HandKind hand)
    {
        var vfs = new AssetVfs(new GameInstall(install));
        var car = TripCar.FromVcf(vfs.Read("vppirna1.vcf"));
        car.Hand = HandWeapons.Of(hand).Key;
        car.Variant = "Hand " + hand;
        return car.ToVcf();
    }

    [Fact]
    public void AHandHeldNeedsTheHostsHiddenWeaponsAndCars()
    {
        if (HostTests.InstallDir is not { } install) return;
        var config = HandVariant(install, HandKind.Ingram);
        var off = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3 });
        Assert.Contains("Ingram 11", off.CheckJoin("vppirna2.vcf", config));
        var on = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3, AllowHidden = true });
        Assert.Null(on.CheckJoin("vppirna2.vcf", config));
        var restricted = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3, AllowHidden = true, Restrictions = WeaponRestrictions.Parse("ingram", null, out _)! });
        Assert.Contains("Restricted weapons: Ingram 11", restricted.CheckJoin("vppirna2.vcf", config));
    }

    [Theory]
    [InlineData(HandKind.SawedOff)]
    [InlineData(HandKind.Molotov)]
    [InlineData(HandKind.Pistol)]
    public void AClientsDriverFiresItsHandHeldOutOfTheWindow(HandKind hand)
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3, AllowHidden = true });
        var seat = host.Join("a", "vppirna2.vcf", 0, config: HandVariant(install, hand));
        var c = Connect(host, seat, HostTests.Mirror("m01"));
        var rig = new Rig(host, late: 3);
        rig.Clients.Add(c);
        bool fire = false;
        CarInput Input(Client _) => new() { Buttons = CarButtons.Cockpit | CarButtons.RaiseRightArm | (fire ? CarButtons.Fire : 0) };
        for (int i = 0; i < 30; i++) rig.Tick(Input);
        var own = c.Mirror.Own!.Vehicle;
        string key = HandWeapons.Of(hand).Key;
        Assert.Equal(key, seat.Player.Car.Armory!.Handguns[0]!.Def.File);
        Assert.Equal(key, own.Armory!.Handguns[0]!.Def.File);
        Assert.True(own.Arms.Ready(1), "the client's own arm is not up");
        fire = true;
        for (int i = 0; i < 60; i++) rig.Tick(Input);
        var server = rig.ServerShots.GetValueOrDefault(c) ?? [];
        var drawn = rig.DrawnShots.GetValueOrDefault(c) ?? [];
        output.WriteLine($"{hand}: the server fired {server.Count}, the client drew {drawn.Count} at once");
        Assert.True(server.Count >= 2, "the server fired no hand-held shots");
        Assert.Equal(server.Count, drawn.Count);
    }
}
