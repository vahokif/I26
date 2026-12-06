using System.Numerics;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using I76.Sim.Damage;
using I76.Sim.Math;
using I76.Sim.Rng;
using I76.Sim.Save;
using I76.Sim.Session;
using I76.Sim.Terrain;
using I76.Sim.Trip;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// The port's restored cut weapons (docs/hidden-content.md §6): the Devolver's cylinder and its shells, the Unhappiness
/// Delivery System's short stream, its burn and its puddles, the hidden-content rules, the checklist and the savestate.
/// </summary>
public class RestoredWeaponTests(Xunit.Abstractions.ITestOutputHelper log)
{
    private static string? Dir(string v) => Environment.GetEnvironmentVariable(v) is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static IEnumerable<AssetVfs> Installs()
    {
        foreach (var v in new[] { "I76_INSTALL", "I76_NITRO_INSTALL" })
            if (Dir(v) is { } d) yield return new AssetVfs(new GameInstall(d));
    }

    private sealed class Flat : IGround
    {
        public (float Height, Vector3 Normal) Query(double x, double y, double z) => (0, Vector3.UnitY);
        public int SurfaceId(double x, double z) => 0;
        public Surface Surface(int id) => new(2f, 0.03f, 0, 0, 0);
    }

    private sealed class Sink : IDamageSink
    {
        public readonly List<(object Victim, DamagePacket P)> Hits = [];
        public void Apply(object victim, DamagePacket p, Vector3 hitLocal) => Hits.Add((victim, p));
    }

    /// <summary>A weapon alone on a fixed front mount at (0, 1, 2), looking along +z.</summary>
    private static Weapon Mount(AssetVfs vfs, Vehicle shooter, string gdf)
    {
        var def = GizmoDef.Read(gdf, vfs.Read(gdf))!;
        var w = new Weapon
        {
            Def = def, Hardpoint = new Hardpoint(gdf[..^4], 1, 1, 1, new Transform([1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 1, 2])),
            MountKind = 1, MuzzlePos = new(0, 1, 2), BaseRot = Rows.Identity, Hp = (int)def.HitPoints, MaxHp = (int)def.HitPoints, Damage = (int)def.Damage, Ammo = (int)def.Ammo,
        };
        shooter.Armory!.Weapons.Clear();
        shooter.Armory.Weapons.Add(w);
        return w;
    }

    private sealed record Range(SimWorld World, Combat Combat, Sink Sink, Vehicle Shooter, Vehicle Target, Weapon Weapon);

    /// <summary>The player's Piranha with <paramref name="gdf"/> alone on its nose, a Piranha standing <paramref name="dist"/> ahead, broadside.</summary>
    private static Range Set(AssetVfs vfs, string gdf, float dist, uint seed = 1)
    {
        var world = new SimWorld(new Flat(), new CrtRand(seed));
        var shooter = VehicleFactory.Create(vfs, "vppirna1.vcf");
        var target = VehicleFactory.Create(vfs, "vppirna1.vcf");
        target.Pos = new Double3(0, 0, dist);
        target.Rot = Rows.AboutY(MathF.PI / 2);
        world.Vehicles.Add(shooter); world.Vehicles.Add(target);
        world.Player = shooter;
        var sink = new Sink();
        var combat = new Combat(world, n => vfs.TryRead(n) is { } d ? EffectDef.Read(n, d) : null) { Damage = sink };
        return new Range(world, combat, sink, shooter, target, Mount(vfs, shooter, gdf));
    }

    private static void Hold(Range r, bool on) => r.Shooter.Armory!.PlayerTriggers(false, [on, false, false, false, false]);

    [Fact]
    public void TheMadeFilesCarryTheirNumbersAndTheirDonorsModel()
    {
        foreach (var vfs in Installs())
        {
            foreach (var s in CutWeapons.Guns)
            {
                var g = GizmoDef.Read(s.File, vfs.Read(s.File))!;
                var donor = GizmoDef.Read(s.Donor, vfs.Read(s.Donor))!;
                Assert.Equal((s.Name, s.Class, s.Tier, s.Damage, s.Burst, s.Rate, s.Delay, donor.Kind), (g.Name, g.Class, g.Tier, g.Damage, g.Burst, g.Rate, g.Delay, g.Kind));
                Assert.Equal(donor.Geometry.Select(n => n.Name), g.Geometry.Select(n => n.Name));
                Assert.Equal(CutWeapons.PlateNames(s), (g.PlateOn, g.PlateOff));
                // the model and its muzzles scaled about the gizmo's origin
                for (int i = 0; i < 4; i++)
                    if (donor.GunPoints[i] is { } dp) Assert.Equal(dp.Translation[2] * s.Scale, g.GunPoints[i]!.Translation[2], 4);
                Assert.Equal(((int)s.Class, (int)s.Tier), WeaponRestrictions.KeyOf(vfs, s.File) is { } k ? (k.Class, k.Tier) : default);
                Assert.Equal(s.Name, HiddenContent.WeaponName(vfs, s.File));
            }
            // the puddles' model is the Fire-Dropper's ground fire
            var uds = GizmoDef.Read("gfuds.gdf", vfs.Read("gfuds.gdf"))!;
            var fire = GizmoDef.Read("gfirdrop.gdf", vfs.Read("gfirdrop.gdf"))!;
            Assert.Equal(fire.OrdnanceGeometry.Select(n => n.Name), uds.OrdnanceGeometry.Select(n => n.Name));
            // no shipped weapon shares a restored one's (class, tier), nor do two restored ones (the Smoke Screen and the Craterizer too)
            var keys = vfs.Names.Where(n => n.EndsWith(".gdf", StringComparison.OrdinalIgnoreCase) && !CutWeapons.Is(n))
                .Select(n => WeaponRestrictions.KeyOf(vfs, n)).ToHashSet();
            var restored = CutWeapons.Builders.Keys.Where(vfs.Exists).Select(n => WeaponRestrictions.KeyOf(vfs, n)).ToList();
            Assert.Equal(6, restored.Count);
            Assert.Equal(restored.Count, restored.Distinct().Count());
            Assert.All(restored, k => Assert.DoesNotContain(k, keys));
            // the parts database lists them with their weights (the garage's)
            var db = PartsDatabase.Build(vfs);
            Assert.Equal(175f, db.Parts.Single(p => p.Stem == "gcdevolv.gdf").Weight);
            Assert.True(db.Parts.Single(p => p.Stem == "tfuds.gdf").IsTurret);
        }
    }

    [Fact]
    public void TheyAreOfferedOnlyWithHiddenWeaponsAndCarsAndRefusedWithout()
    {
        // one predicate for every restored weapon: the guns, the Smoke Screen and the Craterizer
        Assert.All(CutWeapons.Builders.Keys, n => Assert.True(HiddenContent.IsRestored(n) && HiddenContent.IsRestored(n[..^4])));
        Assert.False(HiddenContent.IsRestored("gceracer.gdf"));
        foreach (var s in CutWeapons.Guns)
            foreach (bool nitro in new[] { false, true })
            {
                Assert.True(HiddenContent.ShellHides(s.File, nitro, natk: true));
                Assert.False(HiddenContent.Offered(s.File, nitro, true, hidden: false));
                Assert.True(HiddenContent.Offered(s.File, nitro, false, hidden: true));
            }
        foreach (var vfs in Installs())
        {
            var offered = I76.Formats.Shell.CarTable.OfferedStems(vfs.Install);
            string stem = "vppirna";
            Assert.Contains("Hidden Weapons", HiddenContent.Check(vfs, offered, vfs.Install.IsNitro, false, stem, ["gcdevolv.gdf"]));
            Assert.Contains("Hidden Weapons", HiddenContent.Check(vfs, offered, vfs.Install.IsNitro, false, stem, ["gfheavy.gdf", "tfuds.gdf"]));
            Assert.Null(HiddenContent.Check(vfs, offered, vfs.Install.IsNitro, true, stem, ["gcdevolv.gdf", "tfuds.gdf"]));
            // the restrictions name them by their (class, tier) and their group's header covers them
            var none = WeaponRestrictions.Normalize(false, [(2, 9)]);
            Assert.True(none.Restricts(2, 9));
            Assert.True(WeaponRestrictions.Normalize(false, [(5, -1)]).Restricts(5, 104));
        }
    }

    /// <summary><c>--restrict</c> names every restored weapon by its file, next to the groups, the hand-helds and the specials.</summary>
    [Fact]
    public void TheCommandLineNamesThemAll()
    {
        foreach (var vfs in Installs())
        {
            var w = WeaponRestrictions.Parse("gsmoke,gcrater,gcdevolv,tcdevolv.gdf,gfuds,tfuds,m79,jammer", vfs, out var err);
            Assert.True(w is not null, err);
            foreach (var (c, t) in new[] { (6, 1), (6, 7), (2, 9), (2, 109), (5, 4), (5, 104), (1, 3) }) Assert.True(w!.Restricts(c, t), $"{c}:{t}");
            Assert.False(w!.Restricts(6, 6));
            Assert.NotNull(w.RestrictsHand("hm79"));
            Assert.NotEmpty(w.Specials);
            Assert.True(WeaponRestrictions.Parse("droppers,handhelds,6:7,specials", vfs, out _)!.Restricts(6, 7));
        }
    }

    [Fact]
    public void TheChecklistGivesThemAPageOfTheirOwn()
    {
        foreach (var vfs in Installs())
        {
            var main = RestrictionChecklist.FromInstall(vfs, vfs.Install.IsNitro);
            Assert.DoesNotContain(main, r => r.Name is "Devolver" or "Unhappiness DS" or "Smoke Screen" or "Craterizer");
            var more = RestrictionChecklist.RestoredRows(vfs);
            log.WriteLine(string.Join(", ", more.Select(r => $"{r.Column}:{r.Row} {r.Name} {r.Class}/{r.Tier}")));
            Assert.Contains(more, r => (r.Class, r.Tier, r.Column) == (2, 9, 1));
            Assert.Contains(more, r => (r.Class, r.Tier, r.Column) == (2, 109, 2));
            Assert.Contains(more, r => (r.Class, r.Tier) == (5, 4));
            Assert.Contains(more, r => (r.Class, r.Tier) == (5, 104));
            // the droppers down the right half: the Smoke Screen and the Craterizer, each a box of its own under All Droppers
            Assert.Contains(more, r => r is { Class: 6, Tier: -1, Column: 3, Row: 0 });
            Assert.Contains(more, r => r is { Class: 6, Tier: 1, Column: 4, Row: 1 });
            Assert.Contains(more, r => r is { Class: 6, Tier: 7, Column: 4, Row: 2 });
            Assert.Equal(more.Count, more.Select(r => (r.Column, r.Row)).Distinct().Count());
            // the boxes on both pages are one list: a header on the first page ticks the restored ones too
            var list = new RestrictionChecklist([.. main, .. more]);
            list.Toggle(main.FindIndex(r => r.Class == 2 && r.IsHeader));
            Assert.True(list.Checked[main.Count + more.FindIndex(r => r.Tier == 109)]);
            Assert.True(list.Build().Restricts(2, 9));
            // and the MORE page's droppers' header ticks the weapons page's droppers
            list.Toggle(main.Count + more.FindIndex(r => r.Class == 6 && r.IsHeader));
            Assert.True(list.Checked[main.FindIndex(r => r.Class == 6 && !r.IsHeader)]);
            Assert.True(list.Build().Restricts(6, 7));
            // the restored rows keep the base game's page as it was (the Car-E-Racer still on it)
            if (!vfs.Install.IsNitro) Assert.Contains(main, r => r.Class == 6 && r.Tier == 6);
        }
    }

    /// <summary>
    /// The Devolver held: six shots 0.25 s apart, then 3 s for the cylinder, then six more; at 20 and 60 Hz alike (to within a
    /// tick). The plate's count runs 6, 5 … 0 through the burst, 0 while it reloads and 6 again.
    /// </summary>
    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    public void TheDevolverFiresSixThenReloadsTheCylinder(int hz)
    {
        if (Installs().FirstOrDefault() is not { } vfs) return;
        var rate = SimRate.FromLabel(hz);
        var r = Set(vfs, "gcdevolv.gdf", 40);
        var shots = new List<float>();
        var cylinder = new List<int>();
        Assert.Equal(6, Combat.CylinderRounds(r.Weapon));
        for (int i = 0, n = rate.TicksFor(9f); i < n; i++)
        {
            Hold(r, true);
            r.Combat.Events.Clear();
            r.Combat.Frame(rate.TickSeconds);
            float t = (i + 1) * rate.TickSeconds;
            foreach (var _ in r.Combat.Events.OfType<ShotFired>()) shots.Add(t);
            cylinder.Add(Combat.CylinderRounds(r.Weapon));
        }
        log.WriteLine(string.Join(" ", shots.Select(s => s.ToString("0.00"))));
        Assert.True(shots.Count >= 12, $"{shots.Count} shots");
        float tick = rate.TickSeconds;
        for (int k = 1; k < 6; k++) Assert.InRange(shots[k] - shots[k - 1], 0.25f - tick, 0.25f + tick);
        Assert.InRange(shots[6] - shots[5], 3f - tick, 3f + 2 * tick);
        for (int k = 7; k < 12; k++) Assert.InRange(shots[k] - shots[k - 1], 0.25f - tick, 0.25f + tick);
        Assert.Equal(r.Weapon.Def.Ammo - (uint)shots.Count, (uint)r.Weapon.Ammo);
        // the plate's count: down through the burst, empty through the reload, full again
        Assert.Equal([5, 4, 3, 2, 1, 0], cylinder.Distinct().Take(6));
        // let go after the reload: a full cylinder
        for (int i = 0; i < rate.TicksFor(5f); i++) { Hold(r, false); r.Combat.Frame(rate.TickSeconds); }
        Assert.Equal(6, Combat.CylinderRounds(r.Weapon));
    }

    /// <summary>A tap fires the whole cylinder (the burst runs on without the trigger), as a revolver fanned.</summary>
    [Fact]
    public void ATapFiresTheWholeCylinder()
    {
        if (Installs().FirstOrDefault() is not { } vfs) return;
        var r = Set(vfs, "gcdevolv.gdf", 40);
        int shots = 0;
        for (int i = 0; i < 40; i++)
        {
            Hold(r, i == 0);
            r.Combat.Events.Clear();
            r.Combat.Frame(SimRate.R20.TickSeconds);
            shots += r.Combat.Events.OfType<ShotFired>().Count();
        }
        Assert.Equal(6, shots);
    }

    /// <summary>Each of the Devolver's rounds hits as a cannon shell: the ballistic channel, 130 points (Champion).</summary>
    [Fact]
    public void TheDevolversShellsHitLikeCannonShells()
    {
        if (Installs().FirstOrDefault() is not { } vfs) return;
        var r = Set(vfs, "gcdevolv.gdf", 25);
        for (int i = 0; i < 40; i++)
        {
            Hold(r, true);
            r.Combat.Frame(SimRate.R20.TickSeconds);
        }
        var hits = r.Sink.Hits.Where(h => h.Victim == r.Target).ToList();
        Assert.InRange(hits.Count, 4, 6);
        Assert.All(hits, h => Assert.Equal((1, 130), (h.P.Mask, h.P.Ch[0])));
    }

    /// <summary>The Unhappiness Delivery System's stream stops at 12 cross-sections; the Napalm Hose's grows to 19.</summary>
    [Fact]
    public void TheUdsStreamIsShorterThanTheNapalmHoses()
    {
        if (Installs().FirstOrDefault() is not { } vfs) return;
        int Longest(string gdf)
        {
            var r = Set(vfs, gdf, 200);
            int most = 0;
            for (int i = 0; i < 60; i++)
            {
                Hold(r, true);
                r.Combat.Frame(SimRate.R20.TickSeconds);
                most = System.Math.Max(most, r.Combat.Flames.Max(f => f.Count));
            }
            return most;
        }
        Assert.Equal(19, Longest("gfheavy.gdf"));
        Assert.Equal(Combat.UdsLinks, Longest("gfuds.gdf"));
    }

    /// <summary>
    /// A touch sets the car burning: after the stream lets go it takes fire damage for 4 s at twice the weapon's damage a
    /// second (400 points at Champion), the same at 20 and 60 Hz; a second touch starts the time again, it does not stack.
    /// </summary>
    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    public void ATouchKeepsTheCarBurning(int hz)
    {
        if (Installs().FirstOrDefault() is not { } vfs) return;
        var rate = SimRate.FromLabel(hz);
        var r = Set(vfs, "gfuds.gdf", 7);
        int held = 0;
        while (r.Combat.BurnOf(r.Target) is null && held < 200)
        {
            Hold(r, true);
            r.Combat.Frame(rate.TickSeconds);
            held++;
        }
        Assert.NotNull(r.Combat.BurnOf(r.Target));
        // let go: the stream dies within a few ticks; then only the burn hurts
        for (int i = 0; i < 20 && r.Combat.Flames.Count > 0; i++) { Hold(r, false); r.Combat.Frame(rate.TickSeconds); }
        Assert.Empty(r.Combat.Flames);
        var burn = r.Combat.BurnOf(r.Target)!;
        float left = burn.Left;
        r.Sink.Hits.Clear();
        float t = 0;
        while (r.Combat.BurnOf(r.Target) is not null) { Hold(r, false); r.Combat.Frame(rate.TickSeconds); t += rate.TickSeconds; Assert.True(t < 5f); }
        var fire = r.Sink.Hits.Where(h => h.Victim == r.Target).ToList();
        Assert.All(fire, h => Assert.Equal((ushort)4, h.P.Mask));
        int total = fire.Sum(h => h.P.Ch[2]);
        log.WriteLine($"R{hz}: burning {left:0.000} s more after the stream, {total} points in {fire.Count} packets over {t:0.00} s");
        Assert.InRange(t, left - rate.TickSeconds, left + rate.TickSeconds);
        Assert.InRange(total, (int)(left * 100) - 2, (int)(left * 100) + 1);

        // a second car's stream on a burning car: one burn, its time back to 4 s
        r.Combat.Ignite(r.Target, r.Shooter, 50, r.Target.Pos.ToVector3());
        r.Combat.Frame(rate.TickSeconds);
        r.Combat.Ignite(r.Target, r.Shooter, 50, r.Target.Pos.ToVector3());
        Assert.Single(r.Combat.Burns);
        Assert.Equal(Combat.BurnSeconds, r.Combat.Burns[0].Left);
        Assert.Equal(100f, r.Combat.Burns[0].Rate);
    }

    /// <summary>The stream lays burning puddles under its end (fire drops with the weapon's ordnance); a car in one catches fire.</summary>
    [Fact]
    public void TheStreamLaysPuddlesThatSetCarsBurning()
    {
        if (Installs().FirstOrDefault() is not { } vfs) return;
        var r = Set(vfs, "gfuds.gdf", 300);
        for (int i = 0; i < 40; i++) { Hold(r, true); r.Combat.Frame(SimRate.R20.TickSeconds); }
        var puddles = r.Combat.Rounds.Where(x => x.Kind == 0x11).ToList();
        Assert.InRange(puddles.Count, 3, 6);
        Assert.All(puddles, p => Assert.True(CutWeapons.IsUds(p.Def) && p.Life <= Combat.PuddleLife && p.Pos.Y < 0.01f));
        // the Napalm Hose lays none
        var hose = Set(vfs, "gfheavy.gdf", 300);
        for (int i = 0; i < 40; i++) { Hold(hose, true); hose.Combat.Frame(SimRate.R20.TickSeconds); }
        Assert.DoesNotContain(hose.Combat.Rounds, x => x.Kind == 0x11);
        // a car parked on the newest puddle burns once the shooter's 2 s are over
        var p = puddles[^1];
        r.Target.Pos = new Double3(p.Pos.X, 0, p.Pos.Z);
        for (int i = 0; i < 20 && r.Combat.BurnOf(r.Target) is null; i++) { Hold(r, false); r.Combat.Frame(SimRate.R20.TickSeconds); }
        Assert.NotNull(r.Combat.BurnOf(r.Target));
        // puddles burn out in 3 s
        for (int i = 0; i < SimRate.R20.TicksFor(3.2f); i++) { Hold(r, false); r.Combat.Frame(SimRate.R20.TickSeconds); }
        Assert.DoesNotContain(r.Combat.Rounds, x => x.Kind == 0x11);
    }

    private static readonly VehicleBuild Build = new([120, 80, 80, 60], [60, 40, 40, 30], [80, 80, 80], 300, 150, 200, 1f, [1, 2]);

    private static Vehicle Car(double x, double z, bool player, CrtRand rand)
    {
        var v = new Vehicle { Pos = new Double3(x, 0.5, z), Build = Build };
        (v.FrontRight.Offset, v.FrontLeft.Offset, v.RearRight.Offset, v.RearLeft.Offset) =
            (new(0.7f, 0.35f, 1.3f), new(-0.7f, 0.35f, 1.3f), new(0.7f, 0.35f, -1.3f), new(-0.7f, 0.35f, -1.3f));
        foreach (var w in v.Wheels) { w.InitSuspension(); w.Grip = 1; w.Rolling = 1; }
        v.Health = VehicleDamage.Create(v, Build, player, rand);
        return v;
    }

    private static SimSession World(uint seed)
    {
        var rand = new CrtRand(seed);
        var world = new SimWorld(new Flat(), rand);
        world.Vehicles.AddRange([Car(0, 0, true, rand), Car(6, 30, false, rand)]);
        world.Player = world.Vehicles[0];
        var combat = new Combat(world, _ => null);
        _ = new DamageModel(world, combat);
        var s = new SimSession(world, combat, null, SessionOptions.SinglePlayer);
        s.AddDriver(world.Player);
        return s;
    }

    /// <summary>A burning car is in the savestate: restored mid-burn, it burns on to the same end, tick for tick.</summary>
    [Fact]
    public void ABurnIsSavedAndRestored()
    {
        var a = World(1);
        a.Tick([SnapshotRig.Input(a.Ticks, 0)]);
        a.Combat!.Ignite(a.World.Vehicles[1], a.World.Vehicles[0], 50, a.World.Vehicles[1].Pos.ToVector3() + new Vector3(0, 1, 0));
        for (int i = 0; i < 17; i++) a.Tick([SnapshotRig.Input(a.Ticks, 0)]);
        Assert.Single(a.Combat.Burns);
        var snap = a.Snapshot();
        var b = World(99);
        b.Restore(snap);
        Assert.Null(StateDump.FirstDifference(StateDump.Of(a), StateDump.Of(b)));
        Assert.Equal((a.Combat.Burns[0].Left, a.Combat.Burns[0].Owed, a.Combat.Burns[0].At), (b.Combat!.Burns[0].Left, b.Combat.Burns[0].Owed, b.Combat.Burns[0].At));
        Assert.Equal(snap, b.Snapshot());
        for (int i = 0; i < 100; i++) { a.Tick([SnapshotRig.Input(a.Ticks, 0)]); b.Tick([SnapshotRig.Input(b.Ticks, 0)]); }
        Assert.Empty(a.Combat.Burns);
        Assert.Null(StateDump.FirstDifference(StateDump.Of(a), StateDump.Of(b)));
        Assert.Equal(a.StateHash(), b.StateHash());
    }
}
