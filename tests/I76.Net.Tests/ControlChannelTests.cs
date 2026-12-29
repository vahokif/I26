using System.Diagnostics;
using I76.Server;
using I76.ServerTool;
using I76.Sim.Session;
using I76.Sim.Vehicles;
using Xunit;

namespace I76.Net.Tests;

/// <summary>The dedicated server's control channel (docs/server-control.md): what it reads, and its commands.</summary>
public class ControlChannelTests
{
    private static bool Wait(Func<bool> done, Action poll, int ms = 15000)
    {
        var t = Stopwatch.StartNew();
        while (!done() && t.ElapsedMilliseconds < ms) { poll(); Thread.Sleep(10); }
        return done();
    }

    [Fact]
    public void ARespawnStartsAFreshLifeAndKeepsTheMatchRecords()
    {
        var tally = new DriverTally();
        var car = new Vehicle { Speed = 10 };
        tally.BeginTick(car, true);
        car.Pos = new(3, 0, 4);
        tally.Fired = 4;
        tally.Hits = 2;
        tally.Kills = 1;
        tally.EndTick(car, true, 0.1);
        tally.BeginTick(car, true);
        car.NetGeneration++;   // an upright reset moves a living car
        car.Pos = new(100, 0, 0);
        tally.EndTick(car, false, 0.1);
        var first = new DrivingStats(5, 22, 0.2, 2, 4, 1);
        Assert.Equal(first, tally.Life);
        tally.BeginTick(car, false);
        tally.EndTick(car, false, 1);
        Assert.Equal(first, tally.Life);
        tally.BeginTick(car, false);
        car.Pos = new(200, 0, 0);
        tally.EndTick(car, true, 0.1);
        Assert.Equal(new DrivingStats(0, 0, 0, 0, 0, 0), tally.Life);
        tally.BeginTick(car, true);
        car.Speed = 5;
        car.Pos = new(202, 0, 0);
        tally.EndTick(car, true, 0.1);
        Assert.Equal(new DrivingStats(2, 11, 0.1, 0, 0, 0), tally.Life);
        Assert.Equal(first with { Meters = 7 }, tally.Match);
    }

    [Theory]
    [InlineData(true, "victory")]
    [InlineData(false, "failure")]
    public void TheCoopOutcomeIsTheMissionsResult(bool won, string expected)
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "t01", Coop = "t01", Port = 0, MaxPlayers = 2 });
        server.Start();
        using var client = new MeleeClient();
        client.Connect("127.0.0.1", server.Port, "Outcome test", "vppirna1.vcf");
        void Poll() { client.Poll(); if (client.State == ClientState.Joined) client.SendInput(default); }
        Assert.True(Wait(() => client.State == ClientState.Joined, Poll));
        Assert.Null(server.Invoke(h => ((CoopMode)h.Mode).Outcome));
        server.Invoke(h => h.Setup.Script!.Host.EndMission(won, 0, 0));
        Assert.True(Wait(() => server.Invoke(h => ((CoopMode)h.Mode).Outcome) == expected, Poll));
        Assert.True(Wait(() => server.Invoke(h => h.Over), Poll));
        Assert.Equal(expected, server.Invoke(h => ((CoopMode)h.Mode).Outcome));
    }

    [Fact]
    public void TheIncrementalPipeGivesTheReaderBackWholeSamples()
    {
        var at = DateTime.UtcNow;
        Observation Sample(uint tick, long[] effects, string[] models, ObservedScenery[]? scenery) => new(at.AddSeconds(tick), 0, "m01", false, false, null,
            tick, .05, 1, 0, 0, [.. models.Select((m, i) => new ObservedCar(i, 0, m, "human", m, m + ".vcf", 0, [0, 0, 0], new float[9], 0, 0, 0, false, 0, 0, null, [], [], [], 0, []))],
            models.ToDictionary(m => m, m => new ObservedModel(m + ".vcf", null)),
            Effects: [.. effects.Select(id => new ObservedEffect(id, at, "shot", "", [0, 0, 0], 1, 1))], Scenery: scenery);
        ObservedScenery[] damaged = [new(3, "whole")];
        var writer = new ObservationPipe();
        var reader = new ObservationPipe();
        var full = writer.Encode(Sample(1, [1, 2], ["a"], damaged), baseline: true);
        Assert.Null(full.Delta);
        reader.Decode(full);
        var delta = writer.Encode(Sample(2, [2, 3], ["a", "b"], damaged), baseline: false);
        Assert.NotNull(delta.Delta);
        Assert.Equal([3L], delta.Effects!.Select(e => e.Id));          // only what is new
        Assert.Equal(new[] { "b" }, delta.Models.Keys);
        Assert.Null(delta.Scenery);                                    // unchanged
        var whole = reader.Decode(delta);
        Assert.Null(whole.Delta);
        Assert.Equal([2L, 3L], whole.Effects!.Select(e => e.Id));
        Assert.Equal(new[] { "a", "b" }, whole.Models.Keys.Order());
        Assert.Same(damaged, whole.Scenery);
        // the scenery repaired: an empty list on the pipe, none for the reader
        var repaired = writer.Encode(Sample(3, [3], ["a", "b"], null), baseline: false);
        Assert.Empty(repaired.Scenery!);
        Assert.Null(reader.Decode(repaired).Scenery);
    }

    [Fact]
    public void ASeatTakenAgainHasItsNewConnectionsArrivalNumber()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Ai = 0 });
        server.Start();
        using var first = new MeleeClient();
        using var second = new MeleeClient();
        using var latest = new MeleeClient();
        void Join(MeleeClient client, string name)
        {
            client.Connect("127.0.0.1", server.Port, name, "vppirna1.vcf");
            Assert.True(Wait(() => client.State == ClientState.Joined, client.Poll), client.Reason);
        }
        Join(first, "First");
        Join(second, "Second");
        var firstSlot = server.Invoke(h => h.Seats.Single(s => s.Name == "First").Slot);
        first.Leave();
        Assert.True(Wait(() => server.Players == 1, second.Poll));
        Join(latest, "Latest");
        var order = server.Invoke(h => h.Seats.Select(s => (s.Name, s.Slot, Sequence: server.HumanJoinSequence(s))).ToArray());
        Assert.Equal(firstSlot, order.Single(s => s.Name == "Latest").Slot);
        Assert.Equal([("Latest", 3L), ("Second", 2L)], order.OrderByDescending(s => s.Sequence).Select(s => (s.Name, s.Sequence)));
        Assert.Equal(["First", "Second", "Latest"], server.RecentJoins.Select(j => j.Name));
        Assert.All(server.RecentJoins, j => Assert.Equal("127.0.0.1", j.Ip));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCbCopyHasTheFramesEveryoneHearsAndNoTeamsOwn(bool teams)
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, TeamPlay = teams, Seed = 3 }) { ObserveCb = true };
        server.Start();
        using var ann = new MeleeClient();
        using var bob = new MeleeClient();
        ann.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf", 2);
        bob.Connect("127.0.0.1", server.Port, "Bob", "vcgcour1.vcf", 2);
        void Poll() { ann.Poll(); bob.Poll(); }
        Assert.True(Wait(() => ann.State == ClientState.Joined && bob.State == ClientState.Joined, Poll));
        ann.SendVoice(new VoicePacket(0, 41, VoiceFlags.Start, [9, 8, 7]));
        Assert.True(Wait(() => bob.VoiceIn.Count > 0, Poll));
        var cb = server.TakeSpectatorCb();
        if (teams) Assert.Empty(cb);
        else
        {
            var frame = Assert.Single(cb);
            Assert.Equal(("Ann", ann.Accept!.Slot, (ushort)41), (frame.Name, frame.Slot, frame.Seq));
            Assert.Equal([9, 8, 7], frame.Opus);
        }
        Assert.Empty(server.TakeSpectatorCb());
    }

    [Fact]
    public void AMapChangeCarriesTheDriversAndDropsTheOldRoundsInputs()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Rotation = ["m01", "m05"], Port = 0, Rounds = true });
        server.Start();
        using var client = new MeleeClient();
        client.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf");
        Assert.True(Wait(() => client.State == ClientState.Joined, client.Poll));
        var slot = client.Accept!.Slot;
        // a restart is of the arena being played only
        Assert.Equal(-1, server.ResetPlaylist("m05", sameArena: true));
        // a melee that carries on has no time to carry to another arena
        Assert.Equal(-1, server.ResetPlaylist("m05", carryTime: true));
        Assert.Equal(1, server.ResetPlaylist("m05"));
        Assert.True(Wait(() => client.Rounds == 1 && client.Accept?.Arena == "m05", client.Poll));
        Assert.Equal(slot, client.Accept!.Slot);
        // an input of the round before (its tick far ahead of the new clock) is dropped, not queued
        var wire = new NetWriter();
        new InputMessage(900, [new CarInput { Buttons = CarButtons.Fire }]).Write(wire);
        client.SendRaw(wire.Span, LiteNetLib.DeliveryMethod.ReliableOrdered);
        client.SendChat("marker");
        Assert.True(Wait(() => client.Events.Any(b => b.Events.OfType<ChatEvent>().Any(e => e.Text.Contains("marker"))), client.Poll));
        Assert.Equal(0u, server.Invoke(h => h.Seats.Single().Inputs.LastReceived));
        // (two of them a while apart: on a carried connection one alone may be the old scene's, and the round waits for the game to load)
        client.SendInput(new CarInput { Buttons = CarButtons.SteerLeft | CarButtons.ThrottleUp });
        Thread.Sleep(250);
        client.SendInput(new CarInput { Buttons = CarButtons.SteerLeft | CarButtons.ThrottleUp });
        Assert.True(Wait(() => server.Invoke(h => h.Seats.Single().Inputs.LastApplied) == 2, client.Poll));
        // the rotation goes on from the arena chosen; a restart keeps it and is a new round
        Assert.Equal(2, server.ResetPlaylist("m05", sameArena: true));
        Assert.Equal("m05", server.Invoke(h => h.Arena));
        Assert.Single(server.RecentJoins);
    }

    [Fact]
    public void ACoopGameChangesItsMissionOnlyWhileNobodyIsSeated()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Coop = "t01", Arena = "t01", Lobby = true, LobbyMinPlayers = 2, Port = 0, MaxPlayers = 2 });
        server.Start();
        using var client = new MeleeClient();
        client.Connect("127.0.0.1", server.Port, "Ann", Protocol.MissionCar);
        Assert.True(Wait(() => client.Lobby is not null, client.Poll));
        Assert.Equal(1, server.ResetPlaylist("t02"));
        Assert.True(Wait(() => client.Lobby?.Mission == "t02", client.Poll));
        Assert.True(server.InLobby);
        Assert.Equal("t02", server.Invoke(h => h.Arena));
        Assert.Equal(1, server.LobbyHumanJoinSequence(server.LobbyRoster.Single().Id));
        Assert.Null(server.StartLobby(force: true));
        Assert.True(Wait(() => client.State == ClientState.Joined, client.Poll));
        Assert.Equal(-1, server.ResetPlaylist("t03"));
    }

    [Fact]
    public void AnAdministratorExtendsTheTimeLimitOnce()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, TimeLimit = 120 });
        server.Host.Join("Ann", "vppirna1.vcf", 0);
        for (int i = 0; i < 40; i++) server.Step();
        int left = server.RemainingSeconds!.Value;
        Assert.InRange(left, 117, 119);
        Assert.Equal("Choose 1–15 minutes.", server.AdminExtend(16));
        Assert.Null(server.ExtensionAt);
        Assert.Null(server.AdminExtend(2));
        Assert.Equal(2, server.ExtensionMinutes);
        Assert.NotNull(server.ExtensionAt);
        Assert.Equal(240f, server.Host.Game.Rules.TimeLimit);
        Assert.Equal(240f, server.Host.AcceptFor(server.Host.Seats[0]).TimeLimit);
        Assert.InRange(server.RemainingSeconds!.Value, left + 119, left + 120);
        Assert.Contains(server.Host.TakeEvents().OfType<ChatEvent>(), e => e.Text.StartsWith("*** The time limit has been extended by 2 minutes", StringComparison.Ordinal));
        // without a time limit there is nothing to extend
        using var open = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0 });
        Assert.Null(open.RemainingSeconds);
        Assert.Equal("No active map timer to extend.", open.AdminExtend(5));
        // a restart has the configured limit again, and no extension
        Assert.Equal(1, server.ResetPlaylist("m01", sameArena: true));
        Assert.Equal(120f, server.Host.Game.Rules.TimeLimit);
        Assert.Null(server.ExtensionAt);
        Assert.Equal(0, server.ExtensionMinutes);
    }

    private static string[] Lines(StringWriter output)
    {
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        output.GetStringBuilder().Clear();
        return lines;
    }

    private static bool Whole(string observeLine) =>
        System.Text.Json.JsonDocument.Parse(observeLine["@i26-observe ".Length..]).RootElement.TryGetProperty("delta", out var d) is false || d.ValueKind == System.Text.Json.JsonValueKind.Null;

    [Fact]
    public void AnOnRequestServerSaysNothingUntilTheHandshake()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0, Ai = 0 });
        server.Host.Join("Ann", "vppirna1.vcf", 0);
        var output = new StringWriter();
        var log = new List<string>();
        var channel = new ControlChannel(server, ControlAvailability.Available, incremental: true, sceneryChanges: false, output, log.Add);
        long now = 0;
        for (int i = 0; i < 20; i++) { server.Step(); channel.Sample(now += 100); }
        Assert.False(channel.On);
        Assert.False(server.Options.Observe);
        Assert.False(server.ObserveCb);
        // the commands wait for the handshake: logged, not answered, not done
        string id = Guid.NewGuid().ToString("N");
        Assert.True(channel.Command("playlist-map", $"{id} m01"));
        Assert.True(channel.Command("extend", $"{id} 5"));
        Assert.Equal(0, server.Round);
        Assert.Equal(2, log.Count);
        // a line that is not the handshake is the console's
        Assert.False(channel.Command("control-status", "now"));
        Assert.Empty(Lines(output));

        Assert.True(channel.Command("control-status", ""));
        Assert.Equal(["@i26-control-status on"], Lines(output));
        Assert.True(channel.On);
        Assert.True(server.Options.Observe);
        Assert.True(server.ObserveCb);
        server.Step();
        channel.Sample(now += 100);
        var first = Lines(output);
        // the first observation is whole: a reader joining now needs no earlier line
        Assert.True(Whole(Assert.Single(first, l => l.StartsWith("@i26-observe ", StringComparison.Ordinal))));
        Assert.Single(first, l => l.StartsWith("@i26-control ", StringComparison.Ordinal));
        server.Step();
        channel.Sample(now += 100);
        Assert.False(Whole(Assert.Single(Lines(output), l => l.StartsWith("@i26-observe ", StringComparison.Ordinal))));
        Assert.True(channel.Command("playlist-map", $"{id} m01"));
        Assert.Equal([$"@i26-reset {id} 1"], Lines(output));
        // the new round keeps the observation
        Assert.True(server.Options.Observe);
        Assert.True(channel.Command("control-status", ""));
        Assert.Equal(["@i26-control-status on"], Lines(output));
    }

    [Fact]
    public void NoControlStatusRefusesTheHandshake()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0, Ai = 0 });
        server.Host.Join("Ann", "vppirna1.vcf", 0);
        var output = new StringWriter();
        var channel = new ControlChannel(server, ControlAvailability.Refused, incremental: false, sceneryChanges: false, output, _ => { });
        Assert.True(channel.Command("control-status", ""));
        Assert.Equal(["@i26-control-status refused"], Lines(output));
        // the commands are the console's lines, as without the channel
        Assert.False(channel.Command("playlist-map", $"{Guid.NewGuid():N} m01"));
        Assert.False(channel.Command("extend", $"{Guid.NewGuid():N} 5"));
        for (int i = 0; i < 20; i++) { server.Step(); channel.Sample(i * 100); }
        Assert.False(channel.On);
        Assert.False(server.Options.Observe);
        Assert.False(server.ObserveCb);
        Assert.Empty(Lines(output));
    }

    /// <summary>Malformed supervisor lines are answered or logged, never thrown, and change nothing.</summary>
    [Fact]
    public void MalformedCommandsAreRefusedNotThrown()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Ai = 0, TimeLimit = 120 });
        server.Host.Join("Ann", "vppirna1.vcf", 0);
        var output = new StringWriter();
        var log = new List<string>();
        var channel = new ControlChannel(server, ControlAvailability.On, incremental: false, sceneryChanges: false, output, log.Add);
        string id = Guid.NewGuid().ToString("N");
        foreach (var (cmd, arg) in new[]
        {
            ("playlist-map", ""), ("playlist-map", id), ("playlist-map", "not-an-id m01"), ("playlist-map", $"{id} "),
            ("playlist-map", $"{id} ../../../etc/passwd"), ("playlist-map", $"{id} {new string('m', 100_000)}"),
            ("playlist-reset", $"{id} m02"), ("custom-map", $"{id} \0\0"), ("extend", ""), ("extend", "x 5"),
        })
            Assert.True(channel.Command(cmd, arg));
        Assert.Equal(0, server.Round);
        // the requests with an ID were answered refused (-1), the others only logged
        Assert.All(Lines(output), l => Assert.Matches(@"^@i26-reset [0-9a-f]{32} -1$", l));
        foreach (var minutes in new[] { "", "0", "16", "-5", "+5", "5.5", "99999999999", "1e3", "5 5", "five" })
        {
            Assert.True(channel.Command("extend", $"{id} {minutes}".TrimEnd()));
            Assert.Equal($"@i26-command {id} Choose 1–15 minutes.", Assert.Single(Lines(output)));
        }
        Assert.Null(server.ExtensionAt);
        Assert.Equal(120, server.Host.MatchTimeLimit);
    }

    [Fact]
    public void ControlStatusStreamsFromTheStart()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Observe = true, Install = install, Arena = "m01", Port = 0, Ai = 0, TimeLimit = 120 });
        server.Host.Join("Ann", "vppirna1.vcf", 0);
        var output = new StringWriter();
        var channel = new ControlChannel(server, ControlAvailability.On, incremental: false, sceneryChanges: false, output, _ => { });
        Assert.True(channel.On);
        Assert.True(server.ObserveCb);
        server.Step();
        channel.Sample(100);
        var lines = Lines(output);
        Assert.Single(lines, l => l.StartsWith("@i26-observe ", StringComparison.Ordinal));
        Assert.Single(lines, l => l.StartsWith("@i26-control ", StringComparison.Ordinal));
        string id = Guid.NewGuid().ToString("N");
        Assert.True(channel.Command("extend", $"{id} 2"));
        Assert.Equal([$"@i26-command {id} ok"], Lines(output));
    }
}
