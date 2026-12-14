using I76.Server;
using Xunit;

namespace I76.Net.Tests;

/// <summary>
/// The port's driving rules in a network game (Solid Cliffs, Handbrake Keeps Steering, Engine Off Coasts; protocol 36): the host's for
/// the whole game, in a melee and in co-op; the join accept tells each client, whose prediction of its own car then steps as the
/// server's does.
/// </summary>
public class DrivingRulesNetTests
{
    private static JoinAccept Read(JoinAccept a)
    {
        var w = new NetWriter();
        a.Write(w);
        var r = new NetReader(w.Span);
        r.U8();
        var back = JoinAccept.Read(ref r);
        Assert.Equal(0, r.Remaining);
        return back;
    }

    [Fact]
    public void TheAcceptCarriesEachRule()
    {
        var acc = new JoinAccept(2, 17, "m05", 1234, "vppirna1.vcf", false, 0, 0, 5, [], []);
        Assert.Equal((false, false, false), (Read(acc).SolidCliffs, Read(acc).HandbrakeKeepsSteering, Read(acc).EngineOffCoasts));
        Assert.Equal((true, false, false), (Read(acc with { SolidCliffs = true }) is var a ? (a.SolidCliffs, a.HandbrakeKeepsSteering, a.EngineOffCoasts) : default));
        Assert.Equal((false, true, false), (Read(acc with { HandbrakeKeepsSteering = true }) is var b ? (b.SolidCliffs, b.HandbrakeKeepsSteering, b.EngineOffCoasts) : default));
        Assert.Equal((false, false, true), (Read(acc with { EngineOffCoasts = true }) is var c ? (c.SolidCliffs, c.HandbrakeKeepsSteering, c.EngineOffCoasts) : default));
    }

    [Fact]
    public void TheHostsRulesAreTheServersWorldsAndTheMirrorsPrediction()
    {
        if (HostTests.InstallDir is not { } dir) return;
        var off = new MeleeHost(new ServerOptions { Install = dir, Arena = "m01" });
        Assert.Equal((false, false, false), (off.Setup.World.SolidCliffs, off.Setup.World.HandbrakeKeepsSteering, off.Setup.World.EngineOffCoasts));
        var on = new MeleeHost(new ServerOptions { Install = dir, Arena = "m01", SolidCliffs = true, HandbrakeKeepsSteering = true, EngineOffCoasts = true });
        Assert.Equal((true, true, true), (on.Setup.World.SolidCliffs, on.Setup.World.HandbrakeKeepsSteering, on.Setup.World.EngineOffCoasts));
        var acc = new JoinAccept(2, 17, "m01", 0, "vppirna1.vcf", false, 0, 0, 5, [], []) { SolidCliffs = true, HandbrakeKeepsSteering = true, EngineOffCoasts = true };
        var mirror = new ClientWorld(HostTests.Mirror("m01"), Read(acc));
        Assert.Equal((true, true, true), (mirror.Setup.World.SolidCliffs, mirror.Setup.World.HandbrakeKeepsSteering, mirror.Setup.World.EngineOffCoasts));
    }

    /// <summary>A host migration's successor reads the options from the savestate's extras (JSON): the rules go with them.</summary>
    [Fact]
    public void AHostMigrationsOptionsKeepTheRules()
    {
        var json = new System.Text.Json.JsonSerializerOptions { IncludeFields = true };
        var o = new ServerOptions { Install = "", Arena = "m01", SolidCliffs = true, HandbrakeKeepsSteering = true, EngineOffCoasts = true };
        var back = System.Text.Json.JsonSerializer.Deserialize<ServerOptions>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(o, json), json)!;
        Assert.Equal((true, true, true), (back.SolidCliffs, back.HandbrakeKeepsSteering, back.EngineOffCoasts));
    }
}
