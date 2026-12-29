using Godot;

namespace I76.Game.Boot;

/// <summary>
/// Graphic Detail's Render Scale: the 3D view drawn at 100, 150 or 200 % of the window's size in each direction and scaled back down
/// (supersampling; the viewport's 3D scaling), a cleaner picture for a GPU with room to spare. The 2D layers (the HUD, the menus) are
/// not scaled. 100 % is the engine's own, as before. Also the Anti-Aliasing row's 8x step (4x on the Compatibility renderer, which may lack it).
/// Over 100 % the scale is held down to what the view's buffers may take: by default no more than a 3840x2160 view
/// (<see cref="Capped(float, Vector2I)"/>); [port] render_scale_cap may hold it by the card's video memory instead, or not at all.
/// </summary>
public static class RenderScale
{
    /// <summary>Percent, per choice; the first is the default.</summary>
    public static readonly int[] Percents = [100, 150, 200];
    public static readonly string[] Names = ["100%", "150%", "200%"];

    /// <summary>The choice for a shell.cfg [port] render_scale value (percent); anything not offered is 100.</summary>
    public static int Parse(int? percent) => percent is { } p && System.Array.IndexOf(Percents, p) is var i and >= 0 ? i : 0;

    public static float Scale(int choice) => Percents[System.Math.Clamp(choice, 0, Percents.Length - 1)] / 100f;

    /// <summary>The Anti-Aliasing row's choices: Off, 2x, 4x (the original's) and the port's 8x.</summary>
    public static readonly string[] AntiAliasing = ["Off", "2x", "4x", "8x"];

    /// <summary>The engine's MSAA for a row's choice; 8x is 4x where the renderer has no 8x (Compatibility, where it may be missing).</summary>
    public static Viewport.Msaa Msaa(int choice, bool compatibility) => choice switch
    {
        <= 0 => Viewport.Msaa.Disabled,
        1 => Viewport.Msaa.Msaa2X,
        2 => Viewport.Msaa.Msaa4X,
        _ => compatibility ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Msaa8X,
    };

    /// <summary>Samples a pixel of <paramref name="msaa"/>: 1 without it.</summary>
    public static int Samples(Viewport.Msaa msaa) => msaa switch
    {
        Viewport.Msaa.Msaa2X => 2,
        Viewport.Msaa.Msaa4X => 4,
        Viewport.Msaa.Msaa8X => 8,
        _ => 1,
    };

    /// <summary>
    /// The most pixels the supersampled 3D view is drawn at (a 3840x2160 frame): 200 % of a 4K desktop is 7680x4320, whose buffers
    /// (with 8x Anti-Aliasing well over the memory of most GPUs) the renderer could not make; the chosen scale is lowered to fit.
    /// The default rule, and the "auto" cap's where the card's memory is not known.
    /// </summary>
    public const long MaxPixels = 3840L * 2160;

    /// <summary>The scale drawn for <paramref name="scale"/> on a window of <paramref name="size"/>: no more than <see cref="MaxPixels"/>, never under 100 %.</summary>
    public static float Capped(float scale, Vector2I size)
    {
        long px = (long)size.X * size.Y;
        if (px <= 0 || scale <= 1f) return System.Math.Max(1f, scale);
        return System.Math.Clamp(System.MathF.Sqrt(MaxPixels / (float)px), 1f, scale);
    }

    /// <summary>
    /// Bytes the Forward+ renderer's 3D buffers take for a pixel drawn, whatever the multisampling: the resolved colour (half-float
    /// RGBA), depth and its copy, normal-roughness, and the glow and exposure chains at half size and down. Measured from the engine's
    /// own video memory figure at 100 and 200 % (T05 at 3440x1440; the estimate within about 5 %, on the high side).
    /// </summary>
    public const double ResolvedBytes = 30;
    /// <summary>Bytes a sample of a multisampled pixel takes (colour, depth-stencil, normal-roughness, each per sample), with MSAA on.</summary>
    public const double SampleBytes = 17;
    /// <summary>Bytes a window pixel takes when the 3D view is scaled to it (the scaled result).</summary>
    public const double WindowBytes = 16;

    /// <summary>The 3D view's buffers for a window of <paramref name="size"/> drawn at <paramref name="scale"/> with <paramref name="samples"/> samples a pixel, in bytes.</summary>
    public static long TargetBytes(Vector2I size, float scale, int samples)
    {
        double window = (double)System.Math.Max(0, size.X) * System.Math.Max(0, size.Y);
        double perPixel = ResolvedBytes + (samples > 1 ? SampleBytes * samples : 0);
        return (long)(window * scale * scale * perPixel + (scale != 1f ? window * WindowBytes : 0));
    }

    /// <summary>
    /// Of the card's video memory, the share the whole game may take (its textures and meshes, which the engine counts, and the 3D
    /// view's buffers); the rest is left to the desktop, other programs and the driver.
    /// </summary>
    public const double MemoryShare = 0.75;

    /// <summary>[port] render_scale_cap's "auto": held by the card's video memory (<see cref="Budget"/>).</summary>
    public const int Auto = -1;

    /// <summary>
    /// What the 3D view's buffers may take, in bytes, or null where it is not known (the 3840x2160 rule then): <paramref name="capMb"/>
    /// MiB when above 0 ([port] render_scale_cap), else (auto) <see cref="MemoryShare"/> of the card's <paramref name="totalMb"/> less
    /// what the engine already holds besides the view (<paramref name="usedBytes"/>, the engine's video memory, less
    /// <paramref name="viewBytes"/>, the view's buffers now). Never under none.
    /// </summary>
    public static long? Budget(int? capMb, long? totalMb, long usedBytes, long viewBytes)
    {
        if (capMb is > 0) return (long)capMb.Value << 20;
        if (totalMb is not > 0) return null;
        long others = System.Math.Max(0, usedBytes - viewBytes);
        return System.Math.Max(0, (long)(totalMb.Value * MemoryShare * 1048576) - others);
    }

    /// <summary>
    /// The scale drawn for <paramref name="scale"/> on a window of <paramref name="size"/> with <paramref name="samples"/> samples a
    /// pixel, the view's buffers to fit <paramref name="budget"/> bytes: lowered to the whole percent that fits, never under 100 %.
    /// </summary>
    public static float Capped(float scale, Vector2I size, int samples, long budget)
    {
        if (scale <= 1f) return System.Math.Max(1f, scale);
        if (size.X <= 0 || size.Y <= 0 || TargetBytes(size, scale, samples) <= budget) return scale;
        double window = (double)size.X * size.Y;
        double perPixel = ResolvedBytes + (samples > 1 ? SampleBytes * samples : 0);
        double fit = System.Math.Sqrt(System.Math.Max(0, budget - window * WindowBytes) / (window * perPixel));
        return System.Math.Clamp((float)(System.Math.Floor(fit * 100) / 100), 1f, scale);
    }

    /// <summary>
    /// [port] render_scale_cap: null (the key absent, or "4k": no more than a 3840x2160 view, the default), <see cref="Auto"/> ("auto":
    /// by the card's video memory), 0 ("off": no cap) or a number of MiB the view's buffers may take.
    /// </summary>
    public static int? ParseCap(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "off" => 0,
        "auto" => Auto,
        { } w when int.TryParse(w, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int mb) && mb > 0 => mb,
        _ => null,
    };

    /// <summary>The word stored for <see cref="ParseCap"/>'s value.</summary>
    public static string CapWord(int? cap) => cap switch
    {
        null => "4k",
        Auto => "auto",
        0 => "off",
        _ => cap.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The row's value for a choice: its name, or where the cap holds the choice lower the scale drawn ("held 129%"; the pads' value
    /// column has room for no more).
    /// </summary>
    public static string Label(int choice) => Label(choice, _choice, _held);

    /// <summary><see cref="Label(int)"/> for the player's <paramref name="chosen"/> step drawn at <paramref name="held"/> percent (null: as chosen).</summary>
    public static string Label(int choice, int chosen, int? held)
    {
        int c = System.Math.Clamp(choice, 0, Names.Length - 1);
        return held is { } h && c == chosen && h < Percents[c] ? $"held {h}%" : Names[c];
    }

    /// <summary>The row's values as <see cref="Label(int)"/> words them now (the Esc menu's list; the same array, its words changed as the cap changes).</summary>
    public static readonly string[] Shown = (string[])Names.Clone();

    /// <summary>The scale drawn now, in percent, when a render_scale_cap other than the default holds the player's choice lower; else null.</summary>
    public static int? Held => _held;

    private static int _choice, _samples = 1;
    private static int? _cap, _held;
    private static long _viewBytes, _verifiedBytes;
    private static bool _watching;
    private static int _drawnFrames;

    /// <summary>A start that does not get to draw a frame at a supersampled scale over the default cap leaves this behind: the next start draws at 100 %.</summary>
    private const string CheckFile = "user://render_scale.check";
    /// <summary>Frames drawn at a new supersampled scale before it counts as one the card can draw.</summary>
    private const int CheckFrames = 30;

    /// <summary>Sets the main window's 3D scale, live (and again as the window's size changes).</summary>
    public static void Apply(I76.Game.Shell.ShellSettings s)
    {
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }) return;
        if (!_watching)
        {
            _watching = true;
            Recover(s);
            root.SizeChanged += () => Set(root);
            RenderingServer.FramePostDraw += Drawn;
        }
        _choice = s.RenderScale;
        _samples = Samples(Msaa(s.Graphics[0x8], RenderBackend.Compatibility));
        _cap = s.RenderScaleCap;
        Set(root);
    }

    /// <summary>The cap again, the mission's textures loaded: what they hold is known now (the "auto" cap).</summary>
    public static void Refresh()
    {
        if (_watching && _cap == Auto && Engine.GetMainLoop() is SceneTree { Root: { } root }) Set(root);
    }

    private static void Set(Window root)
    {
        float scale = Scale(_choice);
        float drawn = scale;
        if (_cap is null) drawn = Capped(scale, root.Size);
        else if (_cap != 0 && scale > 1f)
        {
            long used = _cap == Auto ? (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed) : 0;
            drawn = Budget(_cap, _cap == Auto ? RenderBackend.VideoMemoryMb : null, used, _viewBytes) is { } budget
                ? Capped(scale, root.Size, _samples, budget)
                : Capped(scale, root.Size);
        }
        // the row says so only under a cap the player set; the default rule's hold is shown as before, by the choice's name
        int? held = _cap is not null && drawn < scale ? (int)System.MathF.Round(drawn * 100) : null;
        if (held != _held && held is { } h) GD.Print($"render scale: {Percents[System.Math.Clamp(_choice, 0, Percents.Length - 1)]} % held at {h} % ({root.Size.X}x{root.Size.Y}, {_samples} samples, cap {CapWord(_cap)})");
        _held = held;
        for (int i = 0; i < Shown.Length; i++) Shown[i] = Label(i);
        root.Scaling3DMode = Viewport.Scaling3DModeEnum.Bilinear;
        root.Scaling3DScale = drawn;
        long before = _viewBytes;
        _viewBytes = TargetBytes(root.Size, drawn, _samples);
        // past the default rule's 3840x2160 the card may not make the buffers: armed until it has drawn with them
        if (_cap is not null && drawn > 1f && _viewBytes > _verifiedBytes && _viewBytes != before && (long)(root.Size.X * drawn) * (long)(root.Size.Y * drawn) > MaxPixels) Arm(drawn);
    }

    /// <summary>A supersampled view larger than any drawn yet this start: the check file says so until <see cref="CheckFrames"/> frames are drawn with it.</summary>
    private static void Arm(float scale)
    {
        _drawnFrames = 0;
        using var f = Godot.FileAccess.Open(CheckFile, Godot.FileAccess.ModeFlags.Write);
        f?.StoreString(((int)System.MathF.Round(scale * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Drawn()
    {
        if (_viewBytes <= _verifiedBytes || ++_drawnFrames < CheckFrames) return;
        _verifiedBytes = _viewBytes;
        if (Godot.FileAccess.FileExists(CheckFile)) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(CheckFile));
    }

    /// <summary>
    /// The last start set a supersampled view past 3840x2160 (a cap other than the default) and ended before it drew (the card could
    /// not make the view's buffers): this start draws at 100 % and saves it, so a scale the card cannot draw is not kept for every start.
    /// </summary>
    private static void Recover(I76.Game.Shell.ShellSettings s)
    {
        if (!Godot.FileAccess.FileExists(CheckFile)) return;
        string was = Godot.FileAccess.GetFileAsString(CheckFile).Trim();
        DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(CheckFile));
        if (Scale(s.RenderScale) <= 1f) return;
        GD.PrintErr($"render scale: the last start ended before it drew at {was} %: Render Scale is 100 % again");
        var saved = I76.Game.Shell.ShellSettings.Load();
        saved.RenderScale = s.RenderScale = 0;
        saved.Save();
    }
}
