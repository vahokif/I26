using I76.Formats.Assembly;
using I76.Formats.Vfs;
using I76.Sim.Missions;
using I76.Sim.Session;
using I76.Sim.Terrain;
using I76.Sim.Vehicles;
using Xunit;
using Xunit.Abstractions;

namespace I76.Sim.Tests;

/// <summary>
/// Smooth Terrain (docs/deviations.md): off, the ground is the original's heightfield to the bit; on, every height and normal
/// the simulation asks of the terrain is the modern look's drawn triangles (DrawnGround), the cars stand on them, a snapshot carries
/// the rule, and a game on it replays tick for tick.
/// </summary>
public class SmoothTerrainTests(ITestOutputHelper output)
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static (MissionSetup Setup, MissionWorld World) Build(string mission, bool smooth, IReadOnlyList<string>? melee = null, MeleeRules? rules = null)
    {
        var install = new GameInstall(InstallDir!);
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        var w = new MissionWorld(vfs, asm, install.Resolve("miss16", mission + ".msn")!);
        return (MissionSetup.Build(vfs, w, asm, melee: melee, meleeRules: rules, seed: 7, smoothTerrain: smooth), w);
    }

    private static TerrainGround Terrain(MissionSetup s) => SimWorld.TerrainOf(s.World.Ground)!;

    [Fact]
    public void OffTheGroundIsTheOriginalsToTheBit()
    {
        if (InstallDir is null) return;
        var (setup, w) = Build("m13", smooth: false);
        var t = Terrain(setup);
        Assert.False(setup.World.SmoothTerrain);
        Assert.False(t.Smooth);
        Assert.Null(t.Drawn);
        var bare = new TerrainGround(w.Terrain, new Surface[8], w.Outside);
        var rng = new Random(2);
        var p = setup.World.Player!.Pos;
        for (int k = 0; k < 5000; k++)
        {
            double x = p.X + (rng.NextDouble() - 0.5) * 2000, z = p.Z + (rng.NextDouble() - 0.5) * 2000;
            Assert.Equal(bare.Height(x, z), t.Height(x, z));
            Assert.Equal(bare.Normal(x, z), t.Normal(x, z));
        }
    }

    /// <summary>
    /// On, the terrain's height and normal are the drawn ground's (at random points about M13's spawn pit, whose canyon walls the
    /// modern look moves furthest), the car starts standing on it, and it is not the heightfield there.
    /// </summary>
    [Fact]
    public void OnTheCarsStandOnTheDrawnGround()
    {
        if (InstallDir is null) return;
        var (setup, w) = Build("m13", smooth: true);
        var t = Terrain(setup);
        Assert.True(setup.World.SmoothTerrain);
        var drawn = t.Drawn!;
        var bare = new TerrainGround(w.Terrain, new Surface[8], w.Outside);
        var rng = new Random(4);
        var p = setup.World.Player!.Pos;
        double far = 0;
        for (int k = 0; k < 5000; k++)
        {
            double x = p.X + (rng.NextDouble() - 0.5) * 300, z = p.Z + (rng.NextDouble() - 0.5) * 300;
            Assert.True(drawn.TryQuery(x, z, out float h, out var n));
            Assert.Equal(h, t.Height(x, z));
            Assert.Equal(n, t.Normal(x, z));
            Assert.Equal((h, n), setup.World.Ground.Query(x, -1000, z));   // under any structure
            far = System.Math.Max(far, System.Math.Abs(h - bare.Height(x, z)));
        }
        output.WriteLine($"m13: drawn ground up to {far:0.00} m off the heightfield within 150 m of the spawn");
        Assert.True(far > 1, "the drawn ground differs from the heightfield on the canyon's walls");
        var car = setup.World.Player!;
        Assert.True(drawn.TryQuery(car.Pos.X, car.Pos.Z, out float ch, out _));
        Assert.Equal(ch, (float)car.Pos.Y, 3);
        // and back off: the original's at once
        setup.World.SmoothTerrain = false;
        Assert.Equal(bare.Height(p.X + 40, p.Z + 25), t.Height(p.X + 40, p.Z + 25));
    }

    private static readonly MeleeRules Network = new() { Network = true };

    private static (SimSession Session, MissionSetup Setup) Melee(bool smooth)
    {
        var (setup, _) = Build("m13", smooth, ["vppirna1.vcf", "vcgcour1.vcf"], Network);
        var game = setup.Melee!;
        game.AddPlayer("valepre1.vcf", "p0");
        game.AddPlayer("vppirna1.vcf", "p1");
        game.Start();
        var s = new SimSession(setup, SessionOptions.Network);
        foreach (var pl in game.Players) s.AddDriver(pl.Car);
        return (s, setup);
    }

    private static CarInput Keys(int t, int who)
    {
        var b = CarButtons.None;
        int u = t + who * 97;
        if (u % 400 < 330) b |= CarButtons.ThrottleUp;
        if (u % 250 is > 60 and < 110) b |= who == 0 ? CarButtons.SteerLeft : CarButtons.SteerRight;
        if (u % 120 < 50) b |= CarButtons.Fire;
        return new CarInput { Buttons = b, Steer = 0, Throttle = 25000 };
    }

    /// <summary>
    /// A snapshot's header says its rule (format 20), so the game builds the mission's drawing for it (the smoothed terrain or the classic
    /// one) before restoring the body, which carries it too.
    /// </summary>
    [Fact]
    public void TheHeaderSaysTheRule()
    {
        if (InstallDir is null) return;
        foreach (bool smooth in new[] { false, true })
        {
            var (setup, _) = Build("a01", smooth);
            var snap = new SimSession(setup).Snapshot();
            Assert.Equal(smooth, I76.Sim.Save.SnapshotHeader.Read(snap).SmoothTerrain);
        }
    }

    /// <summary>
    /// A network melee on M13 with the rule on: two scripted humans and two AI cars for 30 s hash the same tick for tick when the
    /// inputs are played again on a fresh build; a snapshot taken half way, restored into a session built with the rule off, turns
    /// it back on and goes on exactly as the first did. The cars meet the drawn ground (their wheels' ground is off the heightfield's).
    /// </summary>
    [Fact]
    public void AGameOnTheDrawnGroundReplaysTickForTick()
    {
        if (InstallDir is null) return;
        int ticks = (int)(30 / SimRate.Default.TickSeconds), half = ticks / 2;
        var (a, sa) = Melee(smooth: true);
        var bare = new TerrainGround(Terrain(sa).Tiles, new Surface[8], Terrain(sa).Outside);
        var hashes = new List<ulong>();
        byte[]? snap = null;
        double off = 0;
        for (int t = 0; t < ticks; t++)
        {
            if (t == half) snap = a.Snapshot();
            a.Tick([Keys(t, 0), Keys(t, 1)]);
            sa.Combat.Events.Clear(); sa.Damage.Events.Clear();
            hashes.Add(a.StateHash());
            foreach (var v in sa.World.Vehicles)
                foreach (var wh in v.Wheels)
                    if (wh.Ground != 0) off = System.Math.Max(off, System.Math.Abs(wh.Ground - bare.Height(v.Pos.X, v.Pos.Z)));
        }
        output.WriteLine($"wheels' ground up to {off:0.00} m off the heightfield under their car");

        var (b, sb) = Melee(smooth: true);
        for (int t = 0; t < ticks; t++)
        {
            b.Tick([Keys(t, 0), Keys(t, 1)]);
            sb.Combat.Events.Clear(); sb.Damage.Events.Clear();
            Assert.True(hashes[t] == b.StateHash(), $"tick {t}: the replay diverged");
        }

        var (c, sc) = Melee(smooth: false);
        c.Restore(snap!);
        Assert.True(sc.World.SmoothTerrain);
        Assert.True(Terrain(sc).Smooth);
        for (int t = half; t < ticks; t++)
        {
            c.Tick([Keys(t, 0), Keys(t, 1)]);
            sc.Combat.Events.Clear(); sc.Damage.Events.Clear();
            Assert.True(hashes[t] == c.StateHash(), $"tick {t}: the restored game diverged");
        }
    }
}
