namespace I76.Game.Sim;

/// <summary>
/// Weapon plates the cockpit layout has no sprite for (a restored weapon's), lettered at run time from the shipped plates'
/// own glyphs: each shipped plate's letters are found by their columns and matched to what the plate reads, a shipped plate
/// of about the new text's width is cleared of its letters with its own tape (the lit plates' glow kept), and the new text
/// is set on it, centred, glyph by glyph, in the plates' own spacing. The lit and unlit plates are lettered each from their
/// own variant. Pure RGBA work at the sheet's texel scale; row order doesn't matter (each rule works row by row or column
/// by column).
/// </summary>
public static class DymoLettering
{
    /// <summary>The plates to letter: label stem (as GizmoDef.PlateOn/PlateOff name it, less '3' and _on/_off) → what it reads.</summary>
    public static readonly IReadOnlyDictionary<string, string> Missing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["craterizer"] = "CRATERIZER",
        // the Christmas weapons' (no shipped plate has a W for a snowball)
        ["presents"] = "PRESENTS", ["sno_ball"] = "SNO-BALL", ["sno_trt"] = "SNO-BALL TRT",
    };

    /// <summary>
    /// The glyph sources: shipped weapon plates (label stem) and what they read. A glyph is taken from the first plate that
    /// has it; plates whose letters touch (a count that doesn't match) are passed over.
    /// </summary>
    public static readonly (string Stem, string Text)[] Shipped =
    [
        ("car_eraser", "CAR-E-RACER"), ("caltrops", "CALTROPS"), ("firedroppr", "FIRE-DROPPER"), ("ezk_mortar", "EZK MORTAR"),
        ("oilslick", "OIL SLICK"), ("bloxdroppr", "BLOXDROPPER"), ("landmines", "LANDMINES"), ("smokescrn", "SMOKE SCREEN"),
        ("he_mortar", "HE MORTAR"), ("wp_mortar", "WP MORTAR"), ("clustrbmb", "CLUSTER-BOMB"), ("fr_rocket", "FIRE-RITE RKT"),
        ("an_missile", "AIM-NEIN MSL"), ("cherub_msl", "CHERUB MSL"), ("dr_missile", "DR RADAR MSL"), ("gaslaunchr", "GAS LAUNCHER"),
        ("napalm", "NAPALM HOSE"), ("20mm_can", "20MM CANNON"), ("hades_can", "HADES CANNON"), ("30cal_mg", "30 CAL MG"),
        ("762_mg", "7.62MM MG"), ("empty", "EMPTY"), ("hades_trt", "HADES TURRET"), ("gas_trt", "GAS LNCH TRT"),
        ("4get_u_not", "4GET-U-NOT"), ("chem_bomb", "CHEM MORTAR"),
    ];

    /// <summary>A sprite name of a plate to letter ("craterizer_on", the low-res "3craterizer_off"): its text, and the '3' and _on/_off its sources take.</summary>
    public static (string Text, string Prefix, string Suffix)? Parse(string sprite)
    {
        string suffix = sprite.EndsWith("_on", StringComparison.OrdinalIgnoreCase) ? "_on" : sprite.EndsWith("_off", StringComparison.OrdinalIgnoreCase) ? "_off" : "";
        if (suffix.Length == 0) return null;
        string stem = sprite[..^suffix.Length];
        if (Missing.TryGetValue(stem, out var text)) return (text, "", suffix);
        if (stem.StartsWith('3') && Missing.TryGetValue(stem[1..], out text)) return (text, "3", suffix);
        return null;
    }

    // the tape: red with little green or blue (every mission palette's); its letters: grey or pale, green ≥ 48. A row is
    // tape where the plate's left edge is; a column holds a glyph's face where a pixel there is light grey.
    private static bool Red(byte[] p, int i) => p[i] >= 64 && p[i] >= 2 * p[i + 1] && p[i] >= 2 * p[i + 2];
    private static bool Ink(byte[] p, int i) => p[i + 1] >= 48;
    private static bool Face(byte[] p, int i) => p[i] >= 140 && p[i + 1] >= 140 && p[i + 2] >= 140;

    private sealed record Source(string Text, byte[] Rgba, bool[] Mask, List<(int A, int B)> Cores);

    /// <summary>
    /// One plate's letters (w × h texels, <paramref name="s"/> a layout pixel): the ink in its tape rows grown by s texels
    /// (the letters' shading and fringe), and the runs of columns holding a face, one per glyph, in texels. The faces are
    /// read on the layout's pixels, each at its middle texel: an upscale's thin strokes, blended with the tape at their
    /// edges, then split no glyph.
    /// </summary>
    internal static (bool[] Mask, List<(int A, int B)> Cores) Analyse(byte[] p, int w, int h, int s)
    {
        var tape = new bool[h];
        for (int y = 0; y < h; y++) tape[y] = Red(p, y * w * 4);
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            if (!tape[y]) continue;
            for (int x = 0; x < w; x++)
            {
                if (!Ink(p, (y * w + x) * 4)) continue;
                for (int yy = System.Math.Max(0, y - s); yy <= System.Math.Min(h - 1, y + s); yy++)
                    if (tape[yy])
                        for (int xx = System.Math.Max(0, x - s); xx <= System.Math.Min(w - 1, x + s); xx++) mask[yy * w + xx] = true;
            }
        }
        int pw = w / s, ph = h / s;
        var face = new bool[pw];
        for (int py = 0; py < ph; py++)
        {
            int y = py * s + s / 2;
            if (!tape[y]) continue;
            for (int px = 0; px < pw; px++)
                if (Face(p, (y * w + px * s + s / 2) * 4)) face[px] = true;
        }
        var cores = new List<(int, int)>();
        for (int x = 0; x < pw;)
        {
            if (!face[x]) { x++; continue; }
            int a = x;
            while (x < pw && face[x]) x++;
            cores.Add((a * s, x * s));
        }
        return (mask, cores);
    }

    private static int Median(List<int> v) { v.Sort(); return v[v.Count / 2]; }

    /// <summary>
    /// <paramref name="text"/> lettered on a plate from <paramref name="sources"/> (shipped plates of one variant, each
    /// w × h texels of RGBA8 and what it reads), at <paramref name="s"/> texels a layout pixel; null when a character has no glyph.
    /// </summary>
    public static byte[]? Letter(string text, IReadOnlyList<(string Text, byte[] Rgba)> sources, int w, int h, int s)
    {
        var usable = new List<Source>();
        var glyphs = new Dictionary<char, (Source Src, int Core, int Lo, int Hi)>();
        List<int> gaps = [], spaces = [];
        foreach (var (t, rgba) in sources)
        {
            if (rgba.Length != w * h * 4) continue;
            var (mask, cores) = Analyse(rgba, w, h, s);
            var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cores.Count != words.Sum(x => x.Length)) continue;
            var src = new Source(t, rgba, mask, cores);
            usable.Add(src);
            int k = 0;
            foreach (var word in words)
                for (int c = 0; c < word.Length; c++, k++)
                {
                    // a glyph's columns reach halfway to its neighbours' faces: its shading, not theirs
                    int lo = k > 0 ? (cores[k - 1].B + cores[k].A + 1) / 2 : 0;
                    int hi = k + 1 < cores.Count ? (cores[k].B + cores[k + 1].A + 1) / 2 : w;
                    glyphs.TryAdd(char.ToUpperInvariant(word[c]), (src, k, lo, hi));
                    if (k + 1 < cores.Count) (c + 1 < word.Length ? gaps : spaces).Add(cores[k + 1].A - cores[k].B);
                }
        }
        if (usable.Count == 0 || gaps.Count == 0) return null;
        foreach (char ch in text) if (ch != ' ' && !glyphs.ContainsKey(char.ToUpperInvariant(ch))) return null;
        int gap = Median(gaps), space = spaces.Count > 0 ? Median(spaces) : 4 * gap;

        int Width()
        {
            int total = 0; char? prev = null;
            foreach (char ch in text)
            {
                if (ch == ' ') { if (prev is not null) prev = ' '; continue; }
                if (prev is { } p) total += p == ' ' ? space : gap;
                var g = glyphs[char.ToUpperInvariant(ch)];
                total += g.Src.Cores[g.Core].B - g.Src.Cores[g.Core].A;
                prev = ch;
            }
            return total;
        }
        int width = Width();
        while (width > w - 2 * s && gap > s) { gap--; space = System.Math.Max(gap, space - 1); width = Width(); }

        // the blank: the plate whose lettering is nearest the new text's width (its glow then lies about as wide), each
        // letter texel filled from the nearest clear texel of its row to the left (to the right at the plate's edge)
        var tpl = usable.MinBy(u => System.Math.Abs(u.Cores[^1].B - u.Cores[0].A - width))!;
        var o = (byte[])tpl.Rgba.Clone();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!tpl.Mask[y * w + x]) continue;
                int f = x - 1;
                while (f >= 0 && tpl.Mask[y * w + f]) f--;
                if (f < 0) { f = x + 1; while (f < w && tpl.Mask[y * w + f]) f++; if (f >= w) continue; }
                System.Array.Copy(o, (y * w + f) * 4, o, (y * w + x) * 4, 4);
            }

        int at = (w - width + 1) / 2;
        char? last = null;
        foreach (char ch in text)
        {
            if (ch == ' ') { if (last is not null) last = ' '; continue; }
            if (last is { } p) at += p == ' ' ? space : gap;
            var (src, core, lo, hi) = glyphs[char.ToUpperInvariant(ch)];
            int a = src.Cores[core].A;
            for (int y = 0; y < h; y++)
                for (int x = lo; x < hi; x++)
                {
                    int dx = at + x - a;
                    if (dx < 0 || dx >= w || !src.Mask[y * w + x]) continue;
                    System.Array.Copy(src.Rgba, (y * w + x) * 4, o, (y * w + dx) * 4, 4);
                }
            at += src.Cores[core].B - a;
            last = ch;
        }
        return o;
    }
}
