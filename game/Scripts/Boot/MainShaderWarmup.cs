using Godot;
using I76.Game.Ui;

namespace I76.Game.Boot;

/// <summary>
/// The first start's shader warm-up (ShaderWarmup): the arena built behind the boot screen as a mission behind its card, its effects
/// rehearsed, then run for a moment as in play, which compiles what the rehearsal's paused frames do not (the cockpit and its mirror,
/// the chase view, the tyre dust, the guns' fire in the world, the smoke layer's first frames), then dropped for the start-up.
/// </summary>
public partial class Main
{
    /// <summary>Frames in each view (the cockpit the mission starts in, then the chase view).</summary>
    private const int WarmupViewFrames = 20;
    /// <summary>Frames with no new pipeline asked for that end the warm-up (after both views).</summary>
    private const int WarmupQuietFrames = 20;
    /// <summary>The longest the views run (frames), whatever is still being asked for.</summary>
    private const int WarmupMaxFrames = 900;

    private async System.Threading.Tasks.Task FinishShaderWarmup(LoadingScreen loading)
    {
        // the card goes as before play (the boot screen still covers everything); the world runs with its sounds held and takes no keys
        loading.Visible = false;
        _loading = false;
        GetTree().Paused = false;
        long last = ShaderWarmup.Pipelines();
        int quiet = 0, frames = 0;
        bool chase = false;
        while (frames < WarmupMaxFrames)
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (!IsInsideTree()) return;
            frames++;
            if (!chase && frames >= WarmupViewFrames) { chase = true; SelectView(0xf); }
            long now = ShaderWarmup.Pipelines();
            quiet = now == last ? quiet + 1 : 0;
            last = now;
            if (chase && frames >= 2 * WarmupViewFrames && quiet >= WarmupQuietFrames) break;
        }
        ShaderWarmup.Done((int)last);
        // the arena goes with this scene; the next is the start as it would have been (the movies, the menu), under the same boot
        // screen, and lets the game's sounds go (held here since the build)
        GetTree().ReloadCurrentScene();
    }
}
