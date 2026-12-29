using System.Text.Json;
using Godot;

namespace I76.Game.Shell;

/// <summary>
/// Upscaled shell backgrounds under the frame (the modern look). None ship
/// with the port: HdAssets finds them (a folder or the HD Menu Pack zip), as shellbg&lt;record&gt;.webp, .png or .jpg (shellbg0N
/// also, below 10). shellbg.json there may give each its file and an affine
/// [ax, bx, ay, by]: image x = ax·frame x + bx, image y = ay·frame y + by, in
/// continuous coordinates of the 640x480 frame and the image
/// (tools/fit-shellbg.py fits it); without one the image's height is the
/// frame's and its middle the frame's middle. The picture is drawn so that
/// the frame's content lands on its own in it, and, wider than 4:3, fills the
/// window's width beside it. The frame over it is transparent wherever it
/// still shows the plain background.
///
/// The Nitro Pack's own backgrounds (the records that differ from the base
/// game's, or have no base number) are read from the nitro/ folder of the same
/// directory, shellbg&lt;Nitro record&gt;.webp and nitro/shellbg.json, keyed by
/// database.tvf's own numbers; the base files are not reused for them. A Nitro
/// record identical to a base one shows the base game's upscale; a redrawn one
/// (NitroShellMap.Redrawn) without its own shows its original pixels.
///
/// The Joe's Fish Shack pads differ from the Options Menu's (record 6) only
/// in their title, and two in their check boxes: one without its own upscale
/// borrows record 6's, the frame kept opaque where the two originals differ
/// (Shell.Kept), so only the title is the original's pixels.
///
/// The port's own changes to a background (ShellFrame.Edits: the host form's rules box, Play Options' copied check boxes)
/// are made to the upscale too, the same patches at its scale, since the frame is see-through over them.
///
/// With the widescreen menu pack (WideMenus) and a window wider than 4:3, the picture is the 4:3 page with that pack's sides beside
/// it (the layer that fills the window), its affine moved by the added width: the page itself, and so everything drawn over it,
/// lands where it did. A resize that wants another layer loads the page again.
/// </summary>
public partial class ShellBackdrop : Control
{
    private sealed record Entry(string Path, float Ax, float Bx, float Ay, float By);

    private readonly Dictionary<int, Entry> _entries = [];
    private readonly List<(int Record, long Edits, string? Layer, ImageTexture Texture, Entry Drawn)> _loaded = [];
    private const int Keep = 4;
    private Entry? _entry;
    /// <summary>The shown picture's entry as drawn: the record's, its affine moved by a wide page's added side.</summary>
    private Entry? _drawn43;
    /// <summary>The wide layer the window wanted when the shown picture was loaded (null: 4:3), whether or not the pack widened it.</summary>
    private string? _layer;
    private int _shownRecord;
    /// <summary>The edits the shown picture was made with (a resize loads it again with them).</summary>
    private IReadOnlyList<ShellFrame.BackgroundEdit>? _edits;
    private ImageTexture? _texture;
    private int _editsVersion = -1;
    private long _editsKey, _shownKey;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        TextureFilter = TextureFilterEnum.LinearWithMipmaps;
        Scan("");
        GetViewport().SizeChanged += Resized;
    }

    /// <summary>A window resize that wants another wide layer (or none) loads the shown page again.</summary>
    private void Resized()
    {
        if (_entry is not { } e || !WideMenus.Installed) return;
        if (WideMenus.LayerFor(GetViewportRect().Size)?.Name == _layer) return;
        (_texture, _drawn43, _layer) = Load(_shownRecord, e, _shownKey, _edits);
        QueueRedraw();
    }

    /// <summary>Folder of the Nitro Pack's own pictures, in the HD assets (<see cref="HdAssets"/>).</summary>
    public const string NitroSub = "nitro";

    private void Scan(string dir)
    {
        Scan(dir, 1);
        Scan(NitroSub + "/", -1);
    }

    /// <summary>Reads a folder's pictures: keys are the record numbers times <paramref name="sign"/> (Nitro's own are negative).</summary>
    private void Scan(string dir, int sign)
    {
        if (!HdAssets.Installed) return;
        var affine = new Dictionary<int, (string? File, float[]? A)>();
        var manifest = dir + "shellbg.json";
        if (HdAssets.Source?.Read(manifest) is { } mbytes)
        {
            try
            {
                using var doc = JsonDocument.Parse(mbytes);
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (!int.TryParse(p.Name, out int rec) || p.Value.ValueKind != JsonValueKind.Object) continue;
                    string? file = p.Value.TryGetProperty("file", out var f) ? f.GetString() : null;
                    float[]? a = p.Value.TryGetProperty("affine", out var af) && af.GetArrayLength() == 4
                        ? [.. af.EnumerateArray().Select(v => v.GetSingle())] : null;
                    affine[rec] = (file, a);
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                GD.PushWarning($"shell backgrounds: {manifest} unreadable ({e.Message})");
            }
        }
        for (int rec = 1; rec <= (sign > 0 ? 32 : 76); rec++)
        {
            affine.TryGetValue(rec, out var m);
            string? path = m.File is { } named && HdAssets.Source!.Exists(dir + named) ? dir + named : null;
            foreach (var stem in rec < 10 ? new[] { $"shellbg{rec}", $"shellbg0{rec}" } : [$"shellbg{rec}"])
                foreach (var ext in new[] { ".webp", ".png", ".jpg" })
                    path ??= HdAssets.Source!.Exists(dir + stem + ext) ? dir + stem + ext : null;
            if (path is null) continue;
            _entries[sign * rec] = m.A is [var ax, var bx, var ay, var by] ? new Entry(path, ax, bx, ay, by) : new Entry(path, float.NaN, 0, 0, 0);
        }
    }

    /// <summary>Joe's pads with record 6's art but for the title (8, 9, 32) and the check boxes (7, 10).</summary>
    private static readonly Dictionary<int, int> Borrows = new() { [7] = 6, [8] = 6, [9] = 6, [10] = 6, [32] = 6 };

    /// <summary>The record whose upscale this one shows: its own, else the one it borrows; 0 for none.</summary>
    public int Source(int record, int native = 0) =>
        !HdAssets.Enabled ? 0
        : native > 0 && _entries.ContainsKey(-native) ? -native
        : native > 0 && I76.Formats.Shell.NitroShellMap.Redrawn(native) ? 0   // Nitro's own art: its original pixels, not the base game's upscale
        : _entries.ContainsKey(record) ? record : Borrows.TryGetValue(record, out int b) && _entries.ContainsKey(b) ? b : 0;

    /// <summary>Whether there is an upscale for this background record.</summary>
    public bool Has(int record, int native = 0) => Source(record, native) != 0;

    /// <summary>
    /// Shows the record's upscale (or the one it borrows) with the frame's edits to its background made to it (<paramref name="version"/>
    /// changes with them), or nothing (0, or none there).
    /// </summary>
    public void Show(int record, int native = 0, IReadOnlyList<ShellFrame.BackgroundEdit>? edits = null, int version = 0)
    {
        record = Source(record, native);
        var e = _entries.GetValueOrDefault(record);
        if (version != _editsVersion) { _editsVersion = version; _editsKey = Key(edits); }
        _edits = edits;
        long key = e is null ? 0 : _editsKey;
        string? layer = e is null ? null : WideMenus.LayerFor(GetViewportRect().Size)?.Name;
        if (e == _entry && key == _shownKey && record == _shownRecord && layer == _layer) return;
        _entry = e;
        _shownKey = key;
        _shownRecord = record;
        (_texture, _drawn43, _layer) = e is null ? (null, null, null) : Load(record, e, key, edits);
        QueueRedraw();
    }

    /// <summary>A key for the edits (0 for none), to keep an edited upscale apart from the plain one.</summary>
    private static long Key(IReadOnlyList<ShellFrame.BackgroundEdit>? edits)
    {
        if (edits is not { Count: > 0 }) return 0;
        var h = new HashCode();
        foreach (var d in edits)
        {
            h.Add(d.From); h.Add(d.Sx); h.Add(d.Sy); h.Add(d.W); h.Add(d.H); h.Add(d.Dx); h.Add(d.Dy);
            if (d.Mask is { } m) foreach (bool b in m) h.Add(b);
        }
        return (long)edits.Count << 32 | (uint)h.ToHashCode();
    }

    /// <summary>The record's picture with the edits made to it (the 4:3 page, or with a window wider than 4:3 and the widescreen pack the wide page), the entry it is drawn by, and the layer the window wanted.</summary>
    private (ImageTexture?, Entry?, string?) Load(int record, Entry e, long key, IReadOnlyList<ShellFrame.BackgroundEdit>? edits)
    {
        var want = WideMenus.LayerFor(GetViewportRect().Size);
        int i = _loaded.FindIndex(l => l.Record == record && l.Edits == key && l.Layer == want?.Name);
        if (i >= 0)
        {
            var hit = _loaded[i];
            _loaded.RemoveAt(i);
            _loaded.Add(hit);
            return (hit.Texture, hit.Drawn, want?.Name);
        }
        var img = HdAssets.LoadImage(e.Path);
        if (img is null || img.IsEmpty()) { GD.PushWarning($"shell backgrounds: {e.Path} unreadable"); _entries.Remove(record); return (null, null, null); }
        var drawn = e;
        // the widescreen pack's sides beside the 4:3 page: the page's own affine moved by the added side (a picture with no affine
        // of its own is centred, which a wide page with equal sides also is)
        if (want is not null && WideMenus.Compose(record, img, want) is { } wide)
        {
            img = wide.Image;
            if (!float.IsNaN(e.Ax)) drawn = e with { Bx = e.Bx + wide.Side };
        }
        if (key != 0 && edits is not null) Edit(img, Fit(drawn, new Vector2(img.GetWidth(), img.GetHeight())), edits);
        img.GenerateMipmaps();
        var tex = ImageTexture.CreateFromImage(img);
        _loaded.Add((record, key, want?.Name, tex, drawn));
        if (_loaded.Count > Keep) _loaded.RemoveAt(0);
        return (tex, drawn, want?.Name);
    }

    /// <summary>The entry's affine for a picture of this size: its own, or the picture's height the frame's, centred.</summary>
    private static (float Ax, float Bx, float Ay, float By) Fit(Entry e, Vector2 tsz) =>
        float.IsNaN(e.Ax) ? (tsz.Y / ShellFrame.H, (tsz.X - ShellFrame.W * tsz.Y / ShellFrame.H) / 2, tsz.Y / ShellFrame.H, 0) : (e.Ax, e.Bx, e.Ay, e.By);

    /// <summary>
    /// The frame's edits to its background made to the upscale: each patch's texels laid at the same place in the picture,
    /// row by row from the top as the frame copies, masked by the frame pixel each texel falls in.
    /// </summary>
    private static void Edit(Image img, (float Ax, float Bx, float Ay, float By) f, IReadOnlyList<ShellFrame.BackgroundEdit> edits)
    {
        if (img.GetFormat() != Image.Format.Rgba8) img.Convert(Image.Format.Rgba8);
        int iw = img.GetWidth(), ih = img.GetHeight();
        var px = img.GetData();
        Edit(px, iw, ih, f, edits);
        img.SetData(iw, ih, false, Image.Format.Rgba8, px);
    }

    /// <summary>The same on a picture's RGBA8 texels, rows from the top.</summary>
    public static void Edit(byte[] px, int iw, int ih, (float Ax, float Bx, float Ay, float By) f, IReadOnlyList<ShellFrame.BackgroundEdit> edits)
    {
        var copies = new Dictionary<int, byte[]>();
        var wanted = edits.Where(d => d.From >= 0).Select(d => Math.Min(d.From, edits.Count)).ToHashSet();
        int X(float x) => (int)MathF.Round(f.Ax * x + f.Bx);
        int Y(float y) => (int)MathF.Round(f.Ay * y + f.By);
        for (int i = 0; i < edits.Count; i++)
        {
            if (wanted.Contains(i) && !copies.ContainsKey(i)) copies[i] = (byte[])px.Clone();
            var d = edits[i];
            var from = d.From < 0 ? px : copies[Math.Min(d.From, i)];
            int x0 = X(d.Dx), x1 = X(d.Dx + d.W), y0 = Y(d.Dy), y1 = Y(d.Dy + d.H);
            int ox = X(d.Sx) - x0, oy = Y(d.Sy) - y0;
            for (int ty = Math.Max(0, y0); ty < Math.Min(ih, y1); ty++)
            {
                int sy = ty + oy;
                if (sy < 0 || sy >= ih) continue;
                int r = Math.Clamp((int)MathF.Floor((ty + 0.5f - f.By) / f.Ay) - d.Dy, 0, d.H - 1);
                for (int tx = Math.Max(0, x0); tx < Math.Min(iw, x1); tx++)
                {
                    int sx = tx + ox;
                    if (sx < 0 || sx >= iw) continue;
                    if (d.Mask is { } m && !m[r * d.W + Math.Clamp((int)MathF.Floor((tx + 0.5f - f.Bx) / f.Ax) - d.Dx, 0, d.W - 1)]) continue;
                    int s4 = (sy * iw + sx) * 4, t4 = (ty * iw + tx) * 4;
                    px[t4] = from[s4]; px[t4 + 1] = from[s4 + 1]; px[t4 + 2] = from[s4 + 2]; px[t4 + 3] = from[s4 + 3];
                }
            }
        }
    }

    public override void _Draw()
    {
        if (_drawn43 is not { } e || _texture is null) return;
        var size = GetViewportRect().Size;
        float s = Mathf.Min(size.X / ShellFrame.W, size.Y / ShellFrame.H);
        var off = (size - new Vector2(ShellFrame.W, ShellFrame.H) * s) / 2;
        var tsz = _texture.GetSize();
        var (ax, bx, ay, by) = Fit(e, tsz);
        // the picture's own rectangle on screen
        var p0 = off + new Vector2(-bx / ax, -by / ay) * s;
        var p1 = off + new Vector2((tsz.X - bx) / ax, (tsz.Y - by) / ay) * s;
        // a fitted picture can fall a pixel or two short of the window's edge (or, 16:9 on a 16:9 window, of the 4:3
        // box's): the edge texels carried out to it, rather than a seam of the black behind
        float slackX = 0.02f * (p1.X - p0.X), slackY = 0.02f * (p1.Y - p0.Y);
        float x0 = p0.X > 0 && p0.X < slackX ? 0 : p0.X, y0 = p0.Y > 0 && p0.Y < slackY ? 0 : p0.Y;
        float x1 = p1.X < size.X && size.X - p1.X < slackX ? size.X : p1.X, y1 = p1.Y < size.Y && size.Y - p1.Y < slackY ? size.Y : p1.Y;
        var dest = new Rect2(x0, y0, x1 - x0, y1 - y0);
        // the same rectangle in texels: screen → frame → image
        Vector2 Tex(Vector2 q) { var f = (q - off) / s; return new Vector2(ax * f.X + bx, ay * f.Y + by); }
        var t0 = Tex(dest.Position);
        var t1 = Tex(dest.End);
        DrawTextureRectRegion(_texture, dest, new Rect2(t0, t1 - t0));
    }
}
