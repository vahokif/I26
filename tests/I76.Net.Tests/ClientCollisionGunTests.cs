using I76.Net;
using I76.Server;
using Xunit;

namespace I76.Net.Tests;

public partial class CoopNetTests
{
    /// <summary>A gun emplacement killed keeps its burnt shape as its collider.</summary>
    [Fact]
    public void AnEmplacementTheHostKillsCollapsesOnTheClientToo()
    {
        if (HostTests.InstallDir is null) return;
        var (g, hal) = Joined("t11");
        using var _ = g;
        var o = g.Server.Invoke(h => h.Setup.Statics.Objects.First(x => x.Vehicle?.Emplacement is not null && x.Remains is not null));
        g.Server.Invoke(h => { h.Setup.Damage.KillEmplacement(o.Vehicle!); return 0; });
        Assert.True(g.Server.Invoke(h => o.Collapsed));
        AssertSame(g, hal, $"{o.Name} killed");
    }

    /// <summary>A gun emplacement's hit points reach the clients, so its health bar goes down as it is shot (#282: it stayed white until the gun blew up).</summary>
    [Fact]
    public void ADamagedEmplacementsHealthBarGoesDownOnTheClient()
    {
        if (HostTests.InstallDir is null) return;
        var (g, hal) = Joined("t11");
        using var _ = g;
        var (id, max) = g.Server.Invoke(h =>
        {
            var gun = h.Setup.Statics.Objects.First(x => x.Vehicle?.Emplacement is not null).Vehicle!;
            gun.Emplacement!.Hp = gun.Emplacement.MaxHp / 4;
            return (gun.NetId & 0xffffff, gun.Emplacement.MaxHp);
        });
        g.Wait(() => hal.Mirror!.Cars.GetValueOrDefault(id)?.Vehicle.Emplacement?.Hp == max / 4, 5000);
        var seen = hal.Mirror!.Cars[id].Vehicle;
        Assert.Equal(max / 4, seen.Emplacement!.Hp);
        Assert.Equal(max / 4 / (float)max, I76.Sim.Damage.HealthGauge.Fraction(seen), 4);
    }

    /// <summary>A player who joins after the damage is done holds the scenery as it now stands (structures, signs, a dead gun).</summary>
    [Fact]
    public void AClientWhoJoinsLateHoldsTheDamagedSceneryToo()
    {
        if (HostTests.InstallDir is null) return;
        var (g, hal) = Joined("t11");
        using var _ = g;
        var (st, sign, gun) = g.Server.Invoke(h => (h.Setup.Statics.Objects.First(x => x.Vehicle is null && x.Type != 4 && x.Nodes.Any(n => n.Damageable)),
            h.Setup.Statics.Objects.First(x => x.Type == 4), h.Setup.Statics.Objects.First(x => x.Vehicle?.Emplacement is not null && x.Remains is not null)));
        g.Server.Invoke(h => { h.Setup.Damage.DestroyStructure(st); h.Setup.Damage.KnockSign(sign); h.Setup.Damage.KillEmplacement(gun.Vehicle!); return 0; });
        g.Wait(() => false, 500);
        var ann = g.Join("Ann");
        AssertSame(g, ann, "a late joiner");
    }
}
