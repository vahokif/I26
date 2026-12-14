using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Vfs;
using I76.Sim.Collision;
using I76.Sim.Missions;
using I76.Sim.Rng;
using I76.Sim.Session;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// The tick's speed work (docs/tick-bench.md): the object grid's answers are the brute force's, and a settled tick's garbage stays
/// in its budget. That it changes nothing the sim computes is checked with tick-bench --hashes against the build before it.
/// </summary>
public class TickBudgetTests
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    /// <summary>The mission from its start at 20 Hz, nobody at the wheel, as tick-bench plays it.</summary>
    private static (SimSession Session, MissionSetup Setup)? Mission(string name)
    {
        if (InstallDir is not { } dir) return null;
        var install = new GameInstall(dir);
        if (install.FindMission(name) is not { } path) return null;
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var setup = MissionSetup.Build(vfs, new MissionWorld(vfs, asm, path), asm, null, melee: null, rand: new CrtRand(1));
        var session = new SimSession(setup, rate: SimRate.R20);
        if (setup.World.Player is { } p) session.AddDriver(p);
        return (session, setup);
    }

    private static void Tick(SimSession s, MissionSetup setup, CarInput[] none)
    {
        s.Tick(none);
        setup.Combat.Events.Clear();
        setup.Damage.Events.Clear();
    }

    /// <summary>
    /// The tick's garbage once a mission has settled: the median of 400 ticks, which allocation makes as deterministic as the sim
    /// (no machine's speed moves it). Measured with tick-bench at 20 Hz, the steady median and p99 a tick: T01 2.7 and 6.5 kB,
    /// T05 7.8 and 11.0 kB, T06 16.3 and 26.8 kB (before the grid and the garbage cut: 194, 415 and 211 kB).
    /// </summary>
    [Theory]
    [InlineData("t01", 6 * 1024)]
    [InlineData("t05", 12 * 1024)]
    [InlineData("t06", 24 * 1024)]
    public void ASettledTickStaysInItsGarbageBudget(string mission, long budget)
    {
        if (Mission(mission) is not { } m) return;
        var (session, setup) = m;
        CarInput[] none = [default];
        for (int t = 0; t < 400; t++) Tick(session, setup, none);    // past the intro and the first-time paths
        var per = new List<long>();
        for (int t = 0; t < 400; t++)
        {
            long a = GC.GetAllocatedBytesForCurrentThread();
            Tick(session, setup, none);
            per.Add(GC.GetAllocatedBytesForCurrentThread() - a);
        }
        per.Sort();
        long median = per[per.Count / 2];
        Assert.True(median <= budget, $"{mission}: a settled tick allocates {median} bytes (median of 400), over its {budget}");
    }

    [Fact]
    public void TheObjectGridGivesEveryObjectWhoseBoundsMeetTheBoxInListOrder()
    {
        var rng = new Random(76);
        var world = new StaticWorld();
        for (int i = 0; i < 600; i++)
        {
            var c = new Vector3(rng.NextSingle() * 4000 - 2000, 0, rng.NextSingle() * 4000 - 2000);
            var half = new Vector3(rng.NextSingle() * 40 + 0.5f, 3, rng.NextSingle() * 40 + 0.5f);
            world.AddBox($"b{i}", 2, c - half, c + half);
        }
        // one huge, one far outside the others
        world.AddBox("huge", 2, new Vector3(-3000, 0, -3000), new Vector3(3000, 5, 3000));
        world.AddBox("far", 2, new Vector3(90000, 0, 90000), new Vector3(90010, 5, 90010));
        var into = new int[4];
        for (int q = 0; q < 2000; q++)
        {
            if (q == 1000)
            {
                // a placement's bounds move (as a collapse or a refresh moves them): the next answer follows
                foreach (var o in world.Objects.Take(50)) { o.Centre += new Vector3(700, 0, -300); o.Radius *= 1.5f; }
                StaticObject.BoundsChanged();
            }
            float x = rng.NextSingle() * 5000 - 2500, z = rng.NextSingle() * 5000 - 2500, w = rng.NextSingle() * 60, d = rng.NextSingle() * 60;
            if (q % 97 == 0) (x, z) = (90005, 90005);
            int n = world.Near(x, x + w, z, z + d, ref into);
            var want = Enumerable.Range(0, world.Objects.Count).Where(i =>
            {
                var o = world.Objects[i];
                return !(o.Centre.X + o.Radius < x || o.Centre.X - o.Radius > x + w || o.Centre.Z + o.Radius < z || o.Centre.Z - o.Radius > z + d);
            }).ToList();
            Assert.Equal(want, into.Take(n).ToList());
        }
        // a box that is not finite gets every object
        Assert.Equal(world.Objects.Count, world.Near(float.NaN, 0, 0, 1, ref into));
    }
}
