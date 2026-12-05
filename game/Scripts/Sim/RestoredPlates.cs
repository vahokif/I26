namespace I76.Game.Sim;

/// <summary>
/// The dash plates of the port's restored cut weapons (docs/hidden-content.md §6), which no game ever drew: lettered at run time in
/// the shipped plates' own Dymo-tape lettering. The tape is the EMPTY plate's with its word taken off (each lettered pixel given its
/// row's tape colour); each letter is cut from a shipped plate whose words are known (the columns between letters are bare tape),
/// lit from the lit plates and unlit from the unlit ones. The V, which no plate has, is drawn in the same stroke and colour as the
/// U beside it. Nothing is kept from the install's art but what is read from it now.
/// </summary>
public static class RestoredPlates
{
    /// <summary>The plates' words by sprite stem (the GDFC names without the '3' and the _on/_off).</summary>
    public static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["devolvr"] = "DEVOLVER", ["devolvr_trt"] = "DEVOLVER TRT", ["uds"] = "U.D.S.", ["uds_trt"] = "U.D.S. TURRET",
    };

    /// <summary>Shipped plates (zdue.map) and their words, where the letters are cut from: the first that has a letter gives it.</summary>
    private static readonly (string Label, string Text)[] Sources =
    [
        ("30mm_trt", "30MM TURRET"), ("dr_trt", "DR RADAR TRT"), ("oilslick", "OIL SLICK"), ("762_mg", "7.62MM MG"),
        ("napalm_trt", "NAPALM TRT"), ("cherub_trt", "CHERUB TRT"), ("landmines", "LANDMINES"), ("he_mortar", "HE MORTAR"),
    ];

    /// <summary>A plate's sprite name (devolvr_on, uds_trt_off, ...): its words and whether it is the lit one; null for another.</summary>
    public static (string Words, bool On)? Of(string sprite)
    {
        bool on = sprite.EndsWith("_on", StringComparison.OrdinalIgnoreCase), off = sprite.EndsWith("_off", StringComparison.OrdinalIgnoreCase);
        if (!on && !off) return null;
        var stem = sprite[..sprite.LastIndexOf('_')];
        return Words.TryGetValue(stem, out var w) ? (w, on) : null;
    }

    /// <summary>A layout sprite's pixel at (x, y) of its picture (from the top), RGBA; null when the layout has no such sprite.</summary>
    public delegate Func<int, int, uint>? SpriteReader(string label, out int w, out int h);

    /// <summary>
    /// The plate for <paramref name="sprite"/> as RGBA rows from the top, <paramref name="w"/> × <paramref name="h"/> (the EMPTY plate's
    /// size); null when it is not one of ours or the install's plates are not there.
    /// </summary>
    public static uint[]? Make(string sprite, SpriteReader read, out int w, out int h)
    {
        w = h = 0;
        if (Of(sprite) is not { } plate) return null;
        string suffix = plate.On ? "_on" : "_off";
        if (read("empty" + suffix, out w, out h) is not { } empty || w < 40 || h < 12) return null;
        int pw = w, ph = h;
        // the bare tape: each row's commonest colour over the label, the word's pixels given it
        var tape = new uint[pw * ph];
        var rowTape = new uint[ph];
        for (int y = 0; y < ph; y++)
        {
            var counts = new Dictionary<uint, int>();
            for (int x = 0; x < pw; x++) { uint c = empty(x, y); counts[c] = counts.GetValueOrDefault(c) + 1; }
            rowTape[y] = counts.MaxBy(kv => kv.Value).Key;
            bool band = y >= ph / 4 && y < ph - ph / 4;   // the word's band, between the tape's lit and shaded edges
            // a letter's pixel takes the tape's colour from its left (the lit tape's spots kept as they run)
            for (int x = 0; x < pw; x++) { uint c = empty(x, y); tape[y * pw + x] = band && Mark(c, rowTape[y]) ? (x > 0 ? tape[y * pw + x - 1] : rowTape[y]) : c; }
        }
        // the letters from the shipped plates: where they are from the lit plate's runs of lettered columns (the unlit ones' embossing
        // shadows run letters together), their pixels from the plate asked for (an unlit letter a column wider each way, for its shadow)
        var glyphs = new Dictionary<char, ((uint[] Px, int W, int Y0, int H) G, int Dx, int Adv)>();
        foreach (var (label, text) in Sources)
        {
            if (read(label + "_on", out int lw, out int lh) is not { } lit || lw != pw || lh != ph) continue;
            if (read(label + suffix, out int sw, out int sh) is not { } src || sw != pw || sh != ph) continue;
            var runs = Runs(lit, pw, ph, RowTape(lit, pw, ph));
            var chars = text.Where(ch => ch != ' ').ToList();
            if (runs.Count != chars.Count) continue;
            var srcTape = RowTape(src, pw, ph);
            for (int i = 0; i < chars.Count; i++)
            {
                var (a, b) = runs[i];
                if (!plate.On) { a = System.Math.Max(a - 1, i > 0 ? runs[i - 1].B : 0); b = System.Math.Min(b + 1, i + 1 < runs.Count ? runs[i + 1].A - 1 : pw); }
                // set by the lit letter's place and width; an unlit one's shadow hangs over the gap
                glyphs.TryAdd(chars[i], (Glyph(src, srcTape, a, b, ph), a - runs[i].A, runs[i].B - runs[i].A));
            }
        }
        if (!glyphs.ContainsKey('V') && glyphs.TryGetValue('U', out var u)) glyphs['V'] = (Vee(u.G), u.Dx, u.Adv % 2 == 0 ? u.Adv + 1 : u.Adv);
        var words = plate.Words;
        if (words.Any(ch => ch != ' ' && !glyphs.ContainsKey(ch))) return null;
        const int Gap = 2, Space = 5;
        int width = 0;
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] == ' ') width += Space;
            else width += glyphs[words[i]].Adv + (i + 1 < words.Length && words[i + 1] != ' ' ? Gap : 0);
        }
        int pen = (pw - width) / 2;
        var o = (uint[])tape.Clone();
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] == ' ') { pen += Space; continue; }
            var (g, dx, adv) = glyphs[words[i]];
            for (int y = 0; y < g.H; y++)
                for (int x = 0; x < g.W; x++)
                    if (g.Px[y * g.W + x] is var c && c != 0 && pen + dx + x >= 0 && pen + dx + x < pw) o[(g.Y0 + y) * pw + pen + dx + x] = c;
            pen += adv + (i + 1 < words.Length && words[i + 1] != ' ' ? Gap : 0);
        }
        return o;
    }

    /// <summary>
    /// A letter's pixel: the plates' letters are pale grey on a red tape (bright red with glowing spots lit, dark red unlit), so a
    /// letter is a light pixel with little colour; the tape and its spots are strongly coloured.
    /// </summary>
    private static bool Mark(uint c, uint tape)
    {
        int r = (int)(c & 0xff), g = (int)((c >> 8) & 0xff), b = (int)((c >> 16) & 0xff);
        int hi = System.Math.Max(r, System.Math.Max(g, b)), lo = System.Math.Min(r, System.Math.Min(g, b));
        return (c >> 24) >= 128 && hi > 110 && hi - lo < hi * 0.35f;
    }


    /// <summary>Each row's commonest colour: the tape's.</summary>
    private static uint[] RowTape(Func<int, int, uint> src, int w, int h)
    {
        var o = new uint[h];
        for (int y = 0; y < h; y++)
        {
            var counts = new Dictionary<uint, int>();
            for (int x = 0; x < w; x++) { uint c = src(x, y); counts[c] = counts.GetValueOrDefault(c) + 1; }
            o[y] = counts.MaxBy(kv => kv.Value).Key;
        }
        return o;
    }

    /// <summary>A plate's letters left to right: the runs [A, B) of columns with lettered pixels in the tape's middle band (its lit and shaded edges above and below are not letters).</summary>
    private static List<(int A, int B)> Runs(Func<int, int, uint> src, int w, int h, uint[] rowTape)
    {
        int y0 = h / 4, y1 = h - h / 4;
        var cols = new bool[w];
        for (int x = 0; x < w; x++) for (int y = y0; y < y1 && !cols[x]; y++) cols[x] = Mark(src(x, y), rowTape[y]);
        var o = new List<(int, int)>();
        for (int x = 0; x < w; x++)
        {
            if (!cols[x]) continue;
            int a = x;
            while (x < w && cols[x]) x++;
            o.Add((a, x));
        }
        return o;
    }

    /// <summary>The lettered pixels of columns [a, b) in the middle band (0 where bare), with the band's top row and height.</summary>
    private static (uint[] Px, int W, int Y0, int H) Glyph(Func<int, int, uint> src, uint[] rowTape, int a, int b, int h)
    {
        int y0 = h / 4, gh = h - h / 4 - y0, gw = b - a;
        var px = new uint[gw * gh];
        for (int y = 0; y < gh; y++)
            for (int i = 0; i < gw; i++)
                if (src(a + i, y0 + y) is var c && Mark(c, rowTape[y0 + y])) px[y * gw + i] = c;
        return (px, gw, y0, gh);
    }

    /// <summary>A V in the U's box and colour: its two strokes straight down two thirds of the way, then in to meet at the foot.</summary>
    private static (uint[] Px, int W, int Y0, int H) Vee((uint[] Px, int W, int Y0, int H) u)
    {
        uint ink = u.Px.FirstOrDefault(c => c != 0);
        int top = Enumerable.Range(0, u.H).FirstOrDefault(y => Enumerable.Range(0, u.W).Any(x => u.Px[y * u.W + x] != 0));
        int bottom = Enumerable.Range(0, u.H).LastOrDefault(y => Enumerable.Range(0, u.W).Any(x => u.Px[y * u.W + x] != 0));
        int w = u.W % 2 == 0 ? u.W + 1 : u.W, rows = bottom - top + 1, mid = w / 2;
        var px = new uint[w * u.H];
        for (int r = 0; r < rows; r++)
        {
            // straight for the first (rows − mid) rows, then a step in each row to the middle
            int inset = System.Math.Max(0, r - (rows - 1 - mid));
            px[(top + r) * w + inset] = ink;
            px[(top + r) * w + (w - 1 - inset)] = ink;
        }
        return (px, w, u.Y0, u.H);
    }
}
