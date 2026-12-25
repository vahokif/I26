using System.Diagnostics;
using I76.Formats.Mission;
using I76.Formats.Vfs;
using I76.Net;
using I76.Server;
using I76.Sim.Session;
using Xunit;
using Xunit.Abstractions;

namespace I76.Net.Tests;

/// <summary>
/// A co-op campaign (docs/multiplayer.md "Co-op campaigns"): a won mission carries the players still connected into the next one with
/// their seats and cars, a failed one into the same one again, on the connections they have and without a lobby in between; the last
/// mission won ends the game unless it loops; a game everyone left opens its lobby again.
/// </summary>
public class CoopCampaignTests(ITestOutputHelper output)
{
    private static ServerOptions Opts(string mission, params string[] campaign) =>
        new() { Install = "unused", Arena = mission, Coop = mission, Rotation = campaign, Rounds = true, Seed = 10 };

    [Fact]
    public void AWinGoesOnToTheNextMissionAndAFailureTriesAgain()
    {
        var o = Opts("t01", "a01", "t01", "t02", "t03");
        Assert.Equal(("t02", "t02", 11), (RoundPlan.NextCoop(o, true)!.Coop, RoundPlan.NextCoop(o, true)!.Arena, RoundPlan.NextCoop(o, true)!.Seed));
        Assert.Equal("t01", RoundPlan.NextCoop(o, false)!.Coop);
        // a game everyone left plays its mission again
        Assert.Equal("t01", RoundPlan.NextCoop(o, null)!.Coop);
        // a mission not in the list goes on to the list's first; names as --coop takes them
        Assert.Equal("a01", RoundPlan.NextCoop(Opts("s03", "a01", "t01"), true)!.Coop);
        Assert.Equal("t02", RoundPlan.NextCoop(Opts("T01.msn", "t01.msn", "T02"), true)!.Coop);
    }

    [Fact]
    public void AfterTheLastMissionTheCampaignEndsOrStartsAgain()
    {
        Assert.Null(RoundPlan.NextCoop(Opts("t03", "t01", "t02", "t03"), true));
        Assert.Equal("t01", RoundPlan.NextCoop(Opts("t03", "t01", "t02", "t03") with { Loop = true }, true)!.Coop);
        // a failed last mission is played again either way
        Assert.Equal("t03", RoundPlan.NextCoop(Opts("t03", "t01", "t02", "t03"), false)!.Coop);
        // with no list the mission is the whole campaign
        Assert.Null(RoundPlan.NextCoop(Opts("p05"), true));
        Assert.Equal("p05", RoundPlan.NextCoop(Opts("p05") with { Loop = true }, true)!.Coop);
    }

    [Fact]
    public void TheInstallsCampaignIsTheStartingMissionsOwnList()
    {
        MapListing M(string stem, string group) => new(stem, "", group);
        var coop = new[]
        {
            M("a01", MissionTitles.Campaign), M("t01", MissionTitles.Campaign), M("t02", MissionTitles.Campaign),
            M("s03", MissionTitles.Melee), M("s02", MissionTitles.Melee),
        };
        // the trip alone: the training ground is apart from the story, so a looped story goes from T17 to T01
        Assert.Equal(["t01", "t02"], RoundPlan.Campaign(coop, "t02"));
        Assert.Equal(["a01"], RoundPlan.Campaign(coop, "a01"));
        Assert.Equal("t01", RoundPlan.NextCoop(new ServerOptions { Install = "", Coop = "t02", Arena = "t02", Rotation = RoundPlan.Campaign(coop, "t02"), Rounds = true, Loop = true }, true)!.Coop);
        Assert.Equal(["s03", "s02"], RoundPlan.Campaign(coop, "S02.msn"));
        Assert.Empty(RoundPlan.Campaign(coop, "zzmine"));
        var nitro = new[] { M("p01", MissionTitles.Nitro), M("p02", MissionTitles.Nitro), M("b01", MissionTitles.Nitro) };
        Assert.Equal(["p01", "p02", "b01"], RoundPlan.Campaign(nitro, "p02"));
    }

    /// <summary>Headless players of a campaign: each sends an input a tick once joined, answers a movie when told to, and keeps the events it got.</summary>
    private sealed class Crew(NetMeleeServer server, ITestOutputHelper output) : IDisposable
    {
        public NetMeleeServer Server { get; } = server;
        public readonly List<(MeleeClient Client, List<NetEvent> News)> Players = [];
        public bool AnswerMovies = true, Drive = true;
        /// <summary>A player whose game stands still: not polled, nothing sent.</summary>
        public MeleeClient? Asleep;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _input;

        public MeleeClient Join(string name, string car = Protocol.MissionCar, ClientState until = ClientState.Joined)
        {
            var c = new MeleeClient();
            c.Log += m => output.WriteLine($"[{name}] {m}");
            c.Connect("127.0.0.1", Server.Port, name, car);
            Players.Add((c, []));
            Assert.True(Wait(() => c.State == until), $"{name}: {c.State} {c.Reason}");
            return c;
        }

        public List<NetEvent> News(MeleeClient c) => Players.Single(p => p.Client == c).News;

        public bool Wait(Func<bool> done, int ms = 20000)
        {
            var t = Stopwatch.StartNew();
            while (!done() && t.ElapsedMilliseconds < ms)
            {
                foreach (var (c, news) in Players)
                {
                    if (c == Asleep) continue;
                    c.Poll();
                    while (c.Events.Count > 0) news.AddRange(c.Events.Dequeue().Events);
                    if (AnswerMovies && c.MovieName is { } movie) c.SendMovieDone(movie);
                }
                double now = _clock.Elapsed.TotalSeconds;
                if (Drive && now - _input >= 0.05)
                {
                    _input = now;
                    foreach (var (c, _) in Players)
                        if (c != Asleep && c.State == ClientState.Joined && c.MovieName is null) c.SendInput(new CarInput());
                }
                Thread.Sleep(5);
            }
            return done();
        }

        public void Dispose()
        {
            foreach (var (c, _) in Players) c.Dispose();
            Server.Dispose();
        }
    }

    private Crew Start(string install, string mission, string[] campaign, bool loop = false, bool lobby = false, bool smooth = false)
    {
        var server = new NetMeleeServer(new ServerOptions
        {
            Install = install, Arena = mission, Coop = mission, Rotation = campaign, Rounds = true, Loop = loop, RoundPause = 1,
            MaxPlayers = 4, Port = 0, Seed = 7, Name = "co-op", Lobby = lobby, SmoothTerrain = smooth,
        });
        server.Log += m => output.WriteLine($"[server] {m}");
        server.Start();
        return new Crew(server, output);
    }

    /// <summary>
    /// Two players win T01: the end is the server's line (no MissionEndEvent, which would take a game out to its outro), the game over
    /// keeps them for the pause, and both go on into T02 on their connections, in their slots, seats and cars, every accept naming every
    /// seat's car. The listing shows the game as it is (a mission in play, not a lobby). T02 waits for both games to load, then plays its
    /// briefing for everyone, and runs once it is over.
    /// </summary>
    [Fact]
    public void AWonMissionCarriesThePlayersIntoTheNextWithTheirSeatsAndCars()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(install, "t01", ["t01", "t02", "t03"]);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob", "vcgcour1.vcf");
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Tick) > 5));
        var (annSlot, bobSlot, bobSeat) = (ann.Accept!.Slot, bob.Accept!.Slot, bob.Accept.Coop!.Seat);
        Assert.False(new SessionInfoProbe(g.Server.Port).Ask()!.Lobby, "a campaign's mission in play is listed as in its lobby");

        g.AnswerMovies = false;
        g.Server.Invoke(h => h.Setup.Script!.Host.EndMission(true, 0, -1));
        // the won mission's outro first, for everyone, the game standing still (#289: T16's, the lead-in to T17, was never seen in a campaign)
        string outro = WorldSettings.Read(new MissionFile(new GameInstall(install).FindMission("t01")!))!.Outro;
        Assert.NotEmpty(outro);
        Assert.True(g.Wait(() => g.Players.All(p => p.Client.MovieName == outro)), "the outro did not play");
        int at = g.Server.Invoke(h => (int)h.Tick);
        Assert.False(g.Wait(() => g.Players.Any(p => p.News.Any(e => e is GameOverEvent || e is ChatEvent c && c.Text.Contains("Mission won"))), 6000), "the end went on under the outro");
        Assert.Equal(at, g.Server.Invoke(h => (int)h.Tick));
        ann.SendMovieDone(outro);   // the lowest slot's copy ends it, as any campaign's movie
        Assert.True(g.Wait(() => g.Players.All(p => p.News.OfType<GameOverEvent>().Any())));
        foreach (var (c, news) in g.Players)
        {
            Assert.Contains(news.OfType<ChatEvent>(), e => e.From == -1 && e.Text.Contains("Mission won") && e.Text.Contains("T02"));
            Assert.DoesNotContain(news, e => e is MissionEndEvent);
            Assert.Equal(1, news.OfType<GameOverEvent>().Single().NextRoundSeconds);
        }
        Assert.True(g.Wait(() => g.Players.All(p => p.Client.Rounds == 1 && p.Client.Accept?.Arena == "t02")), "the players did not go on into T02");
        Assert.Equal((1, "t02"), (g.Server.Round, g.Server.Invoke(h => h.Options.Coop)));
        Assert.Equal((annSlot, bobSlot, bobSeat), (ann.Accept!.Slot, bob.Accept!.Slot, bob.Accept.Coop!.Seat));
        Assert.Equal("vcgcour1.vcf", bob.Accept.Car);
        Assert.Equal("vcgcour1.vcf", ann.Accept.Coop!.SeatCars[bobSeat]);
        Assert.Null(ann.Accept.Coop.SeatCars[ann.Accept.Coop.Seat]);
        Assert.Equal(2, g.Server.Invoke(h => h.Seats.Count));

        // T02 starts when both have loaded, under its briefing
        string? briefing = WorldSettings.Read(new MissionFile(new GameInstall(install).FindMission("t02")!))?.Briefing;
        output.WriteLine($"T02's briefing: {briefing}");
        if (briefing is { Length: > 0 })
        {
            Assert.True(g.Wait(() => g.Players.All(p => p.Client.MovieName == briefing)), "the briefing did not play");
            Assert.Equal(0u, g.Server.Invoke(h => (uint)h.Tick));
            g.AnswerMovies = true;
        }
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Tick) > 5), "T02 did not start");
        Assert.True(g.Players.All(p => p.Client.MovieName is null));
        Assert.False(new SessionInfoProbe(g.Server.Port).Ask()!.Lobby, "the carried mission is listed as in its lobby");
    }

    /// <summary>
    /// With Smooth Terrain the next mission has a ground grid of its own, which a carried game may have to download before its seat: the
    /// start waits for that player too (the first to be seated and loaded used to start the mission alone), both are seated, and nobody
    /// leaving their seat meanwhile ends the game for the one still downloading.
    /// </summary>
    [Fact]
    public void ACarriedMissionWaitsForAPlayerStillDownloadingItsGround()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(install, "s03", ["s03", "a01"], smooth: true);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob");
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Tick) > 5));
        var ground = g.Server.Invoke(h => h.Ground!.Hash);
        bob.HasGround = _ => false;
        g.Server.Invoke(h => h.Setup.Script!.Host.EndMission(true, 0, 0));
        Assert.True(g.Wait(() => bob.GroundDownload is not null, 40000), "the next mission's ground was not offered");
        g.Asleep = bob;   // his download stands still (nothing of it is taken, so he does not say ready)
        Assert.True(g.Wait(() => ann.Accept?.Arena == "a01"));
        Assert.False(g.Wait(() => g.Server.Invoke(h => h.Tick) > 0 || ann.MovieName is not null, 3000), "the mission started without Bob");
        Assert.NotEqual(ground, g.Server.Invoke(h => h.Ground!.Hash));
        g.Asleep = null;
        Assert.True(g.Wait(() => bob.Accept?.Arena == "a01"), $"Bob was not seated: {bob.State} {bob.Reason}");
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Tick) > 5), "A01 did not start");
        Assert.Equal(2, g.Server.Invoke(h => h.Seats.Count));
        Assert.Equal(1, bob.GroundDownloads);
        Assert.Null(g.Server.Fault);
    }

    /// <summary>
    /// A failed mission is played again with the same player. An input of the failed round still on its way after the carry is refused (it
    /// would count as the new mission loaded and put an old tick ahead of the new ones); the new round's inputs are taken.
    /// </summary>
    [Fact]
    public void AFailedMissionIsPlayedAgainAndTheLastRoundsInputsAreRefused()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(install, "t01", ["t01", "t02"]);
        var ann = g.Join("Ann");
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Tick) > 40));
        g.Drive = false;
        g.Server.Invoke(h => h.Setup.Script!.Host.EndMission(false, 0, 0));
        Assert.True(g.Wait(() => ann.Rounds == 1 && ann.Accept?.Arena == "t01"));
        Assert.Contains(g.News(ann).OfType<ChatEvent>(), e => e.Text.Contains("Mission failed") && e.Text.Contains("T01"));
        Assert.Equal((1, "t01"), (g.Server.Round, g.Server.Invoke(h => h.Options.Coop)));

        // the last round's input, behind a reliable chat line as a barrier
        var wire = new NetWriter();
        new InputMessage(900, [new CarInput { Buttons = CarButtons.ThrottleUp }], 880).Write(wire);
        ann.SendRaw(wire.Span, LiteNetLib.DeliveryMethod.ReliableOrdered);
        ann.SendChat("marker");
        Assert.True(SpinWait.SpinUntil(() => { ann.Poll(); return g.Server.Invoke(h => h.Seats.Count == 1) && ann.Events.Any(b => b.Events.OfType<ChatEvent>().Any(c => c.Text.Contains("marker"))); }, 10000));
        Assert.Equal((0u, 0u), g.Server.Invoke(h => (h.Seats.Single().Inputs.LastReceived, (uint)h.Tick)));
        g.Drive = true;
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Tick) > 5), "the mission did not start on the new inputs");
    }

    /// <summary>The last mission won: without --loop the game ends as a single mission does (the end, no pause, no next round); with it the first follows.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLastMissionWonEndsTheGameUnlessItLoops(bool loop)
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(install, "t01", ["t01"], loop);
        var ann = g.Join("Ann");
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Tick) > 5));
        g.Server.Invoke(h => h.Setup.Script!.Host.EndMission(true, 0, -1));
        Assert.True(g.Wait(() => g.News(ann).OfType<GameOverEvent>().Any()));
        if (!loop)
        {
            Assert.True(g.News(ann).OfType<MissionEndEvent>().Single().Won);
            Assert.Equal(0, g.News(ann).OfType<GameOverEvent>().Single().NextRoundSeconds);
            Assert.False(g.Server.CarriesOn);
            Assert.False(g.Wait(() => ann.Rounds > 0, 3000));
            return;
        }
        Assert.DoesNotContain(g.News(ann), e => e is MissionEndEvent);
        Assert.True(g.Wait(() => ann.Rounds == 1 && ann.Accept?.Arena == "t01" && g.Server.Invoke(h => h.Tick) > 5));
    }

    /// <summary>Everyone leaves the campaign's mission: it is played again, and its lobby opens for the next players; the listing says so.</summary>
    [Fact]
    public void AGameEveryoneLeftOpensItsLobbyAgain()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(install, "t01", ["t01", "t02"], lobby: true);
        var ann = g.Join("Ann", until: ClientState.InLobby);
        ann.SendLobbySet(true);
        Assert.True(g.Wait(() => ann.State == ClientState.Joined && g.Server.Invoke(h => h.Tick) > 5));
        ann.Leave();
        Assert.True(g.Wait(() => g.Server.Round == 1 && g.Server.InLobby, 15000), "the lobby did not open again");
        Assert.Equal("t01", g.Server.Invoke(h => h.Options.Coop));
        Assert.True(new SessionInfoProbe(g.Server.Port).Ask()!.Lobby);
        var bob = g.Join("Bob", until: ClientState.InLobby);
        Assert.Equal("t01", bob.Lobby!.Mission);
    }

    /// <summary>The roster's direct query, as the shell makes it.</summary>
    private sealed class SessionInfoProbe(int port)
    {
        public SessionInfo? Ask()
        {
            using var b = new SessionBrowser();
            var t = Stopwatch.StartNew();
            ulong asked = 0;
            while (t.ElapsedMilliseconds < 5000)
            {
                if ((ulong)t.ElapsedMilliseconds - asked > 500) { asked = (ulong)t.ElapsedMilliseconds; b.Ask("127.0.0.1", port); }
                b.Poll();
                if (b.Sessions.FirstOrDefault(f => f.Info.Name == "co-op") is { } f) return f.Info;
                Thread.Sleep(10);
            }
            return null;
        }
    }
}
