using System.Numerics;
using I76.Server;
using I76.Sim.Damage;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

/// <summary>/stats, /last and /car: a driver's own tally and build ratings, privately, kept on a dedicated server without the observation.</summary>
public class ChatStatsTests
{
    [Fact]
    public void TheAnswersFitAChatLine()
    {
        var most = new DrivingStats(99_999, 188, 3599, 3000, 7700, 12);
        string[] lines =
        [
            ChatStats.Match(99, 99, most),
            ChatStats.Last(new LifeRecord { Stats = most, Killer = new string('W', Protocol.MaxName), Teammate = true }),
            ChatStats.Car("Picard Piranha", new DriverPerformance(4210.5, 389.9, 118.4, new DriverFirepower(18.44, 6, 40.2, 4, 1))),
            NetMeleeServer.ChatHelp, NetMeleeServer.DriverHelp,
        ];
        foreach (var line in lines) Assert.True(("*** " + line).Length <= Protocol.MaxChat, line);
    }

    [Fact]
    public void TheMatchTheLastLifeAndTheBuildRead()
    {
        Assert.Equal("This map: 1 kill, 2 deaths, 30/77 hits (39%), 1.0 mi, top 88 mph, longest life 2:41.",
            ChatStats.Match(1, 2, new DrivingStats(1609.344, 88, 161, 30, 77, 1)));
        var life = new DrivingStats(2414, 64, 95, 3, 12, 0);
        Assert.Equal("Last life 1:35, 1.5 mi, top 64 mph, 3/12 hits (25%), 0 kills. Killed by Bob.", ChatStats.Last(new LifeRecord { Stats = life, Killer = "Bob" }));
        Assert.EndsWith("Teamkilled by Bob.", ChatStats.Last(new LifeRecord { Stats = life, Killer = "Bob", Teammate = true }));
        Assert.EndsWith("You destroyed your own car.", ChatStats.Last(new LifeRecord { Stats = life, Self = true }));
        Assert.EndsWith("Died in a fall.", ChatStats.Last(new LifeRecord { Stats = life, Cause = DeathCause.Fall }));
        Assert.EndsWith("Died in a rollover.", ChatStats.Last(new LifeRecord { Stats = life, Cause = DeathCause.Rollover }));
        Assert.EndsWith("Destroyed.", ChatStats.Last(new LifeRecord { Stats = life }));
        Assert.StartsWith("No finished life", ChatStats.Last(null));
        Assert.Equal("Picard Piranha: 3,950 lb, 260 hp (15.19 lb/hp), top 108 mph, guns strip 8.5 lb/s armor, fire 40 dps.",
            ChatStats.Car("Picard Piranha", new DriverPerformance(3950, 260, 108.2, new DriverFirepower(8.5, 0, 40.2, 2, 0))));
        Assert.Equal("Your car: no build ratings for this car.", ChatStats.Car(null, null));
    }

    /// <summary>A death keeps the life just ended, and what the mode says ended it after the tick, until the next one ends.</summary>
    [Fact]
    public void ADeathKeepsTheLifeJustEnded()
    {
        var tally = new DriverTally();
        var car = new Vehicle { Speed = 10 };
        tally.BeginTick(car, true);
        car.Pos = new(3, 0, 4);
        tally.Hits = 2; tally.Fired = 4;
        tally.Ending.Killer = "Bob";
        tally.EndTick(car, false, 0.1);
        var first = Assert.IsType<LifeRecord>(tally.LastLife);
        Assert.Equal(new DrivingStats(5, 22, 0.1, 2, 4, 0), first.Stats);
        tally.Ending.Cause = DeathCause.Fall;
        Assert.Equal(DeathCause.Fall, first.Cause);
        tally.BeginTick(car, false);
        tally.EndTick(car, true, 0.1);
        tally.BeginTick(car, true);
        tally.EndTick(car, true, 0.1);
        Assert.Same(first, tally.LastLife);
        Assert.Null(tally.Ending.Killer);
        tally.BeginTick(car, true);
        tally.EndTick(car, false, 0.1);
        Assert.NotSame(first, tally.LastLife);
        Assert.Equal("Bob", first.Killer);
    }

    private static void Kill(MeleeHost host, Vehicle victim, Vehicle by)
    {
        // rounds until the car dies: the killing one carries the credit
        for (int i = 0; i < 500 && !DamageModel.IsDead(victim); i++)
        {
            var hit = new DamagePacket { Attacker = by, Mask = 1, Kind = DamageKind.Round };
            hit.Ch[0] = 200;
            host.Setup.Damage.Apply(victim, hit, Vector3.Zero);
        }
        Assert.True(DamageModel.IsDead(victim));
        host.Step();
    }

    /// <summary>Without the observation (no control channel, no spectator) a dedicated server keeps the tallies; a listen host does not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastNamesTheKillerAndStatsCountTheKill(bool self)
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 76 });
        Assert.False(host.Options.Observe);
        var ann = host.Join("Ann", "vppirna1.vcf", 0);
        var bob = host.Join("Bob", "vppirna1.vcf", 0);
        host.Step();
        Assert.StartsWith("No finished life", host.LastLine(bob));
        Kill(host, bob.Player.Car, self ? bob.Player.Car : ann.Player.Car);
        Assert.EndsWith(self ? "You destroyed your own car." : "Killed by Ann.", host.LastLine(bob));
        Assert.StartsWith("This map: 0 kills, 1 death,", host.StatsLine(bob));
        Assert.StartsWith(self ? "This map: 0 kills," : "This map: 1 kill,", host.StatsLine(ann));
        Assert.Contains(" lb/hp)", host.CarLine(bob));
    }

    [Fact]
    public void ABotIsNamedAsOnTheScoreboard()
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 76, Bots = 1 });
        var bob = host.Join("Bob", "vppirna1.vcf", 0);
        for (int i = 0; i < 5 && host.Bots.Count == 0; i++) host.Step();
        var bot = Assert.Single(host.Bots);
        Kill(host, bob.Player.Car, bot.Player.Car);
        Assert.EndsWith($"Killed by {bot.Name}.", host.LastLine(bob));
    }

    /// <summary>The observation turned on in a game under way takes the tallies as they are: nothing is counted twice.</summary>
    [Fact]
    public void ObservingLaterCountsNothingTwice()
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 76 });
        var ann = host.Join("Ann", "vppirna1.vcf", 0);
        var bob = host.Join("Bob", "vppirna1.vcf", 0);
        host.Step();
        host.StartObserving();
        Kill(host, bob.Player.Car, ann.Player.Car);
        Assert.Equal((1, 1), (ann.Tally.Kills, bob.Tally.Deaths));
    }

    [Fact]
    public void TheCommandsAnswerTheSenderAlone()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0 });
        server.Start();
        using var ann = new MeleeClient();
        ann.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf");
        bool Saw(string text) => ann.Events.SelectMany(b => b.Events).OfType<ChatEvent>().Any(c => c.Text.Contains(text, StringComparison.Ordinal));
        void Wait(Func<bool> done) => Assert.True(SpinWait.SpinUntil(() => { ann.Poll(); return done(); }, 10000));
        Wait(() => ann.State == ClientState.Joined);
        ann.SendChat("/help");
        Wait(() => Saw("*** Commands: ") && Saw("*** Your driving: /stats"));
        ann.SendChat("/stats");
        Wait(() => Saw("*** This map: 0 kills, 0 deaths, no shots, "));
        ann.SendChat("/last");
        Wait(() => Saw("*** No finished life on this map yet."));
        ann.SendChat("/car");
        Wait(() => Saw(" lb/hp), top "));
    }
}
