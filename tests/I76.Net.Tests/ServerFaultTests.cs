using I76.Net;
using I76.Server;
using Xunit;

namespace I76.Net.Tests;

/// <summary>
/// A server that stops on a fault (a failed tick or network poll) tells its players at once: it went quiet with its socket still
/// answering, so its players stayed joined with nothing more coming (a players' report: a host's game "was running fine til it
/// crashed", "network poll failed" in the host's log and "Migrating host..." on the host's own screen).
/// </summary>
public class ServerFaultTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static bool Wait(Func<bool> done, Action poll, int ms = 20000)
    {
        for (int t = 0; t < ms / 10 && !done(); t++) { poll(); Thread.Sleep(10); }
        return done();
    }

    /// <summary>In a game nobody takes over, the players are told why at once.</summary>
    [Fact]
    public void AServerThatStopsOnAFaultTellsItsPlayersAtOnce()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0 });
        server.Log += m => output.WriteLine($"[server] {m}");
        server.Log += m => { if (m.StartsWith("chat: Plain: fault", StringComparison.Ordinal)) throw new InvalidOperationException("injected"); };
        server.Start();
        using var c = new MeleeClient();
        c.Connect("127.0.0.1", server.Port, "Plain", "vppirna1.vcf");
        Assert.True(Wait(() => c.State == ClientState.Joined && c.Snapshots.Count > 5, c.Poll));
        var cut = System.Diagnostics.Stopwatch.StartNew();
        c.SendChat("fault");
        Assert.True(Wait(() => c.State == ClientState.Disconnected, c.Poll, 10000), $"still {c.State}");
        output.WriteLine($"told after {cut.Elapsed.TotalSeconds:0.00} s: {c.Reason}");
        Assert.Equal("the server stopped (InvalidOperationException)", c.Reason);
        Assert.True(cut.Elapsed.TotalSeconds < 2);
        Assert.IsType<InvalidOperationException>(server.Fault);
    }
}
