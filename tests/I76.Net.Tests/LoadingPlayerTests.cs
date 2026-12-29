using System.Diagnostics;
using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Vfs;
using I76.Net;
using I76.Server;
using I76.Sim.Missions;
using I76.Sim.Session;
using Xunit;
using Xunit.Abstractions;

namespace I76.Net.Tests;

/// <summary>
/// A player whose own game is still loading (#318): seated, but its car waits out of the world until its first input, so that nobody
/// sees, shoots or hunts it behind its player's loading screen (docs/multiplayer.md "Players still loading").
/// </summary>
public class LoadingPlayerTests(ITestOutputHelper output)
{
    /// <summary>A server and its clients: the ones in <see cref="Driving"/> have loaded and send inputs, the rest only listen, as a game behind its card does.</summary>
    private sealed class Table : IDisposable
    {
        public required NetMeleeServer Server;
        public readonly List<MeleeClient> Clients = [];
        public readonly HashSet<MeleeClient> Driving = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _input;

        public MeleeClient Join(string name, string car = "vppirna1.vcf")
        {
            var c = new MeleeClient();
            c.Connect("127.0.0.1", Server.Port, name, car);
            Clients.Add(c);
            Assert.True(Wait(() => c.State == ClientState.Joined), $"{name}: {c.State} {c.Reason}");
            return c;
        }

        public bool Wait(Func<bool> done, int ms = 20000)
        {
            var t = Stopwatch.StartNew();
            while (!done() && t.ElapsedMilliseconds < ms)
            {
                foreach (var c in Clients) c.Poll();
                if (_clock.Elapsed.TotalSeconds - _input >= 0.05)
                {
                    _input = _clock.Elapsed.TotalSeconds;
                    foreach (var c in Driving) if (c.State == ClientState.Joined) c.SendInput(default);
                }
                Thread.Sleep(5);
            }
            return done();
        }

        public void Pump(int ms) => Wait(() => false, ms);
        public uint Tick => Server.Invoke(h => (uint)h.Tick);
        public bool InWorld(MeleeClient c) => Server.Invoke(h => h.Setup.World.Vehicles.Any(v => (v.NetId & 0xffffff) == c.Accept!.CarSerial));

        public void Dispose()
        {
            foreach (var c in Clients) c.Dispose();
            Server.Dispose();
        }
    }

    private Table Start(ServerOptions o)
    {
        var server = new NetMeleeServer(o with { Port = 0 });
        server.Log += m => output.WriteLine($"[server] {m}");
        server.Start();
        return new Table { Server = server };
    }

    private static IEnumerable<NetEvent> Events(MeleeClient c) => c.Events.SelectMany(b => b.Events);

    /// <summary>
    /// Ann plays with bots, Bob joins and loads: his car is in nobody's world, snapshot or bot's sights, his own game has it in place for
    /// its first picture, and his first input brings it in there, whole, told to Ann as any car that comes.
    /// </summary>
    [Fact]
    public void AJoinersCarComesInWithItsFirstInput()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(new ServerOptions { Install = install, Arena = "m01", Seed = 3, Bots = 3, MaxPlayers = 8, Rounds = true });
        var ann = g.Join("Ann");
        g.Driving.Add(ann);
        Assert.True(g.Wait(() => g.InWorld(ann)));
        var bob = g.Join("Bob", "vcgcour1.vcf");
        int car = bob.Accept!.CarSerial;
        Assert.Contains(bob.Accept.Cars, c => c.Serial == car && c.Owner == bob.Accept.Slot);
        g.Pump(1500);
        Assert.False(g.InWorld(bob));
        Assert.DoesNotContain(ann.Snapshots.Values[^1].Cars, c => c.Serial == car);
        Assert.DoesNotContain(Events(ann).OfType<SpawnEvent>(), e => e.Car.Serial == car);
        Assert.Contains(ann.Scores!.Players, p => p.Name == "Bob");      // (he is at the table)
        g.Server.Invoke(h =>
        {
            var m = h.Setup.Script!.Melee!;
            var held = m.Players.Single(p => p.Name == "Bob");
            Assert.True(held.Waiting);
            Assert.DoesNotContain(held.Car, h.Setup.World.Humans);
            Assert.All(m.Players.Where(p => p.IsBot), b => Assert.NotSame(held.Entity, b.Entity.OrderTarget));
        });
        // his own game sees his car stand still where it will come in
        var seen = bob.Snapshots.Values[^1].Cars.Single(c => c.Serial == car).Pos.ToVector3();
        Assert.Equal(seen, bob.Snapshots.Values[0].Cars.Single(c => c.Serial == car).Pos.ToVector3());

        g.Driving.Add(bob);
        Assert.True(g.Wait(() => g.InWorld(bob)));
        Assert.True(g.Wait(() => Events(ann).OfType<SpawnEvent>().Any(e => e.Car.Serial == car && e.Car.Name == "Bob")));
        Assert.True(g.Wait(() => ann.Snapshots.Values[^1].Cars.Any(c => c.Serial == car)));
        g.Server.Invoke(h =>
        {
            var p = h.Setup.Script!.Melee!.Players.Single(x => x.Name == "Bob");
            Assert.False(p.Waiting);
            Assert.Contains(p.Car, h.Setup.World.Humans);
            Assert.True(Vector3.Distance(p.Car.Pos.ToVector3(), seen) < 2 || p.Car.NetGeneration > 0, "moved without a new generation");
        });
    }

    /// <summary>With only loading players there is nobody to play for: the bots and the clock wait for the first picture, and go on without whoever never gets there.</summary>
    [Fact]
    public void TheRoundWaitsForTheFirstPlayerOnly()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(new ServerOptions { Install = install, Arena = "m01", Seed = 3, Bots = 3, MaxPlayers = 8, Rounds = true });
        var ann = g.Join("Ann");
        var bob = g.Join("Bob");
        uint at = g.Tick;
        g.Pump(700);
        Assert.Equal(at, g.Tick);
        g.Driving.Add(ann);
        Assert.True(g.Wait(() => g.Tick > at + 20));
        Assert.True(g.InWorld(ann));
        Assert.False(g.InWorld(bob));
        // he gives up: nothing of his is left, no wreck where he never was
        int car = bob.Accept!.CarSerial;
        bob.Leave();
        Assert.True(g.Wait(() => g.Server.Players == 1));
        Assert.True(g.Wait(() => Events(ann).OfType<LeftEvent>().Any()));
        Assert.DoesNotContain(Events(ann), e => e is KilledEvent k && k.Car == car);
    }

    /// <summary>
    /// The next round loads in every game again: nobody's car is in until that player's game drives on the new arena, and an input the old
    /// scene still sends after the new accept (it goes a frame later) is not that.
    /// </summary>
    [Fact]
    public void ANewRoundWaitsForEachPlayerAgain()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(new ServerOptions { Install = install, Arena = "m01", Rotation = ["m01", "m05"], TimeLimit = 2, Rounds = true, RoundPause = 1, Seed = 3 });
        var ann = g.Join("Ann");
        var bob = g.Join("Bob");
        g.Driving.UnionWith([ann, bob]);
        Assert.True(g.Wait(() => g.InWorld(ann) && g.InWorld(bob)));
        g.Server.Invoke(h => h.Setup.Script!.Melee!.Rules.TimeLimit = 1);
        Assert.True(g.Wait(() => g.Server.Host.Over, 30000));
        g.Driving.Clear();
        Assert.True(g.Wait(() => ann.Rounds == 1 && ann.State == ClientState.Joined && bob.Rounds == 1 && bob.State == ClientState.Joined));
        ann.SendInput(default);
        bob.SendInput(default);
        g.Pump(600);
        Assert.False(g.InWorld(ann) || g.InWorld(bob));
        Assert.Equal(0u, g.Tick);
        g.Driving.Add(ann);
        Assert.True(g.Wait(() => g.InWorld(ann) && g.Tick > 10));
        Assert.False(g.InWorld(bob));
        g.Driving.Add(bob);
        Assert.True(g.Wait(() => g.InWorld(bob)));
    }

    /// <summary>The host's savestate carries a waiting player as it is: the successor's game has him waiting too, and lets him in.</summary>
    [Fact]
    public void ASuccessorKeepsAWaitingPlayerWaiting()
    {
        if (HostTests.InstallDir is not { } install) return;
        var o = new ServerOptions { Install = install, Arena = "m01", Seed = 3 };
        var host = new MeleeHost(o);
        var ann = host.Join("Ann", "vppirna1.vcf", 0);
        for (int i = 0; i < 20; i++) host.Step();
        var bob = host.Join("Bob", "vcgcour1.vcf", 0);
        host.Withhold(bob);
        Assert.True(host.Waiting(bob));
        for (int i = 0; i < 20; i++) host.Step();
        var next = new MeleeHost(o);
        next.RestoreMigrated(host.Session.Snapshot());
        Assert.Equal(host.Session.StateHash(), next.Session.StateHash());
        var back = next.Seats.Single(s => s.Slot == bob.Slot);
        Assert.False(next.Waiting(next.Seats.Single(s => s.Slot == ann.Slot)));
        Assert.True(next.Waiting(back));
        Assert.Contains(next.AcceptFor(back).Cars, c => c.Serial == back.CarSerial);
        next.Step();
        Assert.True(next.Waiting(back));
        back.Inputs.Add(new InputMessage(1, [default]));
        next.Step();
        Assert.False(next.Waiting(back));
        Assert.Contains(next.TakeEvents().OfType<SpawnEvent>(), e => e.Car.Serial == back.CarSerial);
    }

    /// <summary>A place someone else stands on by the time the player is ready is not used: another free spawn point.</summary>
    [Fact]
    public void ATakenPlaceIsLeftForAnother()
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3 });
        var ann = host.Join("Ann", "vppirna1.vcf", 0);
        host.Step();
        var bob = host.Join("Bob", "vcgcour1.vcf", 0);
        host.Withhold(bob);
        var place = bob.Actor.Car.Pos;
        ann.Actor.Car.Pos = place;
        bob.Inputs.Add(new InputMessage(1, [default]));
        host.Step();
        Assert.False(host.Waiting(bob));
        Assert.True(Vector3.Distance(bob.Actor.Car.Pos.ToVector3(), place.ToVector3()) > 20);
    }

    /// <summary>Capture the flag and a race: a waiting player takes no flag, runs no lap and is not blown up with the losers.</summary>
    [Theory]
    [InlineData("n11.cf2", MeleeKind.Ctf)]
    [InlineData("n21.rac", MeleeKind.Race)]
    public void AWaitingPlayerIsOutOfTheNitroModesToo(string arena, MeleeKind kind)
    {
        if (Environment.GetEnvironmentVariable("I76_NITRO_INSTALL") is not { Length: > 0 } nitro || !Directory.Exists(nitro)) return;
        var host = new MeleeHost(new ServerOptions { Install = nitro, Arena = arena, Kind = kind, CtfTeams = 2, Seed = 3, Bots = 2, MaxPlayers = 8, GoalValue = 1 });
        host.Join("Ann", "vppirna1.vcf", 1);
        var bob = host.Join("Bob", "vppirna1.vcf", 2);
        host.Withhold(bob);
        var melee = ((MeleeMode)host.Mode).Game;
        var place = bob.Actor.Car.Pos;
        for (int i = 0; i < 40; i++) host.Step();
        typeof(MeleePlayer).GetProperty("Kills")!.SetValue(melee.Players.Single(p => p.Name == "Ann"), 1);
        if (melee.Ctf is { } ctf) ctf.TeamCaptures[1] = 1;
        for (int i = 0; i < 20; i++) host.Step();
        Assert.True(host.Mode.Ended);
        Assert.True(host.Waiting(bob));
        Assert.Equal(place, bob.Actor.Car.Pos);
        Assert.False(bob.Actor.Destroyed);
        Assert.Equal((0, 0), (bob.Actor.Kills, bob.Actor.Deaths));
    }

    /// <summary>Co-op: a late joiner's car is beside a teammate only once its game is ready; until then its seat is held and empty.</summary>
    [Fact]
    public void ALateCoopJoinerComesInWithItsFirstInput()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var g = Start(new ServerOptions { Install = install, Arena = "t01", Coop = "t01", MaxPlayers = 4, Seed = 7, ListenHost = true });
        var hal = g.Join("Hal", Protocol.MissionCar);
        g.Driving.Add(hal);
        Assert.True(g.Wait(() => g.Tick > 10));
        var ann = g.Join("Ann", "vcgcour1.vcf");
        Assert.Contains(ann.Accept!.Cars, c => c.Serial == ann.Accept.CarSerial);
        g.Pump(700);
        Assert.False(g.InWorld(ann));
        Assert.DoesNotContain(hal.Snapshots.Values[^1].Cars, c => c.Serial == ann.Accept.CarSerial);
        // the seat is hers: the next one gets another
        var bob = g.Join("Bob", Protocol.MissionCar);
        Assert.NotEqual(ann.Accept.Coop!.Seat, bob.Accept!.Coop!.Seat);
        g.Driving.Add(ann);
        Assert.True(g.Wait(() => g.InWorld(ann)));
        Assert.True(g.Wait(() => Events(hal).OfType<SpawnEvent>().Any(e => e.Car.Serial == ann.Accept.CarSerial)));
        g.Server.Invoke(h =>
        {
            var seats = h.Setup.Script!.Host.Coop!.Seats;
            Assert.True(seats[ann.Accept.Coop.Seat].Alive);
            Assert.True(Vector3.Distance(seats[ann.Accept.Coop.Seat].Car.Pos.ToVector3(), seats[0].Car.Pos.ToVector3()) < 60);
        });
        Assert.False(g.InWorld(bob));
    }
}

/// <summary>A test's client as a game that has loaded: an input every 50 ms while it is polled.</summary>
internal static class LoadedClient
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MeleeClient, Stopwatch> Sent = [];

    public static void Drive(this MeleeClient c)
    {
        if (c.State != ClientState.Joined) return;
        if (Sent.TryGetValue(c, out var at) && at.ElapsedMilliseconds < 50) return;
        Sent.AddOrUpdate(c, Stopwatch.StartNew());
        c.SendInput(default);
    }
}
