using System.Diagnostics;
using I76.Formats.Mission;
using I76.Formats.Vfs;
using I76.Server;
using I76.Sim.Session;
using Xunit;
using Xunit.Abstractions;

namespace I76.Net.Tests;

/// <summary>
/// The dedicated server's chat commands and votes (docs/multiplayer.md "Chat commands and votes"), with the stock client:
/// answers to the sender alone as "***" notices, votes on a majority, /go's countdown, /extend on a timed rotation, the /maps list
/// steered with the car's controls, the time left announced, and the co-op lobby's commands.
/// </summary>
public class ChatCommandTests(ITestOutputHelper output)
{
    private sealed class Room : IDisposable
    {
        public NetMeleeServer Server { get; }
        private readonly List<MeleeClient> _clients = [];
        private readonly ITestOutputHelper _out;

        public Room(ServerOptions o, ITestOutputHelper output)
        {
            _out = output;
            Server = new NetMeleeServer(o);
            Server.Log += m => output.WriteLine($"[server] {m}");
            Server.Start();
        }

        public MeleeClient Join(string name, string car = "vppirna1.vcf", ClientState until = ClientState.Joined)
        {
            var c = new MeleeClient();
            c.Log += m => _out.WriteLine($"[{name}] {m}");
            _clients.Add(c);
            c.Connect("127.0.0.1", Server.Port, name, car);
            Assert.True(Wait(() => c.State == until), $"{name}: {c.State} {c.Reason}");
            // its game has loaded: the round goes on (a co-op mission would start, and its intro drive the car)
            if (until != ClientState.Joined || Server.Options.Coop is not null) return c;
            c.SendInput(default);
            Assert.True(Wait(() => Server.Invoke(h => h.Seats.Single(s => s.Slot == c.Accept!.Slot).Ready)));
            return c;
        }

        public bool Wait(Func<bool> done, int ms = 10000)
        {
            var t = Stopwatch.StartNew();
            while (!done() && t.ElapsedMilliseconds < ms)
            {
                foreach (var c in _clients) c.Poll();
                Thread.Sleep(5);
            }
            return done();
        }

        public void Pump(int ms) => Wait(() => false, ms);

        public void Dispose()
        {
            foreach (var c in _clients) c.Dispose();
            Server.Dispose();
        }
    }

    private static List<ChatEvent> Lines(MeleeClient c) => [.. c.Events.SelectMany(b => b.Events).OfType<ChatEvent>()];
    private static bool Saw(MeleeClient c, string text) => Lines(c).Any(l => l.Text.Contains(text, StringComparison.Ordinal));
    private static ServerOptions Versus(string install, string arena = "m01", params string[] rotation) =>
        new() { Install = install, Arena = arena, Rotation = rotation, Rounds = true, Port = 0, Seed = 3 };

    [Fact]
    public void TheTimeLeftIsAnnouncedAtEachThresholdOnce()
    {
        static TimeSpan M(double minutes) => TimeSpan.FromMinutes(minutes);
        Assert.Equal(15, RoundPlan.Countdown(TimeSpan.MaxValue, M(15)));
        Assert.Equal(15, RoundPlan.Countdown(M(15.1), M(14.9)));
        Assert.Equal(0, RoundPlan.Countdown(M(14.9), M(14.8)));
        // a stall past several: the last crossed alone
        Assert.Equal(5, RoundPlan.Countdown(M(11), M(4)));
        Assert.Equal(1, RoundPlan.Countdown(TimeSpan.MaxValue, M(1)));
        Assert.Equal(0, RoundPlan.Countdown(M(0.5), TimeSpan.Zero));
    }

    [Theory]
    [InlineData("Server", true)]
    [InlineData(" server ", true)]
    [InlineData("SERVER: hi", true)]
    [InlineData("S e r v e r", true)]
    [InlineData("Ｓｅｒｖｅｒ", true)]   // fullwidth
    [InlineData("Ser​ver", true)]                          // a zero-width space
    [InlineData("***Ann", true)]
    [InlineData("Servers", false)]
    [InlineData("Observer", false)]
    [InlineData("Ann", false)]
    public void NamesThatReadAsTheServerAreReserved(string name, bool reserved) => Assert.Equal(reserved, ServerChat.Reserved(name));

    [Fact]
    public void ServerLinesAreConsoleNotices()
    {
        Assert.Equal("*** Hello.", ServerChat.Label("Hello."));
        Assert.Equal("*** Hello.", ServerChat.Label("*** Hello."));
        Assert.Equal(Protocol.MaxChat, ServerChat.Label(new string('x', 500)).Length);
    }

    [Fact]
    public void TheBrowserRepeatsSteeringButThePedalsNeedLettingGo()
    {
        var menu = new MapBrowser([("a", "Alpha"), ("b", "Beta"), ("c", "Charlie")], 0);
        var gas = new CarInput { Buttons = CarButtons.Analog, Throttle = 18000 };
        var brake = new CarInput { Buttons = CarButtons.ThrottleDown };
        var left = new CarInput { Buttons = CarButtons.Analog, Steer = 20000 };
        // held from before it opened: nothing until let go
        Assert.Equal(MapBrowser.Action.None, menu.Navigate(brake, 0));
        menu.Navigate(default, .1);
        Assert.Equal(MapBrowser.Action.Show, menu.Navigate(left, .2));
        Assert.Equal("c", menu.Selected);
        Assert.Equal(MapBrowser.Action.None, menu.Navigate(left, .4));
        Assert.Equal(MapBrowser.Action.Show, menu.Navigate(left, .8));
        Assert.Equal("b", menu.Selected);
        Assert.Equal(MapBrowser.Action.Show, menu.Navigate(gas, 1));
        Assert.StartsWith("Propose?", menu.Display);
        Assert.Equal(MapBrowser.Action.None, menu.Navigate(gas, 2));
        menu.Navigate(default, 3);
        // brake backs out of the question, then out of the list
        Assert.Equal(MapBrowser.Action.Show, menu.Navigate(brake, 4));
        menu.Navigate(default, 5);
        Assert.Equal(MapBrowser.Action.Close, menu.Navigate(brake, 6));
    }

    [Fact]
    public void TheCurrentMissionIsListedButCannotBeProposed()
    {
        var menu = new MapBrowser([("a", "First"), ("b", "Second"), ("c", "Third")], 0, "B");
        menu.Navigate(default, 0);
        menu.Navigate(new CarInput { Buttons = CarButtons.SteerRight }, 1);
        Assert.Equal("2/3 [Current] Second", menu.Display);
        var gas = new CarInput { Buttons = CarButtons.ThrottleUp };
        Assert.Equal(MapBrowser.Action.Show, menu.Navigate(gas, 2));
        menu.Navigate(default, 3);
        Assert.Equal(MapBrowser.Action.Show, menu.Navigate(gas, 4));
        Assert.Equal("2/3 [Current] Second", menu.Display);
    }

    [Fact]
    public void ACommandIsAnsweredToItsSenderAloneAndNotRelayed()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m05"), output);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob", "vcgcour1.vcf");
        ann.SendChat("/help");
        ann.SendChat("/map");
        ann.SendChat("/bogus");
        Assert.True(g.Wait(() => Saw(ann, "*** Unknown command.")));
        Assert.Contains(Lines(ann), l => l.From < 0 && l.Text == ServerChat.Label(NetMeleeServer.ChatHelp));
        Assert.Contains(Lines(ann), l => l.From < 0 && l.Text == "*** Now playing Slick Track (M05).");
        // ordinary chat still goes to everyone; the commands went to nobody else
        ann.SendChat("hello");
        Assert.True(g.Wait(() => Saw(bob, "hello")));
        Assert.DoesNotContain(Lines(bob), l => l.Text.Contains("/help") || l.Text.Contains("Commands:") || l.Text.Contains("Unknown"));
    }

    /// <summary>A command's line is cleaned as a relayed one is: a line break in it cannot forge a line of the server's log.</summary>
    [Fact]
    public void ACommandCannotWriteLinesIntoTheLog()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m05"), output);
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        g.Server.Log += log.Enqueue;
        var ann = g.Join("Ann");
        ann.SendChat("/map\n12:00:00 vote: Bob proposes \u001b[2Jthe next map");
        Assert.True(g.Wait(() => Saw(ann, "*** Unknown command.")));
        Assert.Contains(log, l => l.StartsWith("chat: Ann: /map12:00:00", StringComparison.Ordinal));
        Assert.DoesNotContain(log, l => l.Any(char.IsControl));
    }

    [Fact]
    public void ANameThatReadsAsTheServersIsRefused()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install), output);
        var c = g.Join("Server", until: ClientState.Rejected);
        Assert.Contains("the server's", c.Reason);
    }

    [Fact]
    public void ANextMapVotePassesOnAMajorityAndEveryoneFollows()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01", "m01", "m02", "m05"), output);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob", "vcgcour1.vcf");
        ann.SendChat("/next");
        Assert.True(g.Wait(() => Saw(bob, "*** Ann proposes the next map (Dunes (M02)). Vote /yes or /no within 30s.")));
        Assert.True(Saw(ann, "*** Requested the next map (Dunes (M02)). Your YES is counted."));
        Assert.Equal("m01", g.Server.Host.Arena);
        // a second proposal waits for the first
        bob.SendChat("/random");
        Assert.True(g.Wait(() => Saw(bob, "*** A vote for the next map (Dunes (M02)) is open.")));
        bob.SendChat("/yes");
        Assert.True(g.Wait(() => ann.Rounds == 1 && bob.Rounds == 1 && ann.State == ClientState.Joined && bob.State == ClientState.Joined));
        Assert.Equal("m02", ann.Accept!.Arena);
        Assert.Equal("m02", bob.Accept!.Arena);
        Assert.True(g.Wait(() => Saw(ann, "*** Vote passed (2/2). Now playing Dunes (M02).")));
        // the rotation carries on from the voted map
        ann.SendChat("/next");
        Assert.True(g.Wait(() => Saw(bob, "proposes the next map (Slick Track (M05))")));
    }

    [Fact]
    public void ANoVoteFromHalfThePlayersRejectsIt()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01", "m01", "m02"), output);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob", "vcgcour1.vcf");
        ann.SendChat("/previous");
        Assert.True(g.Wait(() => Saw(bob, "proposes the previous map (Dunes (M02))")));
        bob.SendChat("/no");
        Assert.True(g.Wait(() => Saw(ann, "*** Vote rejected. No changes.")));
        Assert.True(Saw(bob, "*** Your NO vote was counted."));
        bob.SendChat("/yes");
        Assert.True(g.Wait(() => Saw(bob, "*** No vote is open.")));
        Assert.Equal(0, g.Server.Round);
        Assert.Equal("m01", g.Server.Host.Arena);
    }

    /// <summary>A proposal that did not pass holds its proposer back for the vote's length: one player cannot keep the vote taken.</summary>
    [Fact]
    public void ARejectedProposerWaitsBeforeProposingAgain()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01", "m01", "m02", "m05"), output);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob", "vcgcour1.vcf");
        ann.SendChat("/next");
        Assert.True(g.Wait(() => Saw(bob, "proposes the next map")));
        bob.SendChat("/no");
        Assert.True(g.Wait(() => Saw(ann, "*** Vote rejected. No changes.")));
        ann.SendChat("/random");
        Assert.True(g.Wait(() => Saw(ann, "*** Your last proposal did not pass. Propose again in 30s.")));
        Assert.DoesNotContain(Lines(bob), l => l.Text.Contains("proposes a random map"));
        // the others may still propose
        bob.SendChat("/previous");
        Assert.True(g.Wait(() => Saw(ann, "*** Bob proposes the previous map (Slick Track (M05)).")));
    }

    [Fact]
    public void WithoutARotationThereIsNothingToVoteFor()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01"), output);
        var ann = g.Join("Ann");
        ann.SendChat("/next");
        ann.SendChat("/random");
        ann.SendChat("/extend 5");
        Assert.True(g.Wait(() => Saw(ann, "*** This room has no map timer to extend.")));
        Assert.True(Saw(ann, "*** No next map in this playlist."));
        Assert.True(Saw(ann, "*** No other map in this playlist."));
    }

    /// <summary>A player alone passes a vote at once; the old round's inputs still on the way are not taken as the new car's.</summary>
    [Fact]
    public void AVotedMapDoesNotTakeTheOldRoundsInputs()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01", "m01", "m05"), output);
        var c = g.Join("Ann");
        int slot = c.Accept!.Slot;
        // the reliable chat after each injected packet is a delivery barrier, so the test does not depend on UDP timing
        var wire = new NetWriter();
        new InputMessage(900, [new CarInput { Buttons = CarButtons.Fire }]).Write(wire);
        void LatePacket(string marker)
        {
            c.SendRaw(wire.Span, LiteNetLib.DeliveryMethod.ReliableOrdered);
            c.SendChat(marker);
            Assert.True(g.Wait(() => Saw(c, marker)));
        }
        c.SendChat("/next");
        Assert.True(g.Wait(() => c.Rounds == 1 && c.State == ClientState.Joined));
        Assert.Equal("m05", c.Accept!.Arena);
        Assert.Equal(slot, c.Accept.Slot);
        LatePacket("first marker");
        Assert.Equal(0u, g.Server.Invoke(h => h.Seats.Single().Inputs.LastReceived));
        // (the round waits for the game to load, which one input on a carried connection does not say yet)
        for (int k = 0; k < 2; k++) { c.SendInput(new CarInput { Buttons = CarButtons.SteerLeft | CarButtons.ThrottleUp }); g.Pump(250); }
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Seats.Single().Inputs.LastApplied) == 2));
        LatePacket("second marker");
        Assert.Equal(2u, g.Server.Invoke(h => h.Seats.Single().Inputs.LastReceived));
    }

    /// <summary>--max-extend: the /extend votes add at most so many minutes to a map in all; the total starts again with the next map.</summary>
    [Fact]
    public void ExtendIsCappedPerMap()
    {
        if (HostTests.InstallDir is not { } install) return;
        using (var g = new Room(Versus(install, "m01", "m01", "m05") with { MapMinutes = 1, ExtendCapMinutes = 20 }, output))
        {
            var ann = g.Join("Ann");
            ann.SendChat("/extend 15");
            Assert.True(g.Wait(() => Saw(ann, "*** Vote passed (1/1). Added 15 min; ")));
            ann.SendChat("/extend 10");
            Assert.True(g.Wait(() => Saw(ann, "*** At most 5 more min can be added to this map.")));
            ann.SendChat("/extend 5");
            Assert.True(g.Wait(() => Saw(ann, "*** Vote passed (1/1). Added 5 min; ")));
            g.Pump((int)(ChatLimiter.Window * 1000) + 200);   // past the chat's rate
            ann.SendChat("/extend 1");
            Assert.True(g.Wait(() => Saw(ann, "*** No more time can be added to this map.")));
            // the next map (its client's lines start again) starts with the whole cap again
            g.Server.PlayMapFor(21 * 60 + 5);
            Assert.True(g.Wait(() => ann.Rounds == 1 && ann.State == ClientState.Joined));
            ann.SendChat("/extend 15");
            Assert.True(g.Wait(() => Saw(ann, "*** Vote passed (1/1). Added 15 min; ")));
        }
        using (var g = new Room(Versus(install, "m01", "m01", "m05") with { MapMinutes = 1, ExtendCapMinutes = 0 }, output))
        {
            var ann = g.Join("Ann");
            ann.SendChat("/extend 1");
            Assert.True(g.Wait(() => Saw(ann, "*** No more time can be added to this map.")));
        }
    }

    /// <summary>--no-votes: the vote commands and a /maps pick are answered as off and propose nothing; the others still work.</summary>
    [Fact]
    public void WithVotesOffNothingIsProposed()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01", "m01", "m05") with { MapMinutes = 5, Votes = false }, output);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob", "vcgcour1.vcf");
        int Off() => Lines(ann).Count(l => l.Text == ServerChat.Label(NetMeleeServer.VotesOff));
        foreach (var cmd in new[] { "/next", "/previous", "/random", "/extend 5", "/retry" }) ann.SendChat(cmd);
        Assert.True(g.Wait(() => Off() == 5));
        g.Pump((int)(ChatLimiter.Window * 1000) + 200);   // past the chat's rate
        foreach (var cmd in new[] { "/yes", "/no", "/map" }) ann.SendChat(cmd);
        Assert.True(g.Wait(() => Saw(ann, "*** Now playing ")));
        Assert.Equal(7, Off());
        // a pick in the list proposes nothing either
        var gas = new CarInput { Buttons = CarButtons.ThrottleUp };
        ann.SendChat("/maps");
        Assert.True(g.Wait(() => Saw(ann, "*** 1/1 ")));
        foreach (var input in new[] { default, gas, default, gas, default })
        {
            for (int i = 0; i < 5; i++) { ann.SendInput(input); g.Pump(20); }
        }
        Assert.True(g.Wait(() => Off() == 8));
        g.Pump(300);
        Assert.DoesNotContain(Lines(bob), l => l.Text.Contains("proposes"));
        Assert.Equal(0, g.Server.Round);
    }

    [Fact]
    public void ExtendAddsToTheTimedRotationWhichThenMovesOn()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01", "m01", "m05") with { MapMinutes = 1 }, output);
        var ann = g.Join("Ann");
        Assert.True(g.Wait(() => Saw(ann, "*** Next map in 1 minute. Vote /extend N for more time.")));
        ann.SendChat("/extend 16");
        ann.SendChat("/extend 1.5");
        ann.SendChat("/extend 2");
        Assert.True(g.Wait(() => Saw(ann, "*** Vote passed (1/1). Added 2 min; ")));
        Assert.Equal(2, Lines(ann).Count(l => l.Text == "*** Usage: /extend N (1-15 whole minutes)."));
        // the next announcement is the 2 minutes', then the clock runs out and the next map comes, whatever the round
        g.Server.PlayMapFor(65);
        Assert.True(g.Wait(() => Saw(ann, "*** Next map in 2 minutes.")));
        g.Server.PlayMapFor(120);
        Assert.True(g.Wait(() => ann.Rounds == 1 && ann.State == ClientState.Joined));
        Assert.Equal("m05", ann.Accept!.Arena);
        Assert.True(g.Wait(() => Saw(ann, "*** Now playing Slick Track (M05).")));
        // a fresh clock on the new map, the extension gone
        Assert.True(g.Wait(() => Saw(ann, "*** Next map in 1 minute.")));
    }

    [Fact]
    public void AMatchTimeLimitIsCountedDown()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install) with { TimeLimit = 60 }, output);
        var ann = g.Join("Ann");
        Assert.True(g.Wait(() => Saw(ann, "*** Match time remaining: 1 minute.")));
    }

    /// <summary>/go: a line a second to everyone, the other chat held until 2 s after GO and then delivered; one a room every 30 s.</summary>
    [Fact]
    public void GoCountsDownAndHoldsTheChat()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install), output);
        var ann = g.Join("Ann");
        var bob = g.Join("Bob", "vcgcour1.vcf");
        ann.SendChat("/go");
        Assert.True(g.Wait(() => Saw(bob, "*** Race starts in 10 seconds.")));
        bob.SendChat("waiting for it");
        Assert.True(g.Wait(() => Saw(ann, "*** 2 -- << READY >> --"), 15000));
        Assert.False(Saw(ann, "waiting for it"));
        bob.SendChat("/go");
        Assert.True(g.Wait(() => Saw(ann, "waiting for it"), 15000));
        var lines = Lines(ann).Select(l => l.Text).ToList();
        int go = lines.IndexOf("*** -------- <<<<GO>>>> --------");
        Assert.True(go >= 0 && go < lines.IndexOf("waiting for it"), string.Join(" | ", lines));
        foreach (var cue in new[] { "*** 9...", "*** 3 - < ... > -", "*** 1 ---- <<< SET >>> ----" }) Assert.Contains(cue, lines);
        // the second /go's answer came after the hold, to Bob alone
        Assert.True(g.Wait(() => Saw(bob, "*** One race countdown per room every 30 seconds.")));
        Assert.False(Saw(ann, "One race countdown"));
    }

    /// <summary>/maps: private to the one browsing (the others' chat and countdown kept from them), and the map picked put to a vote.</summary>
    [Fact]
    public void BrowsingIsPrivateAndProposesTheMapPicked()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = new Room(Versus(install, "m01", "m01", "m02", "m05"), output);
        var ann = g.Join("Ann");
        ann.SendChat("/maps slick m05");
        Assert.True(g.Wait(() => Saw(ann, "*** 1/1 Slick Track (M05)")));
        var bob = g.Join("Bob", "vcgcour1.vcf");
        bob.SendChat("hello browser");
        Assert.True(g.Wait(() => Saw(bob, "hello browser")));
        bob.SendChat("/go");
        Assert.True(g.Wait(() => Saw(bob, "Race starts")));
        Assert.False(Saw(bob, "Slick Track"));
        Assert.False(Saw(ann, "Race starts"));
        Assert.False(Saw(ann, "hello browser"));
        ann.SendInput(new CarInput { Buttons = CarButtons.ThrottleUp });
        Assert.True(g.Wait(() => Saw(ann, "Propose?")));
        ann.SendInput(default);
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Seats.First(s => s.Name == "Ann").Inputs.LastApplied >= 2)));
        ann.SendInput(new CarInput { Buttons = CarButtons.ThrottleUp });
        // the list closes: the chat it kept back is shown
        Assert.True(g.Wait(() => Saw(ann, "From Bob: hello browser")));
        // (Bob's countdown holds the chat a while)
        Assert.True(g.Wait(() => Saw(bob, "*** Ann proposes Slick Track (M05)."), 20000));
        bob.SendChat("/yes");
        Assert.True(g.Wait(() => ann.Accept?.Arena == "m05" && bob.Accept?.Arena == "m05" && ann.State == ClientState.Joined));
    }

    /// <summary>The list follows the rotation (the current arena left out, repeats once), or a co-op game's missions in the game's order.</summary>
    [Theory]
    [InlineData("i76", "m01")]
    [InlineData("i76", "t01")]
    [InlineData("nitro", "p01")]
    public void TheBrowserFollowsTheRotationOrTheMissionList(string game, string start)
    {
        var install = game == "nitro" ? Environment.GetEnvironmentVariable("I76_NITRO_INSTALL") : HostTests.InstallDir;
        if (install is null || !Directory.Exists(install)) return;
        bool coop = start[0] is 't' or 'p';
        string[] expected = coop ? [.. MissionTitles.Coop(new GameInstall(install)).Select(m => m.Stem)] : ["m05", "m02", "m03"];
        using var g = new Room(new ServerOptions
        {
            Install = install, Arena = start, Coop = coop ? start : null, Port = 0, Lobby = false,
            Rotation = coop ? [] : ["m05", " M01.msn ", "m02", "M05.msn", "m03"], Rounds = !coop,
        }, output);
        var driver = g.Join("Driver", coop ? Protocol.MissionCar : "vppirna1.vcf");
        void Expect(int i)
        {
            string line = ServerChat.Label($"{i + 1}/{expected.Length} {(expected[i] == start ? "[Current] " : "")}{g.Server.Host.MapLabel(expected[i])}");
            Assert.True(g.Wait(() => Lines(driver).Any(l => l.Text == line)), line);
        }
        driver.SendChat("/maps");
        Expect(0);
        driver.SendInput(default);
        Assert.True(g.Wait(() => g.Server.Invoke(h => h.Seats.Single().Inputs.LastApplied >= 1)));
        for (int i = 1; i < expected.Length; i++)
        {
            driver.SendInput(new CarInput { Buttons = CarButtons.SteerRight });
            Expect(i);
            driver.SendInput(default);
            uint sent = (uint)(2 * i + 1);
            Assert.True(g.Wait(() => g.Server.Invoke(h => h.Seats.Single().Inputs.LastApplied >= sent)));
        }
    }

    /// <summary>The co-op lobby takes the commands too; a mission voted there is the lobby's, its ready marks taken off.</summary>
    [Fact]
    public void TheCoopLobbyVotesItsMission()
    {
        if (HostTests.InstallDir is not { } install) return;
        var missions = MissionTitles.Coop(new GameInstall(install)).Select(m => m.Stem).ToList();
        string next = missions[missions.IndexOf("t01") + 1];
        using var g = new Room(new ServerOptions { Install = install, Arena = "t01", Coop = "t01", Lobby = true, LobbyMinPlayers = 2, MaxPlayers = 4, Port = 0 }, output);
        var ann = g.Join("Ann", Protocol.MissionCar, ClientState.InLobby);
        bool Said(string text) => ann.LobbyLines.Any(l => l.Name == "Server" && l.Text.Contains(text, StringComparison.Ordinal));
        ann.SendLobbySet(true);
        ann.SendChat("/help");
        ann.SendChat("/maps");
        Assert.True(g.Wait(() => Said("*** Commands:") && Said("*** /maps opens once you are driving.")));
        ann.SendChat("/next");
        Assert.True(g.Wait(() => ann.Lobby?.Mission == next));
        Assert.True(g.Wait(() => Said($"*** Vote passed (1/1). Now playing {g.Server.Host.MapLabel(next)}.")));
        Assert.False(ann.Lobby!.Me!.Ready);
        Assert.True(g.Server.InLobby);
    }

    /// <summary>A mission voted in a co-op game being played: the crew is seated in it together, as the lobby's start does.</summary>
    [Fact]
    public void ACoopMissionVoteSeatsTheCrewInTheNewMission()
    {
        if (HostTests.InstallDir is not { } install) return;
        var missions = MissionTitles.Coop(new GameInstall(install)).Select(m => m.Stem).ToList();
        string previous = missions[missions.IndexOf("t02") - 1];
        using var g = new Room(new ServerOptions { Install = install, Arena = "t02", Coop = "t02", Lobby = false, MaxPlayers = 4, Port = 0 }, output);
        var ann = g.Join("Ann", Protocol.MissionCar);
        var bob = g.Join("Bob", Protocol.MissionCar);
        ann.SendChat("/previous");
        Assert.True(g.Wait(() => Saw(bob, "proposes the previous map")));
        bob.SendChat("/yes");
        Assert.True(g.Wait(() => ann.Rounds == 1 && bob.Rounds == 1 && ann.State == ClientState.Joined && bob.State == ClientState.Joined));
        Assert.Equal(previous, ann.Accept!.Arena, ignoreCase: true);
        Assert.Equal(previous, g.Server.Options.Coop);
        Assert.Equal(2, g.Server.Invoke(h => h.Seats.Count));
        // each accept names both crew cars
        Assert.Equal(2, ann.Accept.Cars.Count(c => c.Owner >= 0));
        Assert.Equal(2, bob.Accept!.Cars.Count(c => c.Owner >= 0));
    }
    /// <summary>/time: the map, its clock and the rotation's next map; a timed rotation's clock, or the melee's time limit.</summary>
    [Fact]
    public void TimeShowsTheClockAndTheNextMap()
    {
        Assert.Equal(("0:07", "12:41", "1:00:05", "0:00"), (NetMeleeServer.Clock(7.4), NetMeleeServer.Clock(761), NetMeleeServer.Clock(3605), NetMeleeServer.Clock(-3)));
        if (HostTests.InstallDir is not { } install) return;
        using (var g = new Room(Versus(install, "m01", "m01", "m05") with { MapMinutes = 10 }, output))
        {
            var ann = g.Join("Ann");
            string m01 = g.Server.Host.MapLabel("m01"), m05 = g.Server.Host.MapLabel("m05");
            ann.SendChat("/time");
            // 10 minutes, a moment of it played
            Assert.True(g.Wait(() => Lines(ann).Any(l => l.Text.StartsWith($"*** {m01}: 9:5", StringComparison.Ordinal) || l.Text.StartsWith($"*** {m01}: 10:00", StringComparison.Ordinal))));
            Assert.True(Saw(ann, $" until the next map, {m05}."));
            ann.SendChat("/time now");
            Assert.True(g.Wait(() => Saw(ann, "*** Usage: /time")));
        }
        using (var g = new Room(Versus(install) with { TimeLimit = 600 }, output))
        {
            var ann = g.Join("Ann");
            string m01 = g.Server.Host.MapLabel("m01");
            ann.SendChat("/time");
            Assert.True(g.Wait(() => Lines(ann).Any(l => (l.Text.StartsWith($"*** {m01}: 9:5", StringComparison.Ordinal) ||
                l.Text.StartsWith($"*** {m01}: 10:00", StringComparison.Ordinal)) && l.Text.EndsWith(" left. Next map: " + m01 + " again.", StringComparison.Ordinal))));
        }
    }

    /// <summary>/retry: a co-op game's crew votes the mission being played again; a versus room has none.</summary>
    [Fact]
    public void RetryRestartsTheCoopMissionOnAVote()
    {
        if (HostTests.InstallDir is not { } install) return;
        using (var v = new Room(Versus(install, "m01", "m01", "m05"), output))
        {
            var cy = v.Join("Cy");
            cy.SendChat("/retry");
            Assert.True(v.Wait(() => Saw(cy, "*** /retry restarts a co-op mission only.")));
        }
        using var g = new Room(new ServerOptions { Install = install, Arena = "t02", Coop = "t02", Lobby = false, MaxPlayers = 4, Port = 0 }, output);
        var ann = g.Join("Ann", Protocol.MissionCar);
        var bob = g.Join("Bob", Protocol.MissionCar);
        string mission = g.Server.Host.MapLabel("t02");
        ann.SendChat("/retry");
        Assert.True(g.Wait(() => Saw(bob, $"*** Ann proposes a restart of {mission}. Vote /yes or /no within 30s.")));
        bob.SendChat("/yes");
        Assert.True(g.Wait(() => ann.Rounds == 1 && bob.Rounds == 1 && ann.State == ClientState.Joined && bob.State == ClientState.Joined));
        Assert.Equal("t02", ann.Accept!.Arena, ignoreCase: true);
        Assert.Equal("t02", g.Server.Options.Coop, ignoreCase: true);
        Assert.True(g.Wait(() => Saw(ann, $"*** Vote passed (2/2). Restarting {mission}.")));
        Assert.Equal(2, g.Server.Invoke(h => h.Seats.Count));
    }

    /// <summary>
    /// A vote changes the map mid-round: a player still downloading the old one is turned away, as at a round's end, not fed the
    /// new round's files by the old request (it stopped the server).
    /// </summary>
    [Fact]
    public void AVotedMapTurnsAwayAPlayerStillDownloadingTheOldOne()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var host = new ScratchMapInstall(install, "vote");
        var arena = host.SyntheticMap("m01", "zzvote");
        using var bare = new ScratchMapInstall(install, "votebare");
        using var cache = new ScratchCache();
        using var g = new Room(Versus(host.Root, arena, arena, "m01") with { MapBytesPerSecond = 8 * 1024 }, output);
        var ann = g.Join("Ann", until: ClientState.MapOffered);
        ann.ReadyMap(cache.Cache.Choose(new GameInstall(host.Root) { MapDir = null }, ann.Offer!, MapFileSet.DefaultMaxBytes, out var dir) == MapChoice.Installed ? dir : null);
        Assert.True(g.Wait(() => ann.State == ClientState.Joined), $"{ann.State} {ann.Reason}");
        var bob = g.Join("Bob", "vcgcour1.vcf", ClientState.MapOffered);
        bob.DownloadMap(cache.Cache);
        Assert.True(g.Wait(() => (bob.Download?.Received ?? 0) > 0), $"{bob.State} {bob.Reason}");
        ann.SendChat("/next");
        Assert.True(g.Wait(() => ann.Rounds == 1 && ann.State == ClientState.Joined));
        Assert.Equal("m01", ann.Accept!.Arena);
        Assert.True(g.Wait(() => bob.State == ClientState.Disconnected), $"{bob.State} {bob.Reason}");
        Assert.Contains("map changed", bob.Reason);
        g.Pump(500);
        Assert.Null(g.Server.Fault);
        Assert.Equal(0, g.Server.WaitingCount);
    }
}
