namespace I76.Game.Sim;

/// <summary>
/// The dash plates of the port's restored cut specials that the original never lettered (docs/hidden-content.md §6.8): the
/// Fuzz-Buster's and the Dobbs Pipe's (the Christmas Reindeer Dust's too, docs/hidden-content.md §7; the Spiked Hubs' ships with the game, <c>spiked_on</c> / <c>spiked_off</c>). Each is made at
/// run time from the specials sheet the install has (zdse.map, or a pack's upscale of it), in the shipped plates' own Dymo
/// lettering: a blank tape (BLOWER's plate, whose short word leaves both ends and the backlight's three glows bare, the middle glow
/// the left one moved over), then each letter's ink cut out of a shipped plate where it has it and laid on, centred, one pixel
/// apart, a word space four. The Z, which no plate has, is the S mirrored. Lit and unlit plates come out of the same columns of
/// their own halves of the sheet, so the on plate glows where the off one is embossed. Nothing is stored: the art is the install's.
/// </summary>
public static class PlateLettering
{
    /// <summary>The plates' texts by sprite stem (the stamp names are stem + "_on" / "_off").</summary>
    public static readonly IReadOnlyDictionary<string, string> Texts = new Dictionary<string, string> { ["fuzz"] = "FUZZ-BUSTER", ["dobbs"] = "DOBBS PIPE", ["dust"] = "DEER DUST" };

    /// <summary>Each letter's columns on a shipped plate (the plate's own pixels, its stem), and whether it is laid mirrored.</summary>
    private static readonly Dictionary<char, (string Plate, int X0, int X1, bool Mirror)> Glyphs = new()
    {
        ['D'] = ("spiked", 44, 51, false), ['O'] = ("nitrous", 57, 63, false), ['B'] = ("blower", 24, 31, false),
        ['S'] = ("spiked", 9, 16, false), ['P'] = ("spiked", 17, 24, false), ['I'] = ("spiked", 25, 27, false),
        ['E'] = ("spiked", 37, 42, false), ['F'] = ("curb", 41, 46, false), ['U'] = ("spiked", 62, 69, false),
        ['-'] = ("xaust", 12, 17, false), ['T'] = ("tire_covr", 9, 15, false), ['R'] = ("tire_covr", 19, 25, false),
        ['Z'] = ("spiked", 9, 16, true),
    };

    /// <summary>The plate the blank tape comes from: BLOWER's word sits in columns 25..69.</summary>
    private const string Blank = "blower";
    private const int Space = 4;

    /// <summary>The stem of a lettered sprite name ("fuzz_on" → "fuzz"), or null when it is not one of these.</summary>
    public static string? StemOf(string sprite)
    {
        int u = sprite.LastIndexOf('_');
        return u > 0 && sprite[(u + 1)..] is "on" or "off" && Texts.ContainsKey(sprite[..u]) ? sprite[..u] : null;
    }

    /// <summary>
    /// A lettered plate, the size of the shipped ones (<paramref name="w"/> x <paramref name="h"/> pixels at <paramref name="s"/> texels
    /// a pixel), RGBA8 rows bottom-up as the sheets store them. <paramref name="label"/> finds a shipped plate's rectangle on the sheet
    /// (layout pixels, rows from the top), whose texels are <paramref name="sheet"/> (<paramref name="sw"/> x <paramref name="sh"/>).
    /// Null when the sheet lacks a plate it needs.
    /// </summary>
    public static byte[]? Build(string sprite, Func<string, (int X, int Y)?> label, byte[] sheet, int sw, int sh, int s, int w, int h)
    {
        if (StemOf(sprite) is not { } stem) return null;
        string v = sprite[(stem.Length + 1)..];
        bool on = v == "on";
        if (label($"{Blank}_{v}") is not { } blank) return null;
        int ow = w * s, oh = h * s;
        var o = new byte[ow * oh * 4];
        // the texel (x, y) of the plate at (px, py), all in texels, y from the top of the picture as shown
        int At(int px, int py, int x, int y)
        {
            int sx = Math.Clamp(px * s + x, 0, sw - 1), sy = Math.Clamp(py * s + y, 0, sh - 1);
            return ((sh - 1 - sy) * sw + sx) * 4;
        }
        // the blank tape's texel at column x (texels), row y: BLOWER's ends and its first glow as they are, its middle glow the
        // left one moved 31 pixels over (lit plates only), the bare tape between them a column left of its word
        int BlankAt(int x, int y)
        {
            int px = x / s, sub = x % s;
            if (px < 25 || px >= 70) return At(blank.X, blank.Y, x, y);
            if (on && px >= 40 && px < 56) return At(blank.X, blank.Y, (px - 31) * s + sub, y);
            return At(blank.X, blank.Y, (on ? 24 : 15) * s + sub, y);
        }
        for (int y = 0; y < oh; y++)
            for (int x = 0; x < ow; x++)
                Array.Copy(sheet, BlankAt(x, y), o, ((oh - 1 - y) * ow + x) * 4, 4);

        var text = Texts[stem];
        int total = text.Sum(c => c == ' ' ? Space : Glyphs.TryGetValue(c, out var g) ? g.X1 - g.X0 : 0) + text.Length - 1;
        int at = (w - total + 1) / 2;
        foreach (char c in text)
        {
            if (c == ' ') { at += Space + 1; continue; }
            if (!Glyphs.TryGetValue(c, out var g)) continue;
            if (label($"{g.Plate}_{v}") is not { } p) return null;
            int gw = g.X1 - g.X0;
            for (int i = 0; i < gw * s; i++)
            {
                // the source column (mirrored: from the right), and the blank at that column for the ink test
                int src = g.Mirror ? g.X1 * s - 1 - i : g.X0 * s + i;
                for (int y = 0; y < oh; y++)
                {
                    int si = At(p.X, p.Y, src, y), bi = BlankAt(src, y);
                    // ink: what differs from the bare tape there (a pack's upscale is not exact: a little slack)
                    int diff = Math.Abs(sheet[si] - sheet[bi]) + Math.Abs(sheet[si + 1] - sheet[bi + 1]) + Math.Abs(sheet[si + 2] - sheet[bi + 2]);
                    if (diff <= (s == 1 ? 0 : 24)) continue;
                    Array.Copy(sheet, si, o, ((oh - 1 - y) * ow + at * s + i) * 4, 4);
                }
            }
            at += gw + 1;
        }
        return o;
    }
}
