using Godot;
using I76.Formats.Cockpit;

namespace I76.Game.Sim;

/// <summary>
/// The cockpit's live panel textures (vpit_1.elt): each dst texture (the
/// damage panel zsy_, the weapon panel zbk_, the gear strip zgear101, the
/// compass zcm_, ...) is redrawn from its original image with sprites from
/// the src sheets stamped at the layout's anchors, and every material that
/// draws the texture is pointed at the live copy. Palette index 255 (alpha
/// 0) in a sprite leaves the panel showing through. The layout's anchors and
/// rectangles are the original's pixels; a panel or a sheet drawn from a
/// texture pack's upscale (TextureFactory.GetDrawnRgba) is worked at its own
/// scale, the sheet's texels mapped nearest onto the panel's where the two
/// differ. A look change makes them again at the new scale (Reload).
/// </summary>
public sealed class CockpitPanels(EltLayout layout, I76.Formats.Assembly.TextureResolver resolver, Assets.TextureFactory textures, Assets.MaterialLibrary materials)
{
    private sealed class Target
    {
        public required Image Work;
        public required ImageTexture Texture;
        /// <summary>The image's pixels as RGBA8 bytes, so a stamp is array copies, not one engine call per pixel.</summary>
        public required byte[] BaseBytes, WorkBytes;
        public int W, H;
        /// <summary>Its texels per original pixel.</summary>
        public int S = 1;
        public bool Dirty;
    }

    private readonly Dictionary<string, Target?> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Image?> _sheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]?> _sheetBytes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _scales = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Plates lettered for sprites the layout lacks (DymoLettering), at their sheet's scale.</summary>
    private readonly Dictionary<string, (byte[] Rgba, int W, int H, int S)?> _lettered = new(StringComparer.OrdinalIgnoreCase);

    public EltLayout Layout => layout;

    /// <summary>
    /// The 2D gauges' dials: the original composes them on handles of their
    /// own, not on cockpit parts, so the 3D dash's faces keep
    /// their own picture; they are drawn only on the screen.
    /// </summary>
    private static readonly HashSet<string> Unbound = new(["zspeedo6.map", "ztach6.map", "zspeedo3.map", "ztach3.map"], StringComparer.OrdinalIgnoreCase);

    /// <summary>A dst texture's live copy, or null until it is first drawn (the original's empty descriptor). Rows bottom-up, as stored.</summary>
    public Texture2D? Texture(string dst) => _targets.GetValueOrDefault(dst)?.Texture;

    /// <summary>A live panel's texels per original pixel (1 until it is first drawn).</summary>
    public int Scale(string dst) => _targets.GetValueOrDefault(dst)?.S ?? 1;

    private Image? Load(string tex)
    {
        if (resolver.FindByStem(System.IO.Path.GetFileNameWithoutExtension(tex)) is not { } member || textures.GetDrawnRgba(member) is not { } d) return null;
        _scales[tex] = d.Scale;
        return Image.CreateFromData(d.Tex.Width, d.Tex.Height, false, Image.Format.Rgba8, d.Tex.Rgba);
    }

    private int ScaleOf(string tex) => _scales.GetValueOrDefault(tex, 1);

    private Target? TargetOf(string dst)
    {
        if (_targets.TryGetValue(dst, out var t)) return t;
        t = null;
        if (resolver.FindByStem(System.IO.Path.GetFileNameWithoutExtension(dst)) is { } member && Load(dst) is { } img)
        {
            var tex = ImageTexture.CreateFromImage(img);
            if (!Unbound.Contains(dst)) materials.OverrideTexture(member, tex);
            var bytes = img.GetData();
            t = new Target { Work = (Image)img.Duplicate(), Texture = tex, BaseBytes = bytes, WorkBytes = (byte[])bytes.Clone(), W = img.GetWidth(), H = img.GetHeight(), S = ScaleOf(dst) };
        }
        return _targets[dst] = t;
    }

    /// <summary>
    /// Makes the panels and sheets again from what is drawn now (the originals or a pack's upscales, a look change): each live
    /// texture keeps its identity (the materials and the 2D dash hold it) and takes the new size, its original image until redrawn.
    /// </summary>
    public void Reload()
    {
        _sheets.Clear(); _sheetBytes.Clear(); _scales.Clear(); _made.Clear(); _lettered.Clear(); _specials.Clear();
        foreach (var (dst, t) in _targets)
        {
            if (t is null || Load(dst) is not { } img) continue;
            var bytes = img.GetData();
            t.BaseBytes = bytes; t.WorkBytes = (byte[])bytes.Clone();
            t.W = img.GetWidth(); t.H = img.GetHeight(); t.S = ScaleOf(dst);
            t.Work = (Image)img.Duplicate();
            t.Texture.SetImage(img);
            t.Dirty = false;
        }
    }

    private Image? Sheet(string src)
    {
        if (!_sheets.TryGetValue(src, out var s)) _sheets[src] = s = Load(src);
        return s;
    }

    /// <summary>
    /// Copies a w × h rectangle (the layout's pixels) of a sheet at (sx, sy) to (dx, dy) of a target, each at its own scale
    /// (<paramref name="ss"/>, <paramref name="ds"/> texels a pixel), the sheet's texels mapped nearest onto the target's;
    /// <paramref name="keyed"/>: a texel under alpha 0.5 leaves the target alone. The .elt counts rows from the top of the
    /// picture as shown, the maps store them bottom-up (a DIB's order): row y of the layout is image row h − 1 − y, in the
    /// sheets and the panels alike.
    /// </summary>
    public static void Blit(byte[] src, int sw, int sh, int ss, int sx, int sy, int w, int h, byte[] dst, int dw, int dh, int ds, int dx, int dy, bool keyed)
    {
        // the target's columns this rectangle reaches: on the target and, through the nearest mapping, on the sheet
        int i0 = System.Math.Max(0, -dx * ds), i1 = System.Math.Min(w * ds, dw - dx * ds);
        while (i1 > i0 && sx * ss + (i1 - 1) * ss / ds >= sw) i1--;
        if (i1 <= i0) return;
        var s32 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(src.AsSpan(0, src.Length & ~3));
        var d32 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(dst.AsSpan(0, dst.Length & ~3));
        bool same = ss == ds;
        for (int j = 0; j < h * ds; j++)
        {
            int y = sy * ss + j * ss / ds, oy = dy * ds + j;
            if (y >= sh || oy < 0 || oy >= dh) continue;
            int srow = (sh - 1 - y) * sw, drow = (dh - 1 - oy) * dw + dx * ds;
            if (same && !keyed) { s32.Slice(srow + sx * ss + i0, i1 - i0).CopyTo(d32.Slice(drow + i0, i1 - i0)); continue; }
            for (int i = i0; i < i1; i++)
            {
                int so = srow + sx * ss + (same ? i : i * ss / ds);
                if (keyed && src[so * 4 + 3] < 128) continue;   // alpha > 0.5
                d32[drow + i] = s32[so];
            }
        }
    }

    /// <summary>Starts a redraw of a dst texture from its original image.</summary>
    public void Clear(string dst)
    {
        if (TargetOf(dst) is not { } t) return;
        System.Array.Copy(t.BaseBytes, t.WorkBytes, t.BaseBytes.Length);
        t.Dirty = true;
    }

    /// <summary>
    /// Stamps the sprite <paramref name="sprite"/> (a src label) with its top-left at (x, y) of its dst texture; a weapon plate
    /// the layout lacks is lettered from the shipped ones (<see cref="Lettered"/>). <paramref name="up"/>: the sprite's
    /// rectangle a row higher on the sheet and on the target (<see cref="RowsUp"/>).
    /// </summary>
    public void Stamp(string dst, string sprite, int x, int y, bool up = false)
    {
        if (TargetOf(dst) is not { } t) return;
        if (layout.Find(sprite) is { } s && Sheet(s.Texture) is { } sheet)
        {
            var r = s.Label;
            int u = RowsUp(r, up);
            Blit(SheetBytes(s.Texture)!, sheet.GetWidth(), sheet.GetHeight(), ScaleOf(s.Texture), r.X, r.Y - u, r.W, r.H, t.WorkBytes, t.W, t.H, t.S, x, y - u, keyed: true);
        }
        else if (Made(sprite) is { } m) Blit(m.Px, m.W, m.H, 1, 0, 0, m.W, m.H, t.WorkBytes, t.W, t.H, t.S, x, y, keyed: true);
        else if (Lettered(sprite) is { } p) Blit(p.Rgba, p.W * p.S, p.H * p.S, p.S, 0, 0, p.W, p.H, t.WorkBytes, t.W, t.H, t.S, x, y, keyed: true);
        else if (Special(sprite) is { } sp) Blit(sp.Px, sp.W * sp.S, sp.H * sp.S, sp.S, 0, 0, sp.W, sp.H, t.WorkBytes, t.W, t.H, t.S, x, y, keyed: true);
        else return;
        t.Dirty = true;
    }

    private readonly Dictionary<string, (byte[] Px, int W, int H)?> _made = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A sprite the layout does not have that the port letters (the restored weapons' plates, <see cref="RestoredPlates"/>), from
    /// the sheets as drawn now, as RGBA rows bottom-up at one texel a pixel; null for any other.
    /// </summary>
    private (byte[] Px, int W, int H)? Made(string sprite)
    {
        if (_made.TryGetValue(sprite, out var m)) return m;
        Func<int, int, uint>? Read(string label, out int w, out int h)
        {
            w = h = 0;
            if (layout.Find(label) is not { } f || Sheet(f.Texture) is not { } sheet || SheetBytes(f.Texture) is not { } b) return null;
            int sw = sheet.GetWidth(), sh = sheet.GetHeight(), ss = ScaleOf(f.Texture), lx = f.Label.X, ly = f.Label.Y;
            (w, h) = (f.Label.W, f.Label.H);
            return (x, y) =>
            {
                int tx = System.Math.Clamp((lx + x) * ss + ss / 2, 0, sw - 1), ty = System.Math.Clamp(sh - 1 - ((ly + y) * ss + ss / 2), 0, sh - 1);
                return System.BitConverter.ToUInt32(b, (ty * sw + tx) * 4);
            };
        }
        var px = RestoredPlates.Make(sprite, Read, out int pw, out int ph);
        if (RestoredPlates.Of(sprite) is not null) GD.Print($"cockpit: plate {sprite} {(px is null ? "could not be lettered" : $"lettered, {pw}x{ph}")}");
        if (px is null) return _made[sprite] = null;
        var bytes = new byte[pw * ph * 4];
        for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
                System.BitConverter.TryWriteBytes(bytes.AsSpan(((ph - 1 - y) * pw + x) * 4, 4), px[y * pw + x]);
        return _made[sprite] = (bytes, pw, ph);
    }

    /// <summary>
    /// A plate DymoLettering letters, made once per sheet scale from the shipped plates of its variant (the same '3' and
    /// _on/_off) as drawn now: W × H layout pixels at S texels a pixel. Null when it isn't one or a glyph is missing.
    /// </summary>
    private (byte[] Rgba, int W, int H, int S)? Lettered(string sprite)
    {
        if (_lettered.TryGetValue(sprite, out var p)) return p;
        p = null;
        if (DymoLettering.Parse(sprite) is { } want)
        {
            var sources = new List<(string, byte[])>();
            int w = 0, h = 0, s = 1;
            foreach (var (stem, text) in DymoLettering.Shipped)
            {
                if (layout.Find(want.Prefix + stem + want.Suffix) is not { } f || Sheet(f.Texture) is not { } sheet) continue;
                if (sources.Count == 0) { w = f.Label.W; h = f.Label.H; s = ScaleOf(f.Texture); }
                else if (f.Label.W != w || f.Label.H != h || ScaleOf(f.Texture) != s) continue;
                var b = new byte[w * s * h * s * 4];
                Blit(SheetBytes(f.Texture)!, sheet.GetWidth(), sheet.GetHeight(), s, f.Label.X, f.Label.Y, w, h, b, w * s, h * s, s, 0, 0, keyed: false);
                sources.Add((text, b));
            }
            if (DymoLettering.Letter(want.Text, sources, w * s, h * s, s) is { } rgba) p = (rgba, w, h, s);
        }
        return _lettered[sprite] = p;
    }

    /// <summary>The restored specials' plates made so far (<see cref="PlateLettering"/>), by sprite: the texels, their scale and the plate's pixels.</summary>
    private readonly Dictionary<string, (byte[] Px, int S, int W, int H)?> _specials = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A restored special's plate the original never lettered (<see cref="PlateLettering"/>), made from the specials sheet's own (BLOWER's plate gives its size and sheet); null for any other sprite.</summary>
    private (byte[] Px, int S, int W, int H)? Special(string sprite)
    {
        if (PlateLettering.StemOf(sprite) is null) return null;
        if (_specials.TryGetValue(sprite, out var l)) return l;
        if (layout.Find("blower_on") is not { } like || Sheet(like.Texture) is not { } sheet) return null;
        int ss = ScaleOf(like.Texture);
        var px = PlateLettering.Build(sprite, n => layout.Find(n) is { } f && f.Texture.Equals(like.Texture, StringComparison.OrdinalIgnoreCase) ? (f.Label.X, f.Label.Y) : null,
            SheetBytes(like.Texture)!, sheet.GetWidth(), sheet.GetHeight(), ss, like.Label.W, like.Label.H);
        return _specials[sprite] = px is null ? null : (px, ss, like.Label.W, like.Label.H);
    }

    /// <summary>Stamps a sprite at a dst anchor label (its texture is the anchor's); <paramref name="up"/>: a row higher (<see cref="RowsUp"/>).</summary>
    public void StampAt(string sprite, string anchor, int dx = 0, int dy = 0, bool up = false)
    {
        if (layout.Find(anchor) is { } a && !a.Label.Name.Equals(sprite, StringComparison.OrdinalIgnoreCase)) Stamp(a.Texture, sprite, a.Label.X + dx, a.Label.Y + dy, up);
    }

    /// <summary>
    /// How many rows above its label a cell is drawn, on its sheet and on the panel alike: one where <paramref name="up"/> asks
    /// for it and the sheet has a row above the label, else none. The damage panel's sheet holds every part's art but the engine
    /// plate's a row above its label (the front chevron's point, the plates' and bars' top edges), the label's last row being the
    /// next state's first or empty; the original draws that row and not the last, the art where the label puts it.
    /// </summary>
    public static int RowsUp(EltLabel s, bool up) => up && s.Y > 0 ? 1 : 0;

    /// <summary>
    /// A horizontal window into a strip, copied opaque to an
    /// anchor. sx = L.x + round((R.x − L.x)·frac), and sx == L.x reads R.x;
    /// (L.w + 1) × (L.h + 1) pixels. The compass.
    /// </summary>
    public void Window(string dst, string anchor, string left, string right, float frac)
    {
        if (TargetOf(dst) is not { } t || layout.Find(anchor) is not { } a || layout.Find(left) is not { } l || layout.Find(right) is not { } r || Sheet(l.Texture) is not { } sheet) return;
        int sx = l.Label.X + (int)((r.Label.X - l.Label.X) * frac + 0.5f);
        if (sx == l.Label.X) sx = r.Label.X;
        Copy(l.Texture, sheet, sx, l.Label.Y, l.Label.W + 1, l.Label.H + 1, t, a.Label.X, a.Label.Y);
    }

    /// <summary>The vertical twin, a T.w × T.h window at sy = T.y + round((B.y − T.y)·frac) (sy == T.y reads B.y). The rolling digits.</summary>
    public void VWindow(string dst, string anchor, string top, string bottom, float frac)
    {
        if (TargetOf(dst) is not { } t || layout.Find(anchor) is not { } a || layout.Find(top) is not { } tp || layout.Find(bottom) is not { } bt || Sheet(tp.Texture) is not { } sheet) return;
        int sy = tp.Label.Y + (int)((bt.Label.Y - tp.Label.Y) * frac + 0.5f);
        if (sy == tp.Label.Y) sy = bt.Label.Y;
        Copy(tp.Texture, sheet, tp.Label.X, sy, tp.Label.W, tp.Label.H, t, a.Label.X, a.Label.Y);
    }

    private void Copy(string sheetName, Image sheet, int sx, int sy, int w, int h, Target t, int dx, int dy)
    {
        Blit(SheetBytes(sheetName)!, sheet.GetWidth(), sheet.GetHeight(), ScaleOf(sheetName), sx, sy, w, h, t.WorkBytes, t.W, t.H, t.S, dx, dy, keyed: false);
        t.Dirty = true;
    }

    private byte[]? SheetBytes(string src)
    {
        if (!_sheetBytes.TryGetValue(src, out var b)) _sheetBytes[src] = b = Sheet(src)?.GetData();
        return b;
    }

    /// <summary>
    /// Stamps a sprite into a given image at an anchor of the layout's <paramref name="dst"/> block (the radar's current frame,
    /// at <paramref name="ds"/> texels a pixel: zrad.map is only the layout's name for it).
    /// </summary>
    public void StampInto(Image img, int ds, string dst, string sprite, string anchor)
    {
        if (layout.FindIn(dst, anchor) is not { } a || layout.Find(sprite) is not { } s || Sheet(s.Texture) is not { } sheet) return;
        var r = s.Label;
        var d = img.GetData();
        Blit(SheetBytes(s.Texture)!, sheet.GetWidth(), sheet.GetHeight(), ScaleOf(s.Texture), r.X, r.Y, r.W, r.H, d, img.GetWidth(), img.GetHeight(), ds, a.X, a.Y, keyed: true);
        img.SetData(img.GetWidth(), img.GetHeight(), false, Image.Format.Rgba8, d);
    }

    /// <summary>Uploads the textures redrawn since the last call.</summary>
    public void Commit()
    {
        foreach (var t in _targets.Values)
            if (t is { Dirty: true }) { t.Work.SetData(t.W, t.H, false, Image.Format.Rgba8, t.WorkBytes); t.Texture.Update(t.Work); t.Dirty = false; }
        if (System.Environment.GetEnvironmentVariable("I76_PIT_DUMP") is { } dir && Godot.Engine.GetProcessFrames() == 15)
        {
            foreach (var (name, t) in _targets) t?.Work.SavePng(System.IO.Path.Combine(dir, name + ".png"));
            foreach (var (name, s) in _sheets) s?.SavePng(System.IO.Path.Combine(dir, "src_" + name + ".png"));
        }
    }
}
