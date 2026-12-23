using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Bwd2;
using I76.Formats.Festive;
using I76.Formats.Geo;
using I76.Formats.Vfs;
using I76.Sim.Math;
using I76.Sim.Rng;
using I76.Sim.Terrain;
using I76.Sim.Trip;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>The Christmas extras (docs/hidden-content.md §7): when they are out, what the made files hold, that nothing shows without the unlock, and what the weapons do.</summary>
public class ChristmasTests
{
    private const float Dt = 102f / 2048f;
    private static string? Dir(string v) => Environment.GetEnvironmentVariable(v) is { Length: > 0 } d && Directory.Exists(d) ? d : null;
    private static IEnumerable<AssetVfs> Installs() => new[] { "I76_INSTALL", "I76_NITRO_INSTALL" }.Select(Dir).OfType<string>().Select(d => new AssetVfs(new GameInstall(d)));

    private sealed class Flat : IGround
    {
        public (float Height, Vector3 Normal) Query(double x, double y, double z) => (0, Vector3.UnitY);
        public int SurfaceId(double x, double z) => 0;
        public Surface Surface(int id) => new(2f, 0.03f, 0, 0, 0);
    }

    [Theory]
    [InlineData("2026-12-19", false)]
    [InlineData("2026-12-20", true)]
    [InlineData("2026-12-31", true)]
    [InlineData("2027-01-06", true)]
    [InlineData("2027-01-07", false)]
    [InlineData("2027-07-04", false)]
    public void TheyComeOutByTheDateByThePasswordAndByForce(string day, bool season)
    {
        var d = DateTime.Parse(day, System.Globalization.CultureInfo.InvariantCulture).AddHours(23);
        Assert.Equal(season, Christmas.InSeason(d));
        Assert.Equal(season, Christmas.Unlocked(null, typed: false, d));
        Assert.True(Christmas.Unlocked(null, typed: true, d));
        Assert.True(Christmas.Unlocked(Christmas.ForcedBy("1"), typed: false, d));
        Assert.False(Christmas.Unlocked(Christmas.ForcedBy("0"), typed: true, d));
        Assert.Null(Christmas.ForcedBy(""));
    }

    [Fact]
    public void EveryFileIsMadeOnBothInstallsAndNoneTakesAStockName()
    {
        foreach (var vfs in Installs())
            foreach (var name in Christmas.Builders.Keys)
            {
                Assert.True(vfs.TryRead(name) is { Length: > 0 }, name);
                Assert.IsType<AssetSource.Memory>(vfs.Locate(name));
                if (name.EndsWith(".geo"))
                {
                    var g = GeoMesh.Parse(vfs.Read(name));
                    Assert.Equal(vfs.Read(name).Length, g.Consumed);
                    Assert.All(g.Vertices, v => Assert.True(float.IsFinite(v.X + v.Y + v.Z)));
                    // each face's plane and corners look into the solid, as every shipped mesh's do
                    foreach (var f in g.Faces)
                    {
                        var n = new Vector3(f.Plane.X, f.Plane.Y, f.Plane.Z);
                        var a = g.Vertices[f.Vertices[0].Index];
                        var area = Vector3.Zero;
                        for (int i = 1; i + 1 < f.Vertices.Length; i++) area += Vector3.Cross(g.Vertices[f.Vertices[i].Index] - a, g.Vertices[f.Vertices[i + 1].Index] - a);
                        Assert.InRange(n.Length(), 0.999f, 1.001f);
                        Assert.True(Vector3.Dot(area, n) > 0, $"{name}: a face wound the wrong way");
                    }
                    // few enough colours for a mesh (each is a surface of its own)
                    Assert.InRange(g.Faces.Select(f => (f.R, f.G, f.B)).Distinct().Count(), 1, 90);
                }
            }
    }

    [Fact]
    public void WithoutTheUnlockNoListShowsThem()
    {
        foreach (var vfs in Installs())
        {
            bool nitro = vfs.Install.IsNitro;
            var db = PartsDatabase.Build(vfs);
            foreach (var hidden in new[] { false, true })
            {
                Assert.DoesNotContain(ChassisRules.Catalogue(db, 7, nitro, hidden, "natk"), n => Christmas.IsWeapon(n.Part.Stem));
                Assert.DoesNotContain(ChassisRules.Catalogue(db, 8, nitro, hidden, "natk"), n => Christmas.IsWeapon(n.Part.Stem));
            }
            Assert.Equal(["gsnowbal.gdf", "tsnowbal.gdf"], ChassisRules.Catalogue(db, 7, nitro, false, "", christmas: true).Select(n => n.Part.Stem).Where(Christmas.IsWeapon).Order());
            Assert.Contains(ChassisRules.Catalogue(db, 8, nitro, false, "", christmas: true), n => n.Part.Stem == Christmas.PresentDropper);
            // Hidden Weapons & Cars and the restrictions' lists know nothing of them
            Assert.DoesNotContain(Christmas.SleighStem, HiddenContent.HiddenModels(vfs, new HashSet<string>()));
            Assert.DoesNotContain(vfs.Names, n => n.StartsWith(Christmas.SleighStem, StringComparison.OrdinalIgnoreCase) || n.EndsWith(".geo", StringComparison.OrdinalIgnoreCase) && n.StartsWith("JY", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(RestrictionChecklist.RestoredRows(vfs), r => r.Name.Contains("Snowball") || r.Name.Contains("Present"));
            // no other weapon shares their class and tier
            var keys = vfs.Names.Where(n => n.EndsWith(".gdf", StringComparison.OrdinalIgnoreCase)).GroupBy(n => WeaponRestrictions.KeyOf(vfs, n)).Where(g => g.Any(Christmas.IsWeapon));
            Assert.All(keys, g => Assert.Single(g));
        }
    }

    [Fact]
    public void TheGameRefusesThemWhileTheyArePutAway()
    {
        foreach (var vfs in Installs())
        {
            bool nitro = vfs.Install.IsNitro;
            var offered = new HashSet<string>(["vppirna"], StringComparer.OrdinalIgnoreCase);
            foreach (bool hidden in new[] { false, true })
            {
                Assert.Contains("Christmas extra", HiddenContent.Check(vfs, offered, nitro, hidden, "vsleigh", []));
                Assert.Contains("the Present Dropper is a Christmas extra", HiddenContent.Check(vfs, offered, nitro, hidden, "vppirna", ["gpresent.gdf"]));
                Assert.Null(HiddenContent.Check(vfs, offered, nitro, hidden, "vsleigh", ["gpresent.gdf", "tsnowbal.gdf"], christmas: true));
                Assert.Null(HiddenContent.Check(vfs, offered, nitro, hidden, "vppirna", ["gsnowbal.gdf"], christmas: true));
            }
            // they let nothing else in
            Assert.Contains("Hidden Weapons", HiddenContent.Check(vfs, offered, nitro, false, "vppirna", ["gchades.gdf"], christmas: true));
        }
    }

    [Fact]
    public void TheSleighIsTheStagUnderItsBody()
    {
        foreach (var vfs in Installs())
        {
            Assert.Equal(Christmas.Variants.Length, HiddenContent.StockVariants(vfs, Christmas.SleighStem));
            Assert.Equal("Santa's Sleigh", HiddenContent.ModelName(vfs, Christmas.SleighStem));
            var v = VehicleFactory.Create(vfs, "vsleigh1.vcf");
            var stag = VehicleFactory.Create(vfs, "vdstag1.vcf");
            Assert.Equal(5, v.Armory!.Weapons.Count);
            Assert.Equal(stag.P.Mass - stag.Armory!.WeaponMass, v.P.Mass - v.Armory.WeaponMass, 1);
            Assert.Equal((stag.P.Wheelbase, stag.P.Track, stag.P.Drag, stag.P.ChassisGrip, stag.P.RideOffset), (v.P.Wheelbase, v.P.Track, v.P.Drag, v.P.ChassisGrip, v.P.RideOffset));
            Assert.Equal((stag.BoxX[0], stag.BoxX[3], stag.BoxY[3], stag.BoxZ[0], stag.BoxZ[3]), (v.BoxX[0], v.BoxX[3], v.BoxY[3], v.BoxZ[0], v.BoxZ[3]));
            Assert.True(v.BoxZ[0] < v.BoxZ[1] && v.BoxZ[1] < v.BoxZ[2] && v.BoxZ[2] < v.BoxZ[3]);
            Assert.Equal(Christmas.SleighBells, VehicleFactory.HornSound(vfs, v));
            Assert.NotNull(I76.Formats.Audio.SoundFiles.Read(vfs, Christmas.SleighBells));
            // what is seen is what is hit: the sleigh and its team fill the box, the load and antlers a little over it
            var m = new ModelAssembler(vfs).Assemble("vsleigh1.vcf")!;
            Assert.Empty(m.MissingGeo);
            Assert.True(m.Runners);
            Assert.Empty(m.WheelGeos);
            var pts = m.Parts.Where(p => !m.GizmoOf.ContainsKey(p)).SelectMany(p => p.Mesh.Vertices.Select(p.ToModel.Apply)).ToList();
            Assert.InRange(pts.Max(p => p.Z), v.BoxZ[3] - 0.15f, v.BoxZ[3] + 0.1f);
            Assert.InRange(pts.Min(p => p.Z), v.BoxZ[0] - 0.1f, v.BoxZ[0] + 0.1f);
            Assert.InRange(pts.Max(p => MathF.Abs(p.X)), v.BoxX[3] - 0.1f, v.BoxX[3] + 0.1f);
            Assert.InRange(pts.Max(p => p.Y), v.BoxY[3], v.BoxY[3] + 0.35f);
        }
    }

    /// <summary>A wreck has neither driver, load nor team, in either look; the cockpit draws no part of the Stag's body.</summary>
    [Fact]
    public void TheWreckAndTheDriversSeat()
    {
        foreach (var vfs in Installs())
        {
            var burnt = new ModelAssembler(vfs) { Wrecked = true }.Assemble("vsleigh2.vcf")!;
            Assert.Equal(["JY14BDYM"], burnt.Parts.Where(p => !burnt.GizmoOf.ContainsKey(p)).Select(p => p.NodeName).Where(n => !n.EndsWith("LGT")));
            var shape = new ModelAssembler(vfs) { Wrecked = true, WreckShape = true }.Assemble("vsleigh2.vcf")!;
            Assert.Equal(["JY13BDYB", "JY13BDYF", "JY13BDYM"], shape.Parts.Where(p => !shape.GizmoOf.ContainsKey(p)).Select(p => p.NodeName).Where(n => !n.EndsWith("LGT")).Order());
            var inside = new ModelAssembler(vfs) { Detail = '5' }.Assemble("vsleigh1.vcf")!;
            Assert.Empty(inside.MissingGeo);
            Assert.Contains(inside.Parts, p => p.NodeName == "JY51BDYM");
            Assert.Contains(inside.Parts, p => p.NodeName == "DS51DASH");
            Assert.DoesNotContain(inside.Parts, p => p.NodeName.StartsWith("DS51BDY"));
            var car = VehicleFactory.Create(vfs, "vsleigh1.vcf");
            VehicleFactory.AddDriverHandguns(vfs, "vsleigh1.vcf", car);
            Assert.All(car.Armory!.Handguns, Assert.NotNull);
        }
    }

    private sealed class Sink : IDamageSink
    {
        public readonly List<(object Victim, DamagePacket P)> Hits = [];
        public void Apply(object victim, DamagePacket p, Vector3 hitLocal) => Hits.Add((victim, p));
    }

    private static (SimWorld World, Combat Combat, Sink Sink) Arena(AssetVfs vfs)
    {
        var world = new SimWorld(new Flat(), new CrtRand(1));
        var sink = new Sink();
        var templates = new EffectTemplates(vfs.TryRead);
        return (world, new Combat(world, n => templates[n]) { Damage = sink }, sink);
    }

    /// <summary>A snowball knocks a car a little and takes its grip for a moment; it falls as it flies, and makes no blast.</summary>
    [Fact]
    public void ASnowballFliesInAnArcAndTheCarItHitsSlides()
    {
        foreach (var vfs in Installs())
        {
            var (world, combat, sink) = Arena(vfs);
            var sleigh = VehicleFactory.Create(vfs, "vsleigh2.vcf");
            var target = VehicleFactory.Create(vfs, "vppirna1.vcf");
            target.Pos = new Double3(-0.7, 0, 30);
            target.Rot = Rows.AboutY(MathF.PI / 2);
            world.Vehicles.Add(sleigh); world.Vehicles.Add(target);
            world.Player = sleigh;
            int gun = sleigh.Armory!.Weapons.FindIndex(w => Christmas.IsSnowball(w.Def));
            Assert.True(gun >= 0);
            var fired = new bool[5];
            fired[gun] = true;
            float first = -1, last = 0;
            for (int i = 0; i < 60 && !sink.Hits.Any(h => h.Victim == target); i++)
            {
                sleigh.Armory.PlayerTriggers(false, [.. fired]);
                combat.Frame(Dt);
                foreach (var r in combat.Rounds.Take(1)) { if (first < 0) first = r.Pos.Y; last = r.Pos.Y; }
            }
            // a second's half of falling freely: over a metre by there
            Assert.InRange(first - last, 0.6f, 1.5f);
            var hit = sink.Hits.First(h => h.Victim == target);
            Assert.Equal((ushort)1, hit.P.Mask);
            Assert.InRange(hit.P.Ch[0], 1, (int)Christmas.SnowDamage);
            Assert.All(sink.Hits, h => Assert.NotEqual(I76.Sim.Damage.DamageKind.Explosion, h.P.Kind));
            Assert.Equal(Combat.SnowSlip, target.Timer, 3);
            Assert.True((target.Flags & VehicleFlags.NoGripOnLowSurface) != 0);
            Assert.Equal(0f, sleigh.Timer);
        }
    }

    /// <summary>A present lies where it is dropped and goes off as a landmine does: its damage, its splash, the car thrown up.</summary>
    [Fact]
    public void APresentIsALandmineInWrappingPaper()
    {
        foreach (var vfs in Installs())
        {
            GizmoDef Def(string f) => GizmoDef.Read(f, vfs.Read(f))!;
            var (gift, mine) = (Def("gpresent.gdf"), Def("glandmin.gdf"));
            Assert.Equal((mine.Kind, mine.Damage, mine.Ammo, mine.Rate, mine.Mass, mine.HitPoints, mine.Life), (gift.Kind, gift.Damage, gift.Ammo, gift.Rate, gift.Mass, gift.HitPoints, gift.Life));
            var (blast, minefx) = (EffectDef.Read("a", vfs.Read(gift.Ordnance!.ImpactXdf[1]))!, EffectDef.Read("b", vfs.Read(mine.Ordnance!.ImpactXdf[1]))!);
            Assert.Equal((minefx.SplashDamage, minefx.SplashRadius), (blast.SplashDamage, blast.SplashRadius));

            var (world, combat, sink) = Arena(vfs);
            var sleigh = VehicleFactory.Create(vfs, "vsleigh1.vcf");
            var other = VehicleFactory.Create(vfs, "vppirna1.vcf");
            other.Pos = new Double3(60, 0, 0);
            world.Vehicles.Add(sleigh); world.Vehicles.Add(other);
            world.Player = sleigh;
            int k = sleigh.Armory!.Weapons.FindIndex(w => Christmas.IsPresent(w.Def));
            var drop = new bool[5];
            drop[k] = true;
            sleigh.Armory.PlayerTriggers(false, drop);
            combat.Frame(Dt);
            for (int i = 0; i < 60; i++) { sleigh.Armory.PlayerTriggers(false, new bool[5]); combat.Frame(Dt); }
            var r = Assert.Single(combat.Rounds);
            Assert.True(r.Settled);
            Assert.InRange(r.Pos.Z, -5f, -1.5f);
            Assert.Empty(sink.Hits);
            other.Pos = new Double3(r.Pos.X, 0, r.Pos.Z);
            combat.Events.Clear();
            combat.Frame(Dt);
            Assert.Empty(combat.Rounds);
            Assert.Contains(sink.Hits, h => h.Victim == other && h.P.Ch[1] > 0);
            Assert.True(other.Vel.Y > 0);
            Assert.Contains(combat.Events, e => e is Impact { Effect: Christmas.GiftBurst });
        }
    }
}
