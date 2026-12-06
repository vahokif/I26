using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using I76.Sim.Math;
using I76.Sim.Missions;
using I76.Sim.Session;
using I76.Sim.Terrain;
using I76.Sim.Trip;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;
using Xunit.Abstractions;

namespace I76.Sim.Tests;

/// <summary>
/// The Craterizer (the port's cut dropper, docs/deviations.md): its definition made from the Landmines', the craters it leaves in
/// every ground query, and the Hidden Weapons &amp; Cars rule that offers it.
/// </summary>
public class CraterizerTests(ITestOutputHelper output)
{
    private static string? Dir(string env) => Environment.GetEnvironmentVariable(env) is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    [Fact]
    public void ACratersBowlIsDeepestInTheMiddleWithARimAndNothingPastItsFoot()
    {
        var c = new Craters();
        c.Add(100, 200, 5, 1.5f, 0.3f);
        Assert.Equal(-1.5f, c.Height(100, 200), 4);
        Assert.Equal(0.3f, c.Height(105, 200), 4);                     // the lip: the rim's top
        Assert.Equal(0f, c.Height(100, 200 + 5 * Craters.Outer), 4);   // the rim's foot
        Assert.Equal(0f, c.Height(130, 200));
        Assert.False(c.Offset(130, 200, out _, out _, out _));
        // deeper toward the middle all the way, rising past the lip and falling to nothing
        float prev = c.Height(100, 200);
        for (float r = 0.25f; r <= 5; r += 0.25f) { float h = c.Height(100 + r, 200); Assert.True(h > prev, $"{r}: {h} after {prev}"); prev = h; }
        for (float r = 5.25f; r < 7.5f; r += 0.25f) { float h = c.Height(100 + r, 200); Assert.True(h < prev, $"{r}: {h} after {prev}"); prev = h; }
    }

    [Fact]
    public void TheSlopeIsTheHeightsDerivative()
    {
        var c = new Craters();
        c.Add(0, 0, 5.5f, 1.5f, 0.35f);
        foreach (var (x, z) in new[] { (1.0, 2.0), (-3.0, 1.5), (4.9, 0.3), (6.5, -1.0), (2.0, -7.0) })
        {
            Assert.True(c.Offset(x, z, out _, out float gx, out float gz));
            const double e = 1e-3;
            float nx = (c.Height(x + e, z) - c.Height(x - e, z)) / (float)(2 * e), nz = (c.Height(x, z + e) - c.Height(x, z - e)) / (float)(2 * e);
            Assert.True(MathF.Abs(nx - gx) < 2e-2f && MathF.Abs(nz - gz) < 2e-2f, $"({x}, {z}): slope {gx}, {gz} against {nx}, {nz}");
        }
    }

    [Fact]
    public void OverlappingCratersAddUpToALimit()
    {
        var c = new Craters();
        c.Add(0, 0, 5, 1.5f, 0.3f);
        c.Add(0, 0, 5, 1.5f, 0.3f);
        Assert.Equal(Craters.Lowest, c.Height(0, 0));
        Assert.True(c.Offset(0, 0, out _, out float gx, out float gz) && gx == 0 && gz == 0);
        // one beside another: the second's rim inside the first's bowl fills it in part, no step anywhere
        var d = new Craters();
        d.Add(0, 0, 5, 1.5f, 0.3f);
        d.Add(6, 0, 5, 1.5f, 0.3f);
        float prev = d.Height(-8, 0);
        for (float x = -8; x <= 14; x += 0.05f)
        {
            float h = d.Height(x, 0);
            Assert.True(MathF.Abs(h - prev) < 0.06f, $"{x}: {h} after {prev}");
            prev = h;
        }
    }

    [Fact]
    public void PastTheCapTheOldestCraterGoes()
    {
        var c = new Craters();
        for (int i = 0; i < Craters.Max + 3; i++) c.Add(i * 100, 0, 5, 1.5f, 0.3f);
        Assert.Equal(Craters.Max, c.Count);
        Assert.Equal(Craters.Max + 3, c.Made);
        Assert.Equal(0f, c.Height(0, 0));                       // the first three gave way
        Assert.Equal(-1.5f, c.Height(300, 0), 4);
        Assert.Equal(4, c.Stamps[0].Serial);
    }

    /// <summary>The ground a car stands on: the heightfield with the craters on it, height and normal (Query, BareHeight and BareNormal alike).</summary>
    [Fact]
    public void TheGroundsQueriesCarryTheCraters()
    {
        if (Dir("I76_INSTALL") is not { } dir) return;
        var vfs = new AssetVfs(new GameInstall(dir));
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), new GameInstall(dir).Resolve("miss16", "m01.msn")!);
        var g = new TerrainGround(w.Terrain, new Surface[8]);
        double x = 2500.3, z = 2600.7;
        var (h0, n0) = g.Query(x, 0, z);
        float far = g.Height(x + 40, z);
        g.Craters.Add((float)x, (float)z, 5.5f, 1.5f, 0.35f);
        var (h1, n1) = g.Query(x, 0, z);
        Assert.Equal(h0 - 1.5f, h1, 3);
        Assert.Equal(h1, g.BareHeight(x, z));
        Assert.Equal(far, g.Height(x + 40, z));                // nothing changes off the crater
        // on the bowl's side the normal leans toward the middle
        var side = g.Query(x + 3, 0, z).Normal;
        var plain = new TerrainGround(w.Terrain, new Surface[8]).Normal(x + 3, z);
        Assert.True(side.X < plain.X - 0.2f, $"{side} against {plain}");
        Assert.Equal(g.BareNormal(x + 3, z), side);
        Assert.Equal(g.OriginalHeight(x, z), h0, 3);           // the roads' heights leave it out
        output.WriteLine($"ground {h0:0.00} -> {h1:0.00}, normal {n0} -> {n1}, side {side}");
    }

    [Fact]
    public void TheCraterizerIsMadeFromTheLandminesAndOfferedOnlyWithHiddenContent()
    {
        foreach (var dir in new[] { Dir("I76_INSTALL"), Dir("I76_NITRO_INSTALL") })
        {
            if (dir is null) continue;
            var vfs = new AssetVfs(new GameInstall(dir));
            bool nitro = vfs.Install.IsNitro;
            Assert.Contains(CutWeapons.CraterizerFile, vfs.Names);
            var g = GizmoDef.Read(CutWeapons.CraterizerFile, vfs.Read(CutWeapons.CraterizerFile))!;
            var mine = GizmoDef.Read("glandmin.gdf", vfs.Read("glandmin.gdf"))!;
            output.WriteLine($"{(nitro ? "nitro" : "base")}: landmines dmg {mine.Damage} hp {mine.HitPoints} mass {mine.Mass} life {mine.Life} rate {mine.Rate} delay {mine.Delay} ammo {mine.Ammo} kind {mine.Kind:x} fire {mine.FireSound} impacts {string.Join(",", mine.Ordnance!.ImpactXdf)} / {string.Join(",", mine.Ordnance.ImpactWav)}");
            Assert.Equal(("Craterizer", 6u, 7u, 0x13u, 0x13u), (g.Name, g.Class, g.Tier, g.Kind, g.Ordnance!.Kind));
            Assert.Equal((CutWeapons.CraterizerDamage, CutWeapons.CraterizerAmmo, CutWeapons.CraterizerFuse), (g.Damage, g.Ammo, g.Life));
            Assert.Equal(("3craterizer_on", "3craterizer_off"), (g.PlateOn, g.PlateOff));
            Assert.Equal(mine.FireSound, g.FireSound);
            var part = PartsDatabase.Build(vfs).ByStem(CutWeapons.CraterizerFile)!;
            Assert.Equal((8, "drp07", 6, 7), (part.Type, part.Code, part.Class, part.Tier));
            Assert.Equal((6, 7), WeaponRestrictions.KeyOf(vfs, CutWeapons.CraterizerFile));
            Assert.True(HiddenContent.ShellHides("gcrater", nitro));
            Assert.False(HiddenContent.Offered("gcrater", nitro, natk: true, hidden: false));
            Assert.True(HiddenContent.Offered("gcrater", nitro, natk: false, hidden: true));
            // the server: refused with the setting off, let in with it on
            var offered = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vpbug" };
            Assert.Contains("Hidden Weapons", HiddenContent.Check(vfs, offered, nitro, false, "vpbug", ["gcrater.gdf"]));
            Assert.Null(HiddenContent.Check(vfs, offered, nitro, true, "vpbug", ["gcrater.gdf"]));
        }
    }

    // ---- in a mission ----

    /// <summary>The Piranha (vppirna1.vcf) with the Craterizer where its Landmines were, in the addon overlay as a saved variant would be.</summary>
    private static string CraterCar(AssetVfs vfs)
    {
        const string name = "zzcrater.vcf";
        var text = System.Text.Encoding.Latin1.GetString(vfs.Read("vppirna1.vcf"));
        Assert.Contains("glandmin.gdf", text);
        AssetVfs.Addon[name] = System.Text.Encoding.Latin1.GetBytes(text.Replace("glandmin.gdf", "gcrater.gdf\0"));
        return name;
    }

    /// <summary>Full throttle straight on; the Craterizer's key held on <paramref name="drop"/>'s ticks.</summary>
    private static CarInput[] Keys(SimSession s, Func<int, bool> drop)
    {
        var p = s.World.Player!;
        int i = p.Armory!.Weapons.FindIndex(w => w.Def.Kind == Combat.CraterKind);
        var b = CarButtons.ThrottleUp | (drop(s.Ticks) ? (CarButtons)((uint)CarButtons.Hardpoint1 << i) : 0);
        var inputs = new CarInput[s.Drivers.Max(d => d.Slot) + 1];
        inputs[0] = new CarInput { Buttons = b };
        return inputs;
    }

    private static (SimSession S, MissionSetup Setup) Mission(SnapshotRig.Loaded l, string car) =>
        SnapshotRig.Make(l, SnapshotRig.BuildOf(l.Dir, "m01", car), SimRate.R20, 7);

    private static void Run(SimSession s, int ticks, Func<int, bool> drop, List<ulong>? hashes = null)
    {
        for (int i = 0; i < ticks; i++)
        {
            s.Tick(Keys(s, drop));
            SnapshotRig.TakeEvents(s);
            hashes?.Add(s.StateHash());
        }
    }

    private static bool Drops(int t) => t is 20 or 21;

    /// <summary>
    /// The player drops a Craterizer bomb and drives on: it settles behind, blows when its fuse (4 s) is out and leaves a crater the
    /// ground then carries. Two builds fed the same keys agree tick for tick (the same state hash); a snapshot with the bomb ticking,
    /// and one with the crater made, each restore into a fresh build that goes on exactly as the original did, the crater with it.
    /// </summary>
    [Fact]
    public void TheBombBlowsACraterTheSameEveryTimeAndSnapshotsCarryIt()
    {
        if (SnapshotRig.Install is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        string car = CraterCar(l.Vfs);
        var (a, _) = Mission(l, car);
        var (b, _) = Mission(l, car);
        Assert.Contains(a.World.Player!.Armory!.Weapons, w => w.Def.Kind == Combat.CraterKind);
        List<ulong> ha = [], hb = [];
        Run(a, 50, Drops, ha);
        var bomb = Assert.Single(a.Combat!.Rounds, r => r.Kind == Combat.CraterKind);
        Assert.True(bomb.Settled, "the bomb lies on the ground");
        var ticking = a.Snapshot();
        Run(a, 80, Drops, ha);
        Run(b, 130, Drops, hb);
        Assert.Equal(ha, hb);
        var craters = a.World.Craters!;
        var c = Assert.Single(craters.Stamps);
        Assert.Equal(c, Assert.Single(b.World.Craters!.Stamps));
        Assert.DoesNotContain(a.Combat.Rounds, r => r.Kind == Combat.CraterKind);
        output.WriteLine($"crater at {c.X:0.00}, {c.Z:0.00}; the car {Vector3.Distance(a.World.Player!.Pos.ToVector3(), new Vector3(c.X, (float)a.World.Player.Pos.Y, c.Z)):0} m on");
        // the ground the cars drive on has it
        float bare = new TerrainGround(SimWorld.TerrainOf(a.World.Ground)!.Tiles, new Surface[8]).Height(c.X, c.Z);
        Assert.Equal(bare - Combat.CraterDepth, a.World.Ground.Query(c.X, bare + 1, c.Z).Height, 2);

        // the bomb's snapshot, restored into a fresh build, blows the same crater
        var (f1, _) = Mission(l, car);
        f1.Restore(ticking);
        List<ulong> h1 = [];
        Run(f1, 80, Drops, h1);
        Assert.Equal(ha.Skip(50), h1);
        Assert.Equal(craters.Stamps, f1.World.Craters!.Stamps);

        // the crater's snapshot, restored into a fresh build: the crater is there and the play goes on as before
        var made = a.Snapshot();
        List<ulong> more = [];
        Run(a, 40, Drops, more);
        var (f2, _) = Mission(l, car);
        Assert.Equal(0, f2.World.Craters!.Count);
        f2.Restore(made);
        Assert.Equal(craters.Stamps, f2.World.Craters.Stamps);
        Assert.Equal(craters.Made, f2.World.Craters.Made);
        List<ulong> h2 = [];
        Run(f2, 40, Drops, h2);
        Assert.Equal(more, h2);
    }

    /// <summary>
    /// A car driven straight through a crater (the original's physics, 20 Hz): it drops into the bowl, below the ground it was on, and
    /// climbs out the far side onto the ground again, right side up and still going.
    /// </summary>
    [Fact]
    public void ACarDrivesIntoACraterAndOutAgain()
    {
        if (SnapshotRig.Install is not { } dir) return;
        var l = new SnapshotRig.Loaded(dir);
        var (s, _) = SnapshotRig.Make(l, SnapshotRig.BuildOf(dir, "m01"), SimRate.R20, 7);
        var p = s.World.Player!;
        var plain = new TerrainGround(SimWorld.TerrainOf(s.World.Ground)!.Tiles, new Surface[8]);
        CarInput[] Throttle() { var k = new CarInput[s.Drivers.Max(d => d.Slot) + 1]; k[0] = new CarInput { Buttons = CarButtons.ThrottleUp }; return k; }
        // up to speed, then a crater 30 m ahead on its line
        for (int i = 0; i < 25; i++) { s.Tick(Throttle()); SnapshotRig.TakeEvents(s); }
        var fwd = p.Rot.Forward with { Y = 0 };
        fwd = Vector3.Normalize(fwd);
        var at = p.Pos.ToVector3() + fwd * 16;
        s.World.Craters!.Add(at.X, at.Z, Combat.CraterRadius, Combat.CraterDepth, Combat.CraterRim);
        // how far the car's origin stands under the ground it was on (negative: above it), on the way in
        float Under() { var q = p.Pos.ToVector3(); return plain.Height(q.X, q.Z) - q.Y; }
        float ride = Under(), deepest = float.MinValue, speedIn = p.Speed;
        bool past = false;
        for (int i = 0; i < 160 && !past; i++)
        {
            s.Tick(Throttle()); SnapshotRig.TakeEvents(s);
            var q = p.Pos.ToVector3();
            float along = Vector3.Dot(q - at, fwd);
            if (MathF.Abs(along) < Combat.CraterRadius) deepest = MathF.Max(deepest, Under() - ride);
            past = along > Combat.CraterRadius * Craters.Outer + 8;
        }
        var end = p.Pos.ToVector3();
        output.WriteLine($"in at {speedIn * 3.6f:0} km/h; {deepest:0.00} m lower than on the ground at the deepest; out at {p.Speed * 3.6f:0} km/h, up {p.Rot.Up.Y:0.00}, {Under() - ride:0.00} m off its ride height");
        Assert.True(deepest > 0.8f, $"the car went only {deepest:0.00} m down");
        Assert.True(past, "the car did not come out of the crater");
        Assert.True(p.Rot.Up.Y > 0.8f, "the car is not upright");
        Assert.True(p.Speed > 5f, "the car stopped");
        Assert.True(MathF.Abs(Under() - ride) < 0.5f, "the car is not back on the ground");
    }

    private sealed class Flat : IGround
    {
        public (float Height, Vector3 Normal) Query(double x, double y, double z) => (0, Vector3.UnitY);
        public int SurfaceId(double x, double z) => 0;
        public Surface Surface(int id) => new(2f, 0.03f, 0, 0, 0);
    }

    private static readonly GizmoDef BombDef = new("gcrater.gdf", "Craterizer", 6, 7, 900, 300, 120, 4, 3, 0.5f, 1, 5, Combat.CraterKind, 4, 0, "", "", 0, [], [],
        new OrdnanceDef(Combat.CraterKind, 0, 1, 2, 0, ["xcarx1.xdf", "", "", ""], ["vexplode.wav", "", "", ""]), []);

    private static Round Bomb(Vehicle owner, Vector3 at) => new()
    {
        Kind = Combat.CraterKind, Shooter = owner, Def = BombDef, Ord = BombDef.Ordnance!, Pos = at, PrevPos = at, Rot = Rows.Identity,
        Life = 4, Launched = true, Settled = true, Damage = 900, Age = 2,
    };

    /// <summary>
    /// A round that meets a bomb lying on the ground sets it off at once (a moment later, <see cref="Combat.ChainDelay"/>), not when its
    /// fuse is out; its blast sets off another bomb near it.
    /// </summary>
    [Fact]
    public void AShotSetsABombOffAndItsBlastTheNext()
    {
        var world = new SimWorld(new Flat(), new I76.Sim.Rng.CrtRand(1));
        var shooter = new Vehicle { Pos = new I76.Sim.Math.Double3(0, 0, -40) };
        var combat = new Combat(world, _ => null);
        var a = Bomb(shooter, new Vector3(0, 0, 0));
        var b = Bomb(shooter, new Vector3(6, 0, 0));
        var far = Bomb(shooter, new Vector3(60, 0, 0));
        combat.Rounds.AddRange([a, b, far]);
        var gun = Armory.HandgunDef(1);
        var shot = new Round
        {
            Kind = gun.Kind, Shooter = new Vehicle(), Def = gun, Ord = gun.Ordnance!, Pos = new Vector3(0, 0.3f, -30), PrevPos = new Vector3(0, 0.3f, -30),
            Rot = Rows.Identity, LocalVel = new Vector3(0, 0, 120), Life = 2.5f, Damage = 1,
        };
        combat.Rounds.Add(shot);
        var blasts = new List<(int Tick, Vector3 At)>();
        for (int t = 0; t < 20; t++)
        {
            combat.Frame(0.05f);
            blasts.AddRange(combat.Events.OfType<Impact>().Where(i => i.Kind == Combat.CraterKind).Select(i => (t, i.At)));
            combat.Events.Clear();
        }
        output.WriteLine(string.Join("; ", blasts.Select(x => $"tick {x.Tick} at {x.At.X}")));
        Assert.Equal([0f, 6f], blasts.Select(x => x.At.X));
        Assert.True(blasts[0].Tick < 12 && blasts[1].Tick > blasts[0].Tick && blasts[1].Tick < 16, "long before the fuse (80 ticks)");
        Assert.Contains(far, combat.Rounds);                 // out of reach: still ticking
    }
}


