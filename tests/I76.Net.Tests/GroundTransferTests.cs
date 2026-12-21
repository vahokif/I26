using I76.Formats.Assembly;
using I76.Net;
using I76.Server;
using I76.Sim.Session;
using Xunit;
using Xunit.Abstractions;

namespace I76.Net.Tests;

/// <summary>
/// The host's Smooth Terrain ground grid at the join (protocol 34, docs/multiplayer.md "The ground"): a client without it downloads it
/// before its seat, one with it is seated after one round trip; the mirror then drives on the host's grid, and the client's prediction
/// of its own car on that ground is the server's car bit for bit.
/// </summary>
[Collection("GroundGrids")]
public class GroundTransferTests(ITestOutputHelper output)
{
    /// <summary>
    /// A server with Smooth Terrain offers its grid: a client that lacks it downloads it (checked against the hash) and is seated; a second
    /// client, which now has it, is seated without a download. Both mirrors drive on the host's grid (no mismatch to tell).
    /// </summary>
    [Fact]
    public void AClientWithoutTheGridDownloadsItAndOneWithItDoesNot()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m03", Port = 0, SmoothTerrain = true });
        server.Log += m => output.WriteLine($"[server] {m}");
        var grid = server.Host.Ground;
        Assert.NotNull(grid);
        server.Start();
        using var a = new MeleeClient { HasGround = _ => false };
        a.Log += m => output.WriteLine($"[a] {m}");
        a.Connect("127.0.0.1", server.Port, "Alice", "vppirna1.vcf");
        Pump(() => a.State == ClientState.Joined, 3000, a);
        Assert.Equal(ClientState.Joined, a.State);
        Assert.Equal(1, a.GroundDownloads);
        Assert.Equal(1, server.GroundDownloads);
        Assert.Equal(grid!.Hash, a.Accept!.GroundHash);
        Assert.True(GroundStore.Has(grid.Hash));
        using var b = new MeleeClient();
        b.Connect("127.0.0.1", server.Port, "Bob", "vppirna1.vcf");
        Pump(() => b.State == ClientState.Joined, 500, b, a);
        Assert.Equal(ClientState.Joined, b.State);
        Assert.Equal(0, b.GroundDownloads);
        Assert.Equal(1, server.GroundDownloads);
        var mirror = new ClientWorld(HostTests.Mirror("m03"), a.Accept);
        Assert.Equal(grid.Hash, I76.Sim.SimWorld.TerrainOf(mirror.Setup.World.Ground)!.Grid!.Hash);
        Assert.Null(mirror.GroundMismatch());
    }

    /// <summary>
    /// The grid as a client gets it (packed, sent in pieces, checked, kept, opened for the mirror's ground: a grid object of its own, not
    /// the host's) drives the client's prediction to the server's car bit for bit over a minute's scripted drive on M01's smoothed ground.
    /// A piece out of place, or bytes that do not hash to the offer, are refused.
    /// </summary>
    [Fact]
    public void TheDownloadedGridPredictsTheServersCarExactly()
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 7, SmoothTerrain = true });
        var grid = host.Ground!;
        var packed = grid.Packed().GetAwaiter().GetResult();
        // the download: the pieces in order, checked against the offer's hash
        var d = new GroundDownload(grid.Hash);
        for (int o = 0; o < packed.Length; o += MapTransferLimits.ChunkSize)
            d.Add(new GroundChunk((uint)o, (uint)packed.Length, packed.AsMemory(o, Math.Min(MapTransferLimits.ChunkSize, packed.Length - o))));
        Assert.Null(d.Check!.GetAwaiter().GetResult());
        var gap = new GroundDownload(grid.Hash);
        gap.Add(new GroundChunk(0, (uint)packed.Length, packed.AsMemory(0, 100)));
        Assert.Throws<WireException>(() => gap.Add(new GroundChunk(200, (uint)packed.Length, packed.AsMemory(200, 100))));
        var wrong = (byte[])grid.Hash.Clone();
        wrong[0] ^= 1;
        var other = new GroundDownload(wrong);
        other.Add(new GroundChunk(0, (uint)packed.Length, packed));
        Assert.NotNull(other.Check!.GetAwaiter().GetResult());
        // the mirror's ground from those bytes: opened here, not the host's object
        var opened = GroundGrid.Open(packed, I76.Sim.SimWorld.TerrainOf(host.Setup.World.Ground)!.Tiles, grid.Hash)!;
        var seat = host.Join("a", "vppirna1.vcf", 0);
        var setup = HostTests.Mirror("m01");
        var terrain = I76.Sim.SimWorld.TerrainOf(setup.World.Ground)!;
        terrain.GridSource = _ => opened;
        var mirror = new ClientWorld(setup, host.AcceptFor(seat));
        Assert.Same(opened, terrain.Grid);
        Assert.NotSame(grid, terrain.Grid);
        var client = new MeleeClient();
        var predictor = new OwnCarPredictor(mirror, client);
        int n = SimRate.Default.TicksFor(60);
        for (uint tk = 1; tk <= n; tk++)
        {
            var input = PredictionTests.Script(tk);
            seat.Inputs.Add(new InputMessage(tk, [input]));
            host.Step();
            host.TakeEvents();
            predictor.Step(tk, input);
            client.Inject(PredictionTests.Through(host, seat));
            predictor.Reconcile();
        }
        var car = seat.Player.Car;
        output.WriteLine($"{predictor.Compared} compared, {predictor.Inexact} not exact, max {predictor.MaxError:0.000} m; car at {car.Pos.X:0.0},{car.Pos.Z:0.0} speed {car.Speed:0.0}");
        Assert.True(predictor.Compared > n - 5);
        Assert.Equal(0, predictor.Inexact);
    }

    /// <summary>
    /// A co-op joiner is checked when it asks, and seated only once it has the ground (seconds of download on a big map): if its whole team
    /// died meanwhile there is nobody to come in beside. It is turned away with the reason, and the server goes on (the seat's exception
    /// used to escape the poll and stop the server for everyone).
    /// </summary>
    [Fact]
    public void ACoopJoinerWhoseTeamDiedDuringItsDownloadIsTurnedAwayAndTheServerGoesOn()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions
        {
            Install = install, Arena = "t01", Coop = "t01", MaxPlayers = 4, Port = 0, Seed = 7, Name = "co-op", SmoothTerrain = true, RespawnDelay = 120,
        });
        server.Log += m => output.WriteLine($"[server] {m}");
        server.Start();
        using var first = new MeleeClient();
        first.Connect("127.0.0.1", server.Port, "First", Protocol.MissionCar);
        Pump(() => first.State == ClientState.Joined, 3000, first);
        Assert.Equal(ClientState.Joined, first.State);
        // the mission starts once its first player has sent an input
        for (int i = 0; i < 100 && !server.Invoke(h => h.Mode.CanJoin() is null && h.Tick > 10); i++) { first.SendInput(new CarInput()); Pump(() => false, 2, first); }
        using var late = new MeleeClient { HasGround = _ => false };
        late.Log += m => output.WriteLine($"[late] {m}");
        late.Connect("127.0.0.1", server.Port, "Late", Protocol.MissionCar);
        Pump(() => late.GroundDownload is not null, 3000, late, first);
        Assert.NotNull(late.GroundDownload);
        // a movie stands the game still (its script too, which would otherwise fail the mission at once): the team dead, no end yet
        server.Invoke(h => h.Setup.Script!.Host.PlayMovie("t05mov.smk"));
        Pump(() => first.MovieName is not null, 1000, first, late);
        server.Invoke(h => h.Setup.Damage.Destroy(h.Seats[0].Actor.Car));
        Assert.Equal("nobody to join beside right now: try again in a few seconds", server.Invoke(h => h.Mode.CanJoin()));
        Pump(() => late.State is not (ClientState.Connecting or ClientState.Downloading or ClientState.MapOffered), 3000, late, first);
        Assert.Null(server.Fault);
        Assert.NotEqual(ClientState.Joined, late.State);
        output.WriteLine($"late: {late.State}, {late.Reason}");
        Assert.Contains("nobody to join beside", late.Reason);
        // the server still runs: the first player is still in, and the game goes on after the movie
        first.SendMovieDone("t05mov.smk");
        uint t = server.Invoke(h => h.Tick);
        Pump(() => server.Invoke(h => h.Tick) > t + 20, 1000, first);
        Assert.True(server.Invoke(h => h.Tick) > t + 20, "the server's tick stopped");
        Assert.Null(server.Fault);
        Assert.Equal(ClientState.Joined, first.State);
    }

    /// <summary>
    /// A round on another arena stands on that arena's own grid. The options carried the last round's grid (for host migration) into the
    /// next round's, and the grid held in memory under that hash was handed over whatever map it was of: after a rotation from M01 to
    /// M05 the server and every client drove M05 on M01's heights. A grid held for another map's tiles is not opened for these either.
    /// </summary>
    [Fact]
    public void ARoundOnAnotherArenaStandsOnItsOwnGround()
    {
        if (HostTests.InstallDir is not { } install) return;
        var m05 = new MeleeHost(new ServerOptions { Install = install, Arena = "m05", Seed = 1, SmoothTerrain = true }).Ground!;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0, Seed = 1, SmoothTerrain = true, Rounds = true });
        server.Log += m => output.WriteLine($"[server] {m}");
        var m01 = server.Host.Ground!;
        Assert.NotEqual(m01.Hash, m05.Hash);
        server.Start();
        Assert.True(server.ResetPlaylist("m05") > 0);
        Assert.Equal("m05", server.Invoke(h => h.Arena));
        Assert.Equal(m05.Hash, server.Invoke(h => h.Ground!.Hash));
        Assert.Equal(m05.Hash, server.Invoke(h => h.Options.GroundHash));
        // and back: the same arena again keeps its grid
        Assert.True(server.ResetPlaylist("m05", sameArena: true) > 0);
        Assert.Equal(m05.Hash, server.Invoke(h => h.Ground!.Hash));
        // the store: M01's grid, asked for by its hash for M05's tiles, is not M05's ground
        var tiles05 = I76.Sim.SimWorld.TerrainOf(server.Invoke(h => h.Setup.World.Ground))!.Tiles;
        Assert.Null(GroundStore.Open(m01.Hash, tiles05));
        Assert.Same(m01, GroundStore.Open(m01.Hash, I76.Sim.SimWorld.TerrainOf(HostTests.Mirror("m01").World.Ground)!.Tiles));
    }

    /// <summary>
    /// A map voted in while its ground is still being made: the game goes on until it is ready and then changes, on that map's own
    /// ground. The round was built at the vote, with the game standing still for as long as the ground took.
    /// </summary>
    [Fact]
    public void AVotedMapWaitsForItsGroundWhileTheGameGoesOn()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions
        {
            Install = install, Arena = "m05", Port = 0, Seed = 1, SmoothTerrain = true, Rounds = true, Rotation = ["m05", "m13"],
        });
        var log = new List<string>();
        server.Log += m => { output.WriteLine($"[server] {m}"); lock (log) log.Add(m); };
        server.Start();
        using var a = new MeleeClient();
        a.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf");
        Pump(() => a.State == ClientState.Joined, 3000, a);
        uint tick = server.Invoke(h => h.Tick);
        a.SendChat("/next");   // alone, her own yes passes it
        bool Said(string what) { lock (log) return log.Any(l => l.Contains(what)); }
        Pump(() => Said("passed (1/1)"), 1000, a);
        // (another test may have made this map's ground already: then it changes at once)
        if (server.Round == 0)
        {
            Pump(() => server.Invoke(h => h.Arena == "m05" && h.Tick > tick + 10) || server.Round > 0, 2000, a);
            Assert.True(Said("is next, in a moment"));
        }
        Pump(() => server.Round == 1, 12000, a);
        Assert.Equal((1, "m13"), (server.Round, server.Invoke(h => h.Arena)));
        Assert.NotEqual(server.Invoke(h => h.Ground!.Hash), GroundStore.Open(a.Accept!.GroundHash!, I76.Sim.SimWorld.TerrainOf(HostTests.Mirror("m05").World.Ground)!.Tiles)?.Hash);
        Pump(() => a.Accept?.Arena == "m13", 3000, a);
        Assert.Equal("m13", a.Accept?.Arena);
        Assert.Null(server.Fault);
    }

    /// <summary>
    /// A player in the game who is still downloading the next arena's ground when the map changes again goes on into that one; it was
    /// turned away with the strangers joining ("the map changed: join again").
    /// </summary>
    [Fact]
    public void APlayerStillDownloadingIsCarriedOnWhenTheMapChangesAgain()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions
        {
            Install = install, Arena = "m05", Port = 0, Seed = 1, SmoothTerrain = true, Rounds = true, Rotation = ["m05", "m01", "m09"], MapBytesPerSecond = 64 * 1024,
        });
        server.Log += m => output.WriteLine($"[server] {m}");
        server.Start();
        using var a = new MeleeClient();
        a.Log += m => output.WriteLine($"[a] {m}");
        a.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf");
        Pump(() => a.State == ClientState.Joined, 3000, a);
        Assert.Equal(ClientState.Joined, a.State);
        a.HasGround = _ => false;
        Assert.True(server.ResetPlaylist("m01") > 0);
        Pump(() => a.GroundDownload is { Received: > 0 }, 3000, a);
        Assert.NotNull(a.GroundDownload);
        // (the control channel does not cut a join short; a passed vote does)
        server.Invoke(_ => server.PlayAgreedForTests("m09"));
        a.HasGround = GroundStore.Has;
        Pump(() => a.State == ClientState.Joined || a.State == ClientState.Disconnected, 3000, a);
        Assert.Equal((ClientState.Joined, "m09"), (a.State, a.Accept?.Arena));
        Assert.Equal(1, server.Players);
        Assert.Null(server.Fault);
    }

    private static void Pump(Func<bool> until, int steps, params MeleeClient[] clients)
    {
        for (int t = 0; t < steps && !until(); t++) { foreach (var c in clients) c.Poll(); Thread.Sleep(10); }
    }
}
