using System.Numerics;
using I76.Editor.Objects;
using I76.Editor.Roads;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Mission.Edit;
using Xunit;

namespace I76.Editor.Tests;

/// <summary>
/// A placed vehicle's team (the flags' bits 16-18) and class: what the inspector writes, what the loader makes of a .vcf placed
/// with a scenery class id (nothing), and what the map check says of it.
/// </summary>
public class PlacedVehicleTests
{
    // the loader's open: the class id picks the extension (the other kind only when that is all there is)
    private static string? Resolve(string name, uint cls) => name switch
    {
        "vcpolic1" => "vcpolic1.vcf",
        "bczlite3" => "bczlite3.sdf",
        _ => null,
    };

    private static ObjectLayer Layer(params MapObject[] objects)
    {
        var project = MapProject.CreateBlank("veh", "Vehicles", ".cbt", 2, 2, 100);
        project.Mission.Objects.Add(MapObject.Spawn(new Vector3(500, 100, 500)));
        foreach (var o in objects) project.Mission.Objects.Add(o);
        return new ObjectLayer(project.Mission, Resolve, new RoadStore([])) { Ground = (_, _) => 100 };
    }

    [Fact]
    public void TheTeamIsTheFlagsBits16To18AndTheOtherBitsStay()
    {
        var o = MapObject.Create("vcpolic1", 1, default, 0, 0x20000);
        Assert.Equal(2, o.Team);
        o.ObjectFlags |= 0x10 | 0x1000000;
        o.Team = 5;
        Assert.Equal(0x1050010u, o.ObjectFlags);
        o.Team = 0;
        Assert.Equal(0x1000010u, o.ObjectFlags);
        Assert.Throws<ArgumentOutOfRangeException>(() => o.Team = 8);
        // the loader's view and the game's: the entity's team is (flags >> 16) & 7
        o.Team = 3;
        Assert.Equal(3u, (ObjectLayer.ToPlaced(o).ObjectFlags >> 16) & 7);
    }

    [Fact]
    public void ATeamSetInTheEditorIsWrittenToTheFileAndReadBack()
    {
        var project = MapProject.CreateBlank("vteam", "Team", ".cbt", 2, 2, 100);
        project.Mission.Objects.Add(MapObject.Spawn(new Vector3(500, 100, 500)));
        project.Mission.Objects.Add(MapObject.Create("vcpolic1", 1, new Vector3(600, 100, 600)));
        var layer = new ObjectLayer(project.Mission, Resolve, new RoadStore([])) { Ground = (_, _) => 100 };
        var car = layer.Items.Single(i => i.Name == "vcpolic1");
        var before = (byte[])car.Data.Payload.Clone();
        var scratch = car.Data.Clone();
        scratch.Team = 1;
        layer.SetData(car, scratch.Payload);
        var undo = new UndoStack(new TerrainDocument(project.Terrain, "vteam"));
        undo.Push(new ObjectCommands.Edit(layer, car, before, (byte[])scratch.Payload.Clone(), "Vehicle team"));
        Assert.Equal(0x10000u, car.Placement.Object.ObjectFlags);
        layer.ApplyTo(project.Mission);
        var back = MapDocument.Parse(project.Mission.ToBytes());
        Assert.Equal(1, back.Objects.Single(o => o.Name == "vcpolic1").Team);
        undo.Undo();
        Assert.Equal(0, car.Data.Team);
    }

    [Fact]
    public void AVehiclePlacedWithASceneryClassIsNotMadeAndTheMapCheckSaysSo()
    {
        var layer = Layer(
            MapObject.Create("vcpolic1", 4, new Vector3(600, 100, 600)),    // a police car as a sign (DIVER's BeAsT map)
            MapObject.Create("vcpolic1", 4, new Vector3(650, 100, 600)),
            MapObject.Create("vcpolic1", 1, new Vector3(700, 100, 600), 0, 0x20000),
            MapObject.Create("bczlite3", 1, new Vector3(800, 100, 600)),     // a street light as a car (p15Rangr.rac)
            MapObject.Create("bczlite3", 0xd, new Vector3(850, 100, 600)));
        var refused = layer.Items.Where(i => i.Placement.Refused).Select(i => (i.Name, i.Data.ObjectType)).ToList();
        Assert.Equal([("vcpolic1", 4u), ("vcpolic1", 4u), ("bczlite3", 1u), ("bczlite3", 0xdu)], refused);
        var issues = MapChecks.NotMade(layer.Items.Select(i => i.Placement));
        Assert.Equal(3, issues.Count);
        Assert.All(issues, i => Assert.Equal(Severity.Warning, i.Severity));
        Assert.Contains("VCPOLIC1 (2 placed) is a vehicle placed with a scenery class id (4)", issues[0].Message);
        Assert.Contains("BCZLITE3 is scenery placed with a vehicle's class id (1)", issues[1].Message);
        Assert.Contains("class id d", issues[2].Message);

        // given a vehicle's type in the inspector, it is made
        var sign = layer.Items.First(i => i.Name == "vcpolic1" && i.Data.ObjectType == 4);
        var fixedUp = sign.Data.Clone();
        fixedUp.ObjectType = 1;
        layer.SetData(sign, fixedUp.Payload);
        Assert.False(sign.Placement.Refused);
        Assert.Equal("vcpolic1.vcf", sign.Placement.Definition);
    }

    [Fact]
    public void FitsClassFollowsTheLoadersExtension()
    {
        foreach (uint c in new uint[] { 1, 8, 9 })
        {
            Assert.True(Placement.FitsClass(c, "vcpolic1.vcf"));
            Assert.False(Placement.FitsClass(c, "bczlite3.sdf"));
        }
        foreach (uint c in new uint[] { 2, 3, 4, 7, 0xa, 0xb, 0xc, 0x50, 0x52, 0x53 })
        {
            Assert.True(Placement.FitsClass(c, "bczlite3.SDF"));
            Assert.False(Placement.FitsClass(c, "vcpolic1.vcf"));
        }
    }
}

/// <summary>A copy saved under a new file name gets a listed name the arena lists do not show yet (DIVER: two maps of one name).</summary>
public class ListedNameTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "i26-listed-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void ADistinctNameAddsEditedOrANumberWithinFifteenCharacters()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BeAsT", "Hope Springs", "Arena", "Arena (edited)" };
        Assert.Equal("Free Name", MapSaver.DistinctDisplayName("Free Name", taken));
        Assert.Equal("BeAsT (edited)", MapSaver.DistinctDisplayName("BeAsT", taken));
        Assert.Equal("beast (edited)", MapSaver.DistinctDisplayName("beast", taken));       // the lists compare without case
        Assert.Equal("Hope Springs 2", MapSaver.DistinctDisplayName("Hope Springs", taken)); // " (edited)" does not fit
        Assert.Equal("Arena 2", MapSaver.DistinctDisplayName("Arena", taken));
        taken.Add("Hope Springs 2");
        Assert.Equal("Hope Springs 3", MapSaver.DistinctDisplayName("Hope Springs", taken));
        taken.Add("Vigilantes' Par");
        var cut = MapSaver.DistinctDisplayName("Vigilantes' Paradise", taken);
        Assert.Equal("Vigilantes' P 2", cut);
        Assert.True(MapSaver.ValidDisplayName(cut));
    }

    private string Install(out string miss16, out string addon)
    {
        miss16 = Path.Combine(_root, "miss16");
        addon = Path.Combine(_root, "addon");
        Directory.CreateDirectory(miss16);
        Directory.CreateDirectory(addon);
        File.WriteAllBytes(Path.Combine(_root, "nitro.zfs"), []);   // a scratch folder the install reader takes for Nitro's
        return _root;
    }

    [Fact]
    public void ACopySavedWithoutAListedNameGetsOneOfItsOwnAndTheListsShowBoth()
    {
        var install = new I76.Formats.Vfs.GameInstall(Install(out var miss16, out var addon));
        var (_, files) = NewMap.CreateFlat(addon, "beast", "BeAsT", 2, 10, nitro: true);
        string source = files.First(f => f.EndsWith(".cbt"));
        var doc = new TerrainDocument(MapProject.Load(source).Terrain, "beast", "BeAsT", source, addon, install);
        Assert.Contains("BeAsT", MapSaver.ListedNames(install));
        Assert.Contains("The Crater", MapSaver.ListedNames(install));               // base I76's table
        Assert.DoesNotContain("BeAsT", MapSaver.ListedNames(install, except: source));
        doc.Save("beast2", null);
        Assert.Equal("BeAsT (edited)", MapProject.Load(Path.Combine(addon, "beast2.cbt")).Mission.ArenaName);
        Assert.Equal("BeAsT (edited)", doc.Name);
        // a second copy of the original: the next free name
        var doc2 = new TerrainDocument(MapProject.Load(source).Terrain, "beast", "BeAsT", source, addon, install);
        doc2.Save("beast3", null);
        Assert.Equal("BeAsT 2", MapProject.Load(Path.Combine(addon, "beast3.cbt")).Mission.ArenaName);
        var listed = install.ListMissions(".cbt").Select(f => WorldSettings.ArenaName(new MissionFile(f))!.Trim()).ToList();
        Assert.Equal(listed.Count, listed.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ANameGivenAtSaveTimeIsKept()
    {
        var install = new I76.Formats.Vfs.GameInstall(Install(out _, out var addon));
        var (_, files) = NewMap.CreateFlat(addon, "beast", "BeAsT", 2, 10, nitro: true);
        string source = files.First(f => f.EndsWith(".cbt"));
        var doc = new TerrainDocument(MapProject.Load(source).Terrain, "beast", "BeAsT", source, addon, install);
        doc.Save("mine", "My Beast");
        Assert.Equal("My Beast", MapProject.Load(Path.Combine(addon, "mine.cbt")).Mission.ArenaName);
    }
}
