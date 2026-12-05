using I76.Formats.Assembly;
using I76.Formats.Cockpit;
using I76.Formats.Imaging;
using I76.Formats.Tests;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Weapon plates the layout lacks, lettered from the shipped plates' glyphs: tiny synthetic plates for the rules, and the
/// install's own sheet for the Craterizer's.
/// </summary>
public class DymoLetteringTests
{
    private const int W = 40, H = 8;
    private static readonly byte[] Tape = [200, 0, 40, 255], Olive = [66, 72, 32, 255];

    /// <summary>A plate: tape rows 2..5 between olive ones, each glyph a bar of one grey over the tape rows.</summary>
    private static byte[] Plate(params (int X, int Width, byte Grey)[] glyphs)
    {
        var p = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++) (y is >= 2 and <= 5 ? Tape : Olive).CopyTo(p, (y * W + x) * 4);
        foreach (var (gx, gw, g) in glyphs)
            for (int y = 2; y <= 5; y++)
                for (int x = gx; x < gx + gw; x++) new byte[] { g, g, g, 255 }.CopyTo(p, (y * W + x) * 4);
        return p;
    }

    private static byte[] At(byte[] p, int x, int y) => p[((y * W + x) * 4)..((y * W + x) * 4 + 4)];

    [Fact]
    public void GlyphsAreTakenByTheirColumnsAndSetCentredInThePlatesSpacing()
    {
        // "AB": A two columns wide, B three, three columns apart; "C" one column
        var ab = Plate((5, 2, 150), (10, 3, 200));
        var c = Plate((20, 1, 250));
        var o = DymoLettering.Letter("CAB", [("AB", ab), ("C", c)], W, H, 1)!;
        // 1 + 3 + 2 + 3 + 3 = 12 columns from (40 − 12 + 1) / 2 = 14, on "AB" (its lettering nearest that width) cleared
        for (int x = 0; x < W; x++)
        {
            byte[] want = x == 14 ? [250, 250, 250, 255] : x is 18 or 19 ? [150, 150, 150, 255] : x is >= 23 and <= 25 ? [200, 200, 200, 255] : Tape;
            Assert.Equal(want, At(o, x, 3));
            Assert.Equal(Olive, At(o, x, 0));
        }
    }

    [Fact]
    public void ACharacterWithNoGlyphLettersNothing()
    {
        Assert.Null(DymoLettering.Letter("ABD", [("AB", Plate((5, 2, 150), (10, 3, 200)))], W, H, 1));
    }

    [Fact]
    public void APlateWhoseLettersTouchGivesNoGlyphs()
    {
        // "AB" read as one run of faces: neither A nor B can be told apart
        Assert.Null(DymoLettering.Letter("A", [("AB", Plate((5, 2, 150), (7, 3, 200)))], W, H, 1));
    }

    [Fact]
    public void OnlyTheListedPlatesAreLettered()
    {
        Assert.Equal(("CRATERIZER", "", "_on"), DymoLettering.Parse("craterizer_on"));
        Assert.Equal(("CRATERIZER", "3", "_off"), DymoLettering.Parse("3craterizer_off"));
        Assert.Null(DymoLettering.Parse("caltrops_on"));
        Assert.Null(DymoLettering.Parse("craterizer"));
    }

    /// <summary>
    /// The full-size sheet, in a palette whose tape is all but blue-free (p02) and in vpit's, and as a texture pack's
    /// threefold upscale (here each texel repeated): the shipped plates give every glyph of CRATERIZER in both variants, and
    /// the plate made reads as ten glyphs, centred as the shipped ones are.
    /// </summary>
    [InstallTheory]
    [InlineData("vpit.act", "_on", 1)]
    [InlineData("vpit.act", "_off", 1)]
    [InlineData("p02.act", "_on", 1)]
    [InlineData("p02.act", "_off", 1)]
    [InlineData("vpit.act", "_on", 3)]
    [InlineData("vpit.act", "_off", 3)]
    public void TheCraterizersPlateIsLetteredFromTheSheet(string palette, string suffix, int s)
    {
        var res = new TextureResolver(TestInstall.Vfs);
        var layout = EltLayout.Parse(System.Text.Encoding.ASCII.GetString(TestInstall.Vfs.Read("vpit_1.elt")));
        var t = res.Load(res.FindByStem("zdue")!)!;
        var rgba = Upscale(TextureReader.ToRgba(t, new Palette(TestInstall.Vfs.Read(palette))), t.Width, t.Height, s);
        var sources = new List<(string, byte[])>();
        int w = 0, h = 0;
        foreach (var (stem, text) in DymoLettering.Shipped)
        {
            var (_, l) = layout.Find(stem + suffix)!.Value;
            (w, h) = (l.W, l.H);
            var b = new byte[w * s * h * s * 4];
            CockpitPanels.Blit(rgba, t.Width * s, t.Height * s, s, l.X, l.Y, w, h, b, w * s, h * s, s, 0, 0, keyed: false);
            sources.Add((text, b));
        }
        var o = DymoLettering.Letter("CRATERIZER", sources, w * s, h * s, s);
        Assert.NotNull(o);
        var (_, cores) = DymoLettering.Analyse(o!, w * s, h * s, s);
        Assert.Equal(10, cores.Count);
        Assert.InRange((cores[0].A + cores[^1].B) / 2f / s, 44f, 49f);
    }

    private static byte[] Upscale(byte[] p, int w, int h, int s)
    {
        if (s == 1) return p;
        var o = new byte[w * s * h * s * 4];
        for (int y = 0; y < h * s; y++)
            for (int x = 0; x < w * s; x++) System.Array.Copy(p, ((y / s) * w + x / s) * 4, o, (y * w * s + x) * 4, 4);
        return o;
    }
}
