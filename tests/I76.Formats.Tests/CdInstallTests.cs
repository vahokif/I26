using System.Text;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using Xunit;

namespace I76.Formats.Tests;

/// <summary>
/// An install copied from the 1997 CDs: one mission directory, missions\ (no miss16 or miss8), the movies in cutscene\
/// (no smk\), and VDFC and GDFC structs that end before the fields the 1998 build added. The folders hold empty files and
/// the records are made here: no game data.
/// </summary>
public class CdInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "i26-cd-" + Guid.NewGuid().ToString("N"));

    public CdInstallTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private GameInstall Install(string name, params string[] files)
    {
        var dir = Path.Combine(_root, name);
        foreach (var f in files.Prepend("I76.ZFS"))
        {
            var p = Path.Combine(dir, f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, []);
        }
        return new GameInstall(dir);
    }

    private static string? Name(string? path) => Path.GetFileName(path);

    [Fact]
    public void TheCdsFoldersAreRead()
    {
        var cd = Install("cd", "MISSIONS/T01.MSN", "MISSIONS/T01.TER", "CUTSCENE/INTROF01.SMK");
        Assert.Equal("MISSIONS", Name(cd.MissionDir));
        Assert.Equal("MISSIONS", Name(cd.Mission8Dir));
        Assert.Equal("CUTSCENE", Name(cd.MovieDir));
        Assert.Equal("T01.MSN", Name(cd.FindMission("t01")));
        Assert.Equal("T01.MSN", Name(cd.FindMission("t01.msn")));
        Assert.Equal("T01.TER", Name(cd.FindTerrain("t01.ter")));
        Assert.Equal(["T01.MSN"], cd.ListMissions(".msn").Select(Name));
        Assert.Null(cd.FindMission("t02"));
    }

    [Fact]
    public void The1998FoldersComeFirst()
    {
        var both = Install("both", "miss16/t01.msn", "miss8/t01.msn", "missions/t01.msn", "smk/introf01.smk", "cutscene/introf01.smk");
        Assert.Equal("miss16", Name(both.MissionDir));
        Assert.Equal("miss8", Name(both.Mission8Dir));
        Assert.Equal("smk", Name(both.MovieDir));
        Assert.Equal("miss16", Name(Path.GetDirectoryName(both.FindMission("t01"))));

        // the Nitro Pack ships miss16 alone: a stray missions folder is not its 8-bit copy
        var sixteen = Install("sixteen", "miss16/t01.msn", "missions/t01.msn");
        Assert.Null(sixteen.Mission8Dir);

        var none = Install("none");
        Assert.Null(none.MissionDir);
        Assert.Null(none.Mission8Dir);
        Assert.Null(none.MovieDir);
        Assert.Null(none.FindMission("t01"));
    }

    private static byte[] Chunk(string tag, byte[] payload) =>
        [.. Encoding.Latin1.GetBytes(tag), .. BitConverter.GetBytes((uint)(payload.Length + Bwd2File.HeaderSize)), .. payload];

    /// <summary>A .gdf with a GDFC of that size: a name, class 2, a fire sound, and (where the struct reaches them) sound mode 1 and the plates.</summary>
    private static byte[] Gdf(int size)
    {
        var p = new byte[size];
        void Text(int at, string s) { if (at + s.Length <= size) Encoding.Latin1.GetBytes(s).CopyTo(p, at); }
        Text(0, "Test Gun");
        p[0x10] = 2;
        Text(0x73, "bang.wav");
        if (size >= 0x84) p[0x80] = 1;
        Text(0x84, "plate_on");
        Text(0x94, "plate_off");
        return [.. Chunk("BWD2", []), .. Chunk("GDFC", p), .. Chunk("EXIT", [])];
    }

    [Fact]
    public void A1997GdfcEndsBeforeTheSoundModeAndThePlates()
    {
        var old = GizmoDef.Read("test.gdf", Gdf(Bwd2File.TypeChunkSize1997["GDFC"]))!;
        Assert.Equal("Test Gun", old.Name);
        Assert.Equal(2u, old.Class);
        Assert.Equal("bang.wav", old.FireSound);
        Assert.Equal(0u, old.SoundMode);   // not the next chunk's tag
        Assert.Equal("", old.PlateOn);
        Assert.Equal("", old.PlateOff);

        var gog = GizmoDef.Read("test.gdf", Gdf(Bwd2File.TypeChunkSize["GDFC"]))!;
        Assert.Equal("bang.wav", gog.FireSound);
        Assert.Equal(1u, gog.SoundMode);
        Assert.Equal("plate_on", gog.PlateOn);
        Assert.Equal("plate_off", gog.PlateOff);
    }

    [Theory]
    [InlineData("GDFC", 164, true)]
    [InlineData("GDFC", 128, true)]
    [InlineData("GDFC", 132, false)]
    [InlineData("VDFC", 77, true)]
    [InlineData("VDFC", 64, true)]
    [InlineData("VDFC", 65, false)]
    [InlineData("WDFC", 66, true)]
    [InlineData("WDFC", 64, false)]    // only the two structs the 1998 build grew have a 1997 size
    [InlineData("GPOF", 192, true)]    // not a type chunk
    public void TypeChunkSizesOfBothBuilds(string tag, int payload, bool ok) =>
        Assert.Equal(ok, Bwd2File.TypeChunkSizeOk(new Chunk(tag, 0, payload + Bwd2File.HeaderSize)));

    [Theory]
    [InlineData("V1 FT TP", "V1 FT TP.MAP")]      // the 1997 CD build's car slot
    [InlineData("V1 FT TP.MAP", "V1 FT TP.MAP")]  // the 1998 build's
    [InlineData("v5 ft tp", "v5 ft tp.MAP")]
    [InlineData("VQSKY01", "VQSKY01")]
    [InlineData("WA11LS01.TMT", "WA11LS01.TMT")]
    public void A1997CarSlotGetsItsExtension(string stored, string read) =>
        Assert.Equal(read, I76.Formats.Geo.GeoMesh.SlotWithExtension(stored));
}
