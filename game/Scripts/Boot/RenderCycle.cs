using Godot;

namespace I76.Game.Boot;

/// <summary>
/// I76_RENDER_CYCLE=N[,WHAT...]: every N frames the picture's settings change to the next of a round, as a player changing Graphic Detail or
/// the window's size in play does, over and over: for finding what still reads a buffer, a texture or a uniform set that went with the
/// change, in an export under Vulkan validation. WHAT: scale (the 3D size), msaa (4x, off, 8x, 2x) or msaa4 (4x and off: all software
/// Vulkan has), window (the window's size), blur (Motion Blur); all but msaa4 without it. What it finds can hang a graphics driver: it runs
/// on software Vulkan (lavapipe) only, and says so and does nothing elsewhere.
/// </summary>
public partial class RenderCycle : Node
{
    private static bool _added;
    private int _every, _frame, _k;
    private HashSet<string> _what = [];
    private Vector2I _size;

    public static void Install(SceneTree tree)
    {
        if (_added || System.Environment.GetEnvironmentVariable("I76_RENDER_CYCLE") is not { Length: > 0 } v) return;
        var parts = v.Split(',');
        if (!int.TryParse(parts[0], out int n) || n <= 0) return;
        _added = true;
        string gpu = RenderingServer.GetVideoAdapterName();
        if (!gpu.Contains("llvmpipe", System.StringComparison.OrdinalIgnoreCase)) { GD.PrintErr($"I76_RENDER_CYCLE: software Vulkan (llvmpipe) only, not on {gpu}: what it looks for can hang a GPU"); return; }
        tree.Root.CallDeferred(Node.MethodName.AddChild, new RenderCycle { Name = "RenderCycle", ProcessMode = ProcessModeEnum.Always, _every = n,
            _what = parts.Length > 1 ? [.. parts[1..]] : ["scale", "msaa", "window", "blur"] });
    }

    public override void _Process(double delta)
    {
        if (++_frame % _every != 0) return;
        var root = GetTree().Root;
        if (_k++ == 0) _size = root.Size;
        if (_what.Contains("scale")) root.Scaling3DScale = new[] { 1f, 1.5f, 0.8f, 1.25f, 1.1f }[_k % 5];
        if (_what.Contains("window")) root.Size = (Vector2I)((Vector2)_size * new[] { 1f, 0.8f, 0.9f, 0.7f }[_k % 4]);
        if (_what.Contains("msaa4")) root.Msaa3D = _k % 2 == 0 ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Disabled;
        else if (_what.Contains("msaa") && _k % 3 == 0) root.Msaa3D = new[] { Viewport.Msaa.Msaa4X, Viewport.Msaa.Disabled, Viewport.Msaa.Msaa8X, Viewport.Msaa.Msaa2X }[_k / 3 % 4];
        if (_what.Contains("blur") && _k % 4 == 0) I76.Game.Sim.MotionBlur.Setting = !I76.Game.Sim.MotionBlur.Setting;
        GD.Print($"render cycle: window {root.Size.X}x{root.Size.Y}, {root.Scaling3DScale:0.##}x, {root.Msaa3D}, motion blur {(I76.Game.Sim.MotionBlur.Setting ? "on" : "off")}");
    }
}
