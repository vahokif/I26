using System.Diagnostics;
using I76.Server;
using Xunit;
using Xunit.Abstractions;

namespace I76.Net.Tests.Anet;

/// <summary>
/// The spectator feed of a host behind a NAT (docs/spectator-feed.md, "Behind a NAT"): a <see cref="NetMeleeServer"/> listed on an
/// anet server from behind one emulated NAT, read by a <see cref="SpectatorFeedClient"/> behind another through the server's
/// introduction and the hole punch, as a player's join is; asked directly, the host's NAT lets nothing in.
/// </summary>
public class SpectatorFeedPunchTests(ITestOutputHelper output)
{
    private readonly AnetMeleeTests.SafeLog log = new(output);

    private static bool Wait(Func<bool> done, double seconds, Action step)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            step();
            if (done()) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    [LoopbackAliasFact]
    public void AReaderBehindANatReadsAListedHostBehindAnotherThroughThePunch()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var srv = new FakeAnetServer();
        using var natA = new NatBox(1, NatBox.Mapping.EndpointIndependent);
        using var natB = new NatBox(2, NatBox.Mapping.EndpointIndependent);
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0, Name = "Watched melee", Bots = 2, Seed = 4, SpectatorFeed = true }, natA.Tunnel());
        server.Log += m => log.WriteLine($"server: {m}");
        server.ListOn([("127.0.0.1", srv.Port)], natA.PrivateOf(server.Port));
        server.Start();
        Assert.True(Wait(() => server.Anet!.AnyListed, 5, () => { }), server.AnetStatus);

        using var browser = new SessionBrowser(natB.Tunnel());
        SessionBrowser.Found? game = null;
        Assert.True(Wait(() => (game = browser.Sessions.FirstOrDefault(f => f.Anet is not null)) is not null, 5, () => { browser.List("127.0.0.1", srv.Port); browser.Poll(); }));

        // asked directly at its public address, the host's NAT filters the stranger out: nothing comes back
        using var direct = new SpectatorFeedClient(natB.Tunnel());
        direct.Connect(game!.Anet!.Session.Master.ToEndPoint());
        Wait(() => false, 2, direct.Poll);
        Assert.Equal(SpectatorState.Subscribing, direct.State);
        Assert.Equal(0, server.SpectatorReaders);
        direct.Dispose();

        using var reader = new SpectatorFeedClient(natB.Tunnel());
        reader.Log += m => log.WriteLine($"reader: {m}");
        var frames = new List<SpectatorFrame>();
        reader.Received += frames.Add;
        reader.ConnectVia("127.0.0.1", srv.Port, game.Anet.Session);
        Assert.True(Wait(() => frames.Any(f => f.Stream == SpectatorStream.Roster) && frames.Count(f => f.Stream == SpectatorStream.Observation) > 5, 25, reader.Poll),
            $"{reader.State} {reader.Failure}");
        Assert.Equal(natA.Public, reader.Host!.Address);
        Assert.True(server.Anet!.Servers.Count > 0);
        Assert.Equal(1, server.SpectatorReaders);
        // past the host's 10 s of probes the stream itself keeps both NATs open
        int before = frames.Count;
        Wait(() => false, 12, reader.Poll);
        Assert.Equal(SpectatorState.Streaming, reader.State);
        Assert.True(frames.Count > before + 50, $"{frames.Count - before} frames in 12 s");
        Assert.Equal(1, server.SpectatorReaders);
        log.WriteLine($"{reader.Frames} frames, {reader.Bytes} bytes; NAT A dropped {natA.Dropped}, NAT B {natB.Dropped}");
    }
}
