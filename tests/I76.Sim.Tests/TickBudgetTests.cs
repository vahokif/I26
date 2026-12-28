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
/// The tick's speed work (docs/tick-bench.md): the object grid's answers are the brute force's, in missions too, and a settled tick's garbage
/// stays in its budget. That it changes nothing the sim computes is checked with tick-bench --hashes against the build before it.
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
        // a box so far across that its edge is past what an int holds, on either side: still every object in between (a cast before
        // the clamp gives the first cell for it on x64, the last on ARM64)
        foreach (float far in (float[])[1e6f, 1e12f, 1e30f, float.MaxValue])
        {
            Assert.Equal(world.Objects.Count, world.Near(-far, far, -far, far, ref into));
            Assert.Equal(1, world.Near(80000, far, 80000, far, ref into));
            Assert.Equal(world.Objects.Count - 1, world.Near(-far, 80000, -far, 80000, ref into));
        }
        // a box that is not finite gets every object
        Assert.Equal(world.Objects.Count, world.Near(float.NaN, 0, 0, 1, ref into));
    }

    /// <summary>
    /// The grid follows everything that moves, breaks, throws or restores a placement in play: missions run with structures
    /// destroyed, gates slid, cars driven at the scenery and a snapshot put back (in the same session, and in one built afresh),
    /// and after every tick each car's swept box, and a box about a placement, get every object whose bounds meet it as they are
    /// then. (Something that moved bounds without <see cref="StaticObject.BoundsChanged"/> would leave the grid stale: two
    /// machines that built it at different moments would then play different games.)
    /// </summary>
    [Theory]
    [InlineData("I76_INSTALL", "t01")]
    [InlineData("I76_INSTALL", "t05")]
    [InlineData("I76_INSTALL", "t12")]
    [InlineData("I76_INSTALL", "m10")]
    [InlineData("I76_NITRO_INSTALL", "p01")]
    [InlineData("I76_NITRO_INSTALL", "p12")]
    public void TheObjectGridNeverMissesAnObjectInPlay(string game, string mission)
    {
        if (Environment.GetEnvironmentVariable(game) is not { Length: > 0 } dir || !Directory.Exists(dir)) return;
        var l = new SnapshotRig.Loaded(dir);
        var build = SnapshotRig.BuildOf(dir, mission);
        var (s, setup) = SnapshotRig.Make(l, build, SimRate.R20, 1);
        var rng = new Random(302);
        var near = new int[4];
        int destroyed = 0, slid = 0;
        void Check(string when)
        {
            var world = setup.Ground.World;
            void Box(float x0, float x1, float z0, float z1)
            {
                int n = world.Near(x0, x1, z0, z1, ref near);
                for (int i = 0, p = 0; i < world.Objects.Count; i++)
                {
                    var o = world.Objects[i];
                    bool Meets(Vector3 c, float r) => c.X + r >= x0 && c.X - r <= x1 && c.Z + r >= z0 && c.Z - r <= z1;
                    bool meets = Meets(o.Centre, o.Radius)
                        || o.SignPlacement && (o.Spheres.Count == 0 ? Meets(o.Centre, o.SphereRadius) : o.Spheres.Exists(sp => Meets(sp.Origin, sp.Reach) || Meets(sp.Centre, sp.Radius)));
                    while (p < n && near[p] < i) p++;
                    if (meets) Assert.True(p < n && near[p] == i, $"{mission} {when}: the grid misses {o.Name} at {o.Centre}");
                }
            }
            foreach (var v in s.World.Vehicles)
            {
                var (mid, r) = v.ColliderSphere();
                var a = v.Pos.ToVector3() + v.Rot.ToWorld(mid);
                var b = a + v.Vel * s.TickSeconds;
                Box(MathF.Min(a.X, b.X) - r, MathF.Max(a.X, b.X) + r, MathF.Min(a.Z, b.Z) - r, MathF.Max(a.Z, b.Z) + r);
            }
            var at = world.Objects[rng.Next(world.Objects.Count)].Centre;
            Box(at.X - 3, at.X + 3, at.Z - 3, at.Z + 3);
        }
        byte[]? snap = null;
        for (int t = 0; t < 600; t++)
        {
            var objects = setup.Ground.World.Objects;
            if (t % 9 == 0 && s.World.Player is { Wreck: false } car)
            {
                var o = objects[rng.Next(objects.Count)];
                float yaw = rng.NextSingle() * 6.28f;
                var f = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
                var p = o.Centre - f * 8;
                car.Pos = new I76.Sim.Math.Double3(p.X, s.World.Ground.BareHeight(p.X, p.Z) + 1, p.Z);
                car.Rot = new I76.Sim.Math.Rows(Vector3.Cross(Vector3.UnitY, f), Vector3.UnitY, f);
                car.Vel = f * (10 + 60 * rng.NextSingle());
            }
            if (t % 13 == 0 && objects[rng.Next(objects.Count)] is { Destroyed: false, Thrown: false } victim) { setup.Damage.DestroyStructure(victim); destroyed++; }
            if (t % 120 == 30) foreach (var g in setup.Ground.World.Gated) if (g.TriggerGate()) slid++;
            s.Tick(new CarInput[s.Drivers.Count]);
            setup.Combat.Events.Clear();
            setup.Damage.Events.Clear();
            Check($"tick {t}");
            if (t == 200 || t == 400) snap = s.Snapshot();
            if (t == 280) { s.Restore(snap!); Check("restored in place"); }
            if (t == 480)
            {
                (s, setup) = SnapshotRig.Make(l, build, SimRate.R20, 2);
                Check("built afresh");
                s.Restore(snap!);
                Check("restored afresh");
            }
        }
        Assert.True(destroyed > 10, $"{destroyed} structures destroyed");
        if (mission is "t12") Assert.True(slid > 0, "no gate slid");
    }
}
