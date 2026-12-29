using Godot;

namespace I76.Game.Boot;

/// <summary>
/// I76_RENDER_CYCLE=N: every N frames the main view's 3D size, its MSAA and Motion Blur change to the next of a round, as a player
/// changing Graphic Detail or the window's size in play does, over and over: for finding what still reads a buffer, a texture or a
/// uniform set that went with the change (run it under Vulkan validation, in an export).
/// </summary>
public partial class RenderCycle : Node
{
    private static bool _added;
    private int _every, _frame, _k;

    public static void Install(SceneTree tree)
    {
        if (_added || !int.TryParse(System.Environment.GetEnvironmentVariable("I76_RENDER_CYCLE"), out int n) || n <= 0) return;
        _added = true;
        tree.Root.CallDeferred(Node.MethodName.AddChild, new RenderCycle { Name = "RenderCycle", ProcessMode = ProcessModeEnum.Always, _every = n });
    }

    public override void _Process(double delta)
    {
        if (++_frame % _every != 0) return;
        _k++;
        var root = GetTree().Root;
        root.Scaling3DScale = new[] { 1f, 1.5f, 0.8f, 1.25f, 1.1f }[_k % 5];
        if (_k % 3 == 0) root.Msaa3D = new[] { Viewport.Msaa.Msaa4X, Viewport.Msaa.Disabled, Viewport.Msaa.Msaa8X, Viewport.Msaa.Msaa2X }[_k / 3 % 4];
        if (_k % 4 == 0) I76.Game.Sim.MotionBlur.Setting = !I76.Game.Sim.MotionBlur.Setting;
        GD.Print($"render cycle: {root.Scaling3DScale:0.##}x, {root.Msaa3D}, motion blur {(I76.Game.Sim.MotionBlur.Setting ? "on" : "off")}");
    }
}
