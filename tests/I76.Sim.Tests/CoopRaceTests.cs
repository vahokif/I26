using I76.Sim.Fsm;
using I76.Sim.Missions;
using I76.Sim.Session;
using Xunit;
using Xunit.Abstractions;

namespace I76.Sim.Tests;

/// <summary>
/// T04's race in co-op (#292): Patriot, the Bandit and the Roadknight are ordered round the track with "the player" as the target, in
/// co-op the human nearest each. Another human nearer is no new order: they drive on round the track, as in single player.
/// </summary>
public class CoopRaceTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheRacersDriveTheirLapsWhoeverIsNearest(int humans)
    {
        if (SnapshotRig.Install is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        var (s, setup) = SnapshotRig.Make(l, SnapshotRig.BuildOf(l.Dir, "t04", coop: CoopSetup.Of(humans)), SimRate.R20, 1);
        var h = setup.Script!.Host;
        var racers = h.Entities.Where(e => e.Vehicle is not null && !h.IsHumanEntity(e)).ToList();
        Assert.Equal(3, racers.Count);
        var laps = racers.ToDictionary(r => r, _ => 0);
        var at = racers.ToDictionary(r => r, _ => 0);
        var target = new Dictionary<Entity, Entity?>();
        int changes = 0, back = 0;
        for (int i = 0; i < 20 * 105; i++)
        {
            var inputs = new CarInput[s.Drivers.Count];
            if (i is > 40 and < 60) inputs[0].Commands = CarCommands.Skip;
            s.Tick(inputs);
            SnapshotRig.TakeEvents(s);
            foreach (var r in racers)
            {
                if (r.Order != AiOrder.Evade) continue;
                if (target.TryGetValue(r, out var was) && was != r.OrderTarget) changes++;
                target[r] = r.OrderTarget;
                int n = r.Path!.Count;
                if (r.NavIndex < at[r]) { if (at[r] >= n - 2) laps[r]++; else back++; }
                at[r] = r.NavIndex;
            }
        }
        output.WriteLine($"{humans} humans: laps {string.Join(", ", laps.Values)}, the nearest human changed {changes} times, {back} turns back");
        if (humans > 1) Assert.True(changes > 0, "nobody passed anybody");
        Assert.Equal(0, back);
        Assert.All(laps.Values, n => Assert.True(n >= 1, "stuck"));
    }
}
