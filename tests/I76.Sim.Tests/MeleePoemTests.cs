using I76.Sim.Missions;
using I76.Sim.Session;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// The poetry key in a melee. The original's key handler calls the poetry routine whatever the game, and only a network game
/// turns it off; in a single-player Auto Melee the request, a poem and a sign-off go out as in a mission (the poem from nobody:
/// an arena has no FSM actor labelled taurus). Nitro's key says the driver's next line (an N arena's driver is Taurus).
/// </summary>
public class MeleePoemTests
{
    private static List<string> Press(SimSession s, int at = 20, int ticks = 40)
    {
        var said = new List<string>();
        s.Script!.Host.Cb.Started += l => said.Add(l.Name);
        for (int i = 0; i < ticks; i++) SnapshotRig.Tick(s, hotkeys: false, extra: (t, _) => t == at ? CarCommands.Poem : CarCommands.None);
        return said;
    }

    [Fact]
    public void ASinglePlayerMeleeAsksForAPoem_ANetworkMeleeDoesNot()
    {
        if (SnapshotRig.Install is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        var (s, _) = SnapshotRig.Make(l, SnapshotRig.BuildOf(dir, "m01", "vppirna1.vcf", melee: ["vcgcour1.vcf"]), SimRate.R20, 1);
        Assert.Equal([Poetry.RequestLine], Press(s));
        var q = s.Script!.Host.Cb.Queue;
        Assert.Equal(3, q.Count);
        Assert.Same(s.Script.Host.Player, q[0].Speaker);
        Assert.StartsWith("POSTA", q[1].Name);
        Assert.Null(q[1].Speaker);                              // no Taurus in an arena: the poem comes from nobody
        Assert.StartsWith("GDSGC4", q[2].Name);
        Assert.Same(s.Script.Host.Player, q[2].Speaker);
        Assert.All(q, x => Assert.True(x.Poem));
        // the radio is busy with the poem: another press does nothing
        var before = q.Select(x => x.Name).ToList();
        Press(s, s.Ticks + 1, 5);
        Assert.Equal(before, s.Script.Host.Cb.Queue.Select(x => x.Name).ToList());

        var (net, _) = SnapshotRig.Make(l, SnapshotRig.BuildOf(dir, "m02", melee: [], rules: new MeleeRules { Network = true }), SimRate.R20, 1, [("vppirna1.vcf", 0)]);
        Assert.Empty(Press(net));
        Assert.True(net.Script!.Host.Cb.Empty);
    }

    [Fact]
    public void ANitroMeleeSaysTheDriversLine()
    {
        if (SnapshotRig.NitroInstall is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        var (s, _) = SnapshotRig.Make(l, SnapshotRig.BuildOf(dir, "n01", "vppirna1.vcf", melee: ["vcgcour1.vcf"]), SimRate.R20, 1);
        var said = Press(s);
        Assert.Single(said);
        Assert.StartsWith("rltau", said[0], StringComparison.OrdinalIgnoreCase);
    }
}
