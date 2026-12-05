using System.Text;
using I76.Formats.Vfs;
using I76.Net;
using I76.Server;
using I76.Sim.Session;
using I76.Sim.Trip;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

/// <summary>
/// The restored cut weapons in a network melee (docs/hidden-content.md §6): the server refuses them unless the host allows hidden
/// content, or when its restrictions name them; the Unhappiness Delivery System's puddles and the cars it sets burning reach every
/// client, and the burns go over the wire and back.
/// </summary>
public partial class CombatEffectsTests
{
    /// <summary>The Piranha with the Napalm Hose (vppirna2) with <paramref name="gdf"/> in the hose's place: a player's own variant.</summary>
    private static byte[] Variant(AssetVfs vfs, string gdf)
    {
        var d = (byte[])vfs.Read("vppirna2.vcf").Clone();
        var from = Encoding.Latin1.GetBytes("gfheavy.gdf");
        int at = d.AsSpan().IndexOf(from);
        if (at < 0) at = d.AsSpan().IndexOf(Encoding.Latin1.GetBytes("GFHEAVY.GDF"));
        Assert.True(at >= 0, "vppirna2 has no Napalm Hose");
        Array.Clear(d, at, 13);
        Encoding.Latin1.GetBytes(gdf).CopyTo(d, at);
        return d;
    }

    [Fact]
    public void TheServerRefusesTheRestoredWeaponsUnlessTheHostAllowsThem()
    {
        if (HostTests.InstallDir is not { } install) return;
        var vfs = new AssetVfs(new GameInstall(install));
        foreach (var (gdf, key, name) in new[] { ("gfuds.gdf", (5, 4), "Unhappiness DS"), ("gcdevolv.gdf", (2, 9), "Devolver") })
        {
            var cfg = Variant(vfs, gdf);
            var off = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 1 });
            Assert.Contains("Hidden Weapons", off.CheckJoin("vppirna2.vcf", cfg));
            var on = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 1, AllowHidden = true });
            Assert.Null(on.CheckJoin("vppirna2.vcf", cfg));
            var restricted = new MeleeHost(new ServerOptions
            {
                Install = install, Arena = "m01", Seed = 1, AllowHidden = true, Restrictions = WeaponRestrictions.Normalize(false, [key]),
            });
            Assert.Contains(name, restricted.CheckJoin("vppirna2.vcf", cfg));
        }
    }

    /// <summary>
    /// A player's Unhappiness Delivery System on a network melee: its stream and its puddles (fire drops) are on the other player's
    /// client, and a car the server sets burning burns on every client's view until the server's burn is out.
    /// </summary>
    [Fact]
    public void ThePuddlesAndTheBurnsShowOnEveryClient()
    {
        if (HostTests.InstallDir is not { } install) return;
        var vfs = new AssetVfs(new GameInstall(install));
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3, AllowHidden = true });
        var a = host.Join("a", "vppirna2.vcf", 0, config: Variant(vfs, "gfuds.gdf"));
        var b = host.Join("b", "vppirna1.vcf", 0);
        var ca = Connect(host, a, HostTests.Mirror("m01"));
        var cb = Connect(host, b, HostTests.Mirror("m01"));
        var rig = new Rig(host, late: 2);
        rig.Clients.Add(ca);
        rig.Clients.Add(cb);
        var uds = a.Player.Car.Armory!.Weapons.First(w => I76.Formats.Bwd2.RestoredWeapons.IsUds(w.Def));
        var key = Key(a.Player.Car, w => w == uds);
        for (int i = 0; i < 40; i++) rig.Tick(c => c == ca ? new CarInput { Buttons = key } : default);
        Assert.True(host.Setup.Combat.Flames.Single(f => f.Owner == a.Player.Car).Count <= Combat.UdsLinks);
        int puddles = host.Setup.Combat.Rounds.Count(r => r.Kind == 0x11);
        Assert.True(puddles >= 3, $"{puddles} puddles");
        Assert.InRange(cb.Combat.Rounds.Count(r => r.Kind == 0x11 && I76.Formats.Bwd2.RestoredWeapons.IsUds(r.Def)), puddles - 2, puddles);
        Assert.Contains(cb.Combat.Flames, f => f.Owner == cb.Mirror.Car(a.CarSerial) && f.Count <= Combat.UdsLinks);

        // b's car set burning on the server: both clients draw it burning, then not once it is out
        host.Setup.Combat.Ignite(b.Player.Car, a.Player.Car, uds.Damage, b.Player.Car.Pos.ToVector3());
        for (int i = 0; i < 5; i++) rig.Tick(_ => default);
        var bOnA = ca.Mirror.Car(b.CarSerial);
        Assert.Contains(ca.Combat.Burns, x => x.Car == bOnA && x.Left > 3f);
        Assert.Contains(cb.Combat.Burns, x => x.Car == cb.Mirror.Own!.Vehicle);
        for (int i = 0; i < (int)(4.5f / host.Session.TickSeconds); i++) rig.Tick(_ => default);
        Assert.Empty(host.Setup.Combat.Burns);
        Assert.Empty(ca.Combat.Burns);
        Assert.Empty(cb.Combat.Burns);
        output.WriteLine($"{puddles} puddles");
    }

    [Fact]
    public void TheBurnsRoundTrip()
    {
        var w = new NetWriter();
        Snapshot.WriteHeader(w, 100, 95, null);
        Snapshot.WriteBody(w, [], [], burns: [new BurnState(5, BurnState.Quantize(4f)), new BurnState(300, BurnState.Quantize(0.01f))]);
        var r = new NetReader(w.Span);
        Assert.Equal((byte)MsgType.Snapshot, r.U8());
        var s = Snapshot.Read(ref r);
        Assert.Equal([new BurnState(5, 64), new BurnState(300, 1)], s.Burns);
        Assert.Equal(4f, s.Burns[0].Seconds);
    }
}
