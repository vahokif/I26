using Godot;
using I76.Game.Ui;

namespace I76.Game.Boot;

/// <summary>Opentrack Auto's word in a mission (docs/playing.md): no window pops up; a line says so when tracking has not begun.</summary>
public partial class Main
{
    /// <summary>Once a run: the line has been shown (or tracking was seen).</summary>
    private static bool _headTrackNoticed;

    /// <summary>
    /// Two seconds of the mission after its load (the game's clock: a pause or the briefing holds it): with Opentrack Auto and Head
    /// Tracking on and no poses arriving, one line at the bottom of the view saying what is missing. Once a run.
    /// </summary>
    private void ShowHeadTrackNotice()
    {
        if (_headTrackNoticed || _opt.Install is null || _editorMode) return;
        var s = I76.Game.Shell.ShellSettings.Load();
        if (!s.OpenTrackAuto || s.HeadTrack == HeadTrackMode.Off) return;
        GetTree().CreateTimer(2.0, processAlways: false).Timeout += () =>
        {
            if (!IsInsideTree() || _headTrackNoticed || _ended) return;
            _headTrackNoticed = true;
            if (I76.Game.OpenTrack.MissionNotice(s.OpenTrackAuto, s.HeadTrack, I76.Game.OpenTrackLauncher.State(s), I76.Game.OpenTrackLauncher.SetupReady(s)) is not { } text) return;
            GD.Print($"head tracking: {text.Replace('\n', ' ')}");
            AddChild(new CheckpointNotice { InstallDir = _opt.Install!, Faithful = _mode1997, Name = "HeadTrackNotice", Text = text, Hold = 4.0 });
        };
    }
}
