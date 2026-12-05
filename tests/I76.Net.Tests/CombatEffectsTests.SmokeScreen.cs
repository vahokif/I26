using System.Numerics;
using I76.Formats.Vfs;
using I76.Server;
using I76.Sim.Session;
using I76.Sim.Trip;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

public partial class CombatEffectsTests
{
    /// <summary>
    /// The restored Smoke Screen online (m01): the server refuses a car carrying it unless the host allows hidden content, and
    /// refuses it under a restriction of it; allowed, a's cloud is the server's round and reaches both clients, where it is the
    /// same cloud (place, radius by its age from the snapshot's distance, so the same lines hidden), the shooter's own
    /// predicted copy giving way to it; its life over, it is gone everywhere.
    /// </summary>
    [Fact]
    public void TheSmokeScreenIsTheHostsToAllowAndItsCloudIsTheSameOnEveryClient()
    {
        if (HostTests.InstallDir is not { } install) return;
        var vfs = new AssetVfs(new GameInstall(install));
        var vcf = System.Text.Encoding.Latin1.GetString(vfs.Read("vppirna3.vcf"));
        Assert.Contains("goilslck.gdf", vcf);
        var config = System.Text.Encoding.Latin1.GetBytes(vcf.Replace("goilslck.gdf", "gsmoke.gdf\0\0"));
        var off = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3 });
        Assert.Contains("Smoke Screen", off.CheckJoin("vppirna3.vcf", config));
        var restricted = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3, AllowHidden = true, Restrictions = WeaponRestrictions.Parse("gsmoke", vfs, out _)! });
        Assert.Contains("Restricted weapons: Smoke Screen", restricted.CheckJoin("vppirna3.vcf", config));

        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3, AllowHidden = true });
        Assert.Null(host.CheckJoin("vppirna3.vcf", config));
        var a = host.Join("a", "vppirna3.vcf", 0, null, config);
        var b = host.Join("b", "vppirna1.vcf", 0);
        var ca = Connect(host, a, HostTests.Mirror("m01"));
        var cb = Connect(host, b, HostTests.Mirror("m01"));
        var rig = new Rig(host, late: 3);
        rig.Clients.Add(ca);
        rig.Clients.Add(cb);
        var key = Key(a.Player.Car, w => w.Def.Kind == Combat.SmokeKind);
        for (int i = 0; i < 10; i++) rig.Tick(_ => default);
        rig.Tick(c => c == ca ? new CarInput { Buttons = key } : default);
        Assert.Contains(ca.Combat.PredictedRounds, r => r.Kind == Combat.SmokeKind);
        for (int i = 0; i < 50; i++) rig.Tick(_ => default);
        var cloud = Assert.Single(host.Setup.Combat.Rounds, r => r.Kind == Combat.SmokeKind);
        float rad = Combat.SmokeRadiusOf(cloud);
        Assert.Equal(Combat.SmokeRadius, rad);
        foreach (var c in new[] { ca, cb })
        {
            var seen = Assert.Single(c.Combat.Rounds, r => r.Kind == Combat.SmokeKind);
            // three ticks late: the server's cloud a breath further on, the same size
            output.WriteLine($"server {cloud.Pos} r {rad}, client {seen.Pos} r {Combat.SmokeRadiusOf(seen)} age {Combat.SmokeAge(seen):0.00} vs {Combat.SmokeAge(cloud):0.00}");
            Assert.True(new Vector2(seen.Pos.X - cloud.Pos.X, seen.Pos.Z - cloud.Pos.Z).Length() < 0.5f, $"{seen.Pos} vs {cloud.Pos}");
            // on the ground it was over then (it drifts up and down the slopes)
            Assert.Equal(host.Setup.World.Ground.Query(seen.Pos.X, seen.Pos.Y + 2, seen.Pos.Z).Height, seen.Pos.Y, 1);
            Assert.Equal(rad, Combat.SmokeRadiusOf(seen), 1);
            Assert.InRange(Combat.SmokeAge(cloud) - Combat.SmokeAge(seen), 0f, 0.4f);
            var through = (cloud.Pos + new Vector3(-20, 1, 0), cloud.Pos + new Vector3(20, 1, 0));
            Assert.True(c.Combat.Obscured(through.Item1, through.Item2));
            Assert.True(host.Setup.Combat.Obscured(through.Item1, through.Item2));
        }
        Assert.DoesNotContain(ca.Combat.PredictedRounds, r => r.Kind == Combat.SmokeKind);
        Assert.Equal(1, ca.Predictor!.Shots!.HandedOver);
        for (int i = 0; i < (int)(9 / host.Session.TickSeconds); i++) rig.Tick(_ => default);
        Assert.DoesNotContain(host.Setup.Combat.Rounds, r => r.Kind == Combat.SmokeKind);
        Assert.DoesNotContain(ca.Combat.Rounds, r => r.Kind == Combat.SmokeKind);
        Assert.DoesNotContain(cb.Combat.Rounds, r => r.Kind == Combat.SmokeKind);
    }
}
