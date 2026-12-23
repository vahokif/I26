using System;
using System.Threading.Tasks;
using Godot;
using I76.Formats.Diagnostics;

namespace I76.Game.Boot;

/// <summary>
/// The game's crash reports (<see cref="CrashLog"/>, docs/playing.md "Logs and bug reports"): installed first thing at start. It keeps
/// the log's last lines (a logger beside Godot's file log), writes user://logs/crash-TIME.txt for an exception that ends the process
/// (AppDomain.UnhandledException: a thread of ours, an async void), a task's exception nobody looked at
/// (TaskScheduler.UnobservedTaskException), a fault the server's thread or a worker caught (<see cref="CrashLog.Report"/>), and an
/// exception Godot caught from a script (the first few, in the log as errors). Godot's own crash handler (a native crash) writes its
/// backtrace into godot.log. A marker says the session runs; the next start finds it if this one did not end cleanly and the main
/// menu says so (<see cref="Notice"/>). I76_CRASH_TEST=thread|task|main|native|server makes one, to check it (docs/dev-hooks.md).
/// </summary>
public static partial class CrashReport
{
    private static bool _installed;
    private static CrashLog? _log;
    private static int _mainThread = -1;

    /// <summary>The session before this one, when it closed unexpectedly or left a report (null otherwise, or once dismissed).</summary>
    public static CrashLog.Previous? Previous { get; set; }

    /// <summary>The network session as it was last seen on the main thread (host or client, the map, the protocol, the players).</summary>
    public static volatile string Network = "";
    /// <summary>The mission or arena being played, as the main thread last set it.</summary>
    public static volatile string Mission = "";

    /// <summary>The log folder, as the player's system names it.</summary>
    public static string Folder => _log?.Dir ?? ProjectSettings.GlobalizePath(LogFile.LogDir);

    public static void Install(SceneTree tree)
    {
        if (_installed) return;
        _installed = true;
        try
        {
            var log = new CrashLog(ProjectSettings.GlobalizePath(LogFile.LogDir), System.Environment.ProcessId, CrashLog.ThisProcessStart())
            {
                Session = () =>
                {
                    string net = Network, mission = Mission;
                    return (mission.Length > 0 ? $"playing {mission}" : "in the menus") + (net.Length > 0 ? "\n" + net : ", offline");
                },
            };
            _log = log;
            _mainThread = System.Environment.CurrentManagedThreadId;
            CrashLog.Current = log;
            OS.AddLogger(new Tap(log));
            AppDomain.CurrentDomain.UnhandledException += (_, a) =>
            {
                var path = log.Write($"unhandled exception on thread \"{System.Threading.Thread.CurrentThread.Name ?? "unnamed"}\"", a.ExceptionObject as Exception,
                    fatal: a.IsTerminating, detail: a.ExceptionObject is Exception ? null : $"exception object: {a.ExceptionObject}");
                // an error line flushes Godot's file log, so the lines before it are in godot.log too
                string what = a.ExceptionObject is Exception ex ? $"{ex.GetType().FullName}: {ex.Message}" : $"{a.ExceptionObject}";
                try { GD.PrintErr($"I26: unhandled exception, crash report {path ?? "not written"}: {what.ReplaceLineEndings(" ")}"); } catch (Exception) { }
            };
            TaskScheduler.UnobservedTaskException += (_, a) =>
            {
                a.SetObserved();
                var path = log.Write("a background task's exception that nothing looked at", a.Exception, fatal: false);
                if (path is not null) try { GD.PrintErr($"I26: unobserved task exception, report {path}: {a.Exception?.GetBaseException().Message}"); } catch (Exception) { }
            };
            Previous = log.Begin();
            Task.Run(() => log.CleanOldLogs());   // before a player attaches one to a public issue
            tree.Root.CallDeferred(Node.MethodName.AddChild, new CleanExit { Name = "CrashReportExit" });
        }
        catch (Exception e) { GD.PrintErr($"crash reports off: {e.Message}"); }
    }

    /// <summary>The log's header (its first lines): the build, the machine, the renderer and the settings that matter most in a report.</summary>
    public static void PrintHeader(I76.Game.Shell.ShellSettings s, bool look1997Forced)
    {
        string header;
        try
        {
            var drv = OS.GetVideoAdapterDriverInfo();
            string driver = drv.Length > 1 ? $"{drv[0]} {drv[1]}" : drv.Length == 1 ? drv[0] : "unknown";
            var godot = Engine.GetVersionInfo();
            header = string.Join("\n",
                $"=== I26 {BuildInfo.Version}, network protocol {I76.Net.Protocol.Version}, started {DateTime.Now:yyyy-MM-ddTHH:mm:sszzz} ===",
                $"os: {OS.GetName()} {OS.GetVersion()} ({Engine.GetArchitectureName()}), {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, Godot {godot["string"]}",
                $"gpu: {RenderingServer.GetVideoAdapterName()} ({RenderingServer.GetVideoAdapterVendor()}), driver {driver}",
                $"renderer: {RenderBackend.Method}, {RenderingServer.GetCurrentRenderingDriverName()} {RenderingServer.GetVideoAdapterApiVersion()} (setting {s.Renderer})",
                $"look: {(s.Look1997 || look1997Forced ? "1997" : "modern")}{(look1997Forced ? " (--1997)" : "")}, Smooth Terrain {(s.SmoothTerrain ? "on" : "off")} (hosting {(s.HostSmoothTerrain ? "on" : "off")})",
                $"log: {Folder}");
        }
        catch (Exception e) { header = $"=== {BuildInfo.Line}, started {DateTime.Now:yyyy-MM-ddTHH:mm:sszzz} === (header: {e.Message})"; }
        if (_log is not null) _log.Header = header;
        GD.Print(header);
    }

    /// <summary>The main menu's line about the last session (null for none).</summary>
    public static string? NoticeText => Previous is not { } p ? null
        : (p.Crashed ? "I26 closed unexpectedly last time." : "I26 recorded an error last time.")
          + $" The log is in {Folder}" + (p.Report is { } r ? $" (crash report {System.IO.Path.GetFileName(r)})" : p.Log is { } l ? $" ({System.IO.Path.GetFileName(l)})" : "")
          + ".";

    /// <summary>The notice for the main menu's corner: the line, a button that starts a GitHub issue from the report (<see cref="IssueReport"/>), one that opens the folder and one that dismisses it.</summary>
    public static Control? Notice()
    {
        if (NoticeText is not { } text) return null;
        var box = new PanelContainer { Name = "CrashNotice", MouseFilter = Control.MouseFilterEnum.Stop };
        box.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide, Control.LayoutPresetMode.Minsize);
        box.OffsetLeft = 8; box.OffsetRight = -8; box.OffsetTop = 8;
        var row = new HBoxContainer();
        box.AddChild(row);
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        label.AddThemeFontSizeOverride("font_size", 13);
        row.AddChild(label);
        if (Previous is { } p && IssueReport.From(p) is { } issue)
        {
            var send = new Button { Text = "Report on GitHub", FocusMode = Control.FocusModeEnum.None };
            send.Pressed += () =>
            {
                DisplayServer.ClipboardSet(issue.Full);
                bool copied = DisplayServer.ClipboardGet().StartsWith("<details>", StringComparison.Ordinal);   // a system may refuse it (Wayland, without a click of the player's)
                string how = copied ? "paste the full report into it (Ctrl+V, it is on your clipboard)"
                    : $"drag {System.IO.Path.GetFileName(p.Report ?? p.Log)} into it from the logs folder (Open folder)";
                var err = OS.ShellOpen(issue.Url());
                label.Text = err == Error.Ok
                    ? $"A new issue is open in your browser: {how}, check it and submit it. The issue is public; names, addresses and chat are taken out of the log."
                    : $"The browser could not be opened ({err}). Start an issue at {IssueReport.NewIssue}, then {how}.";
            };
            row.AddChild(send);
        }
        var open = new Button { Text = "Open folder", FocusMode = Control.FocusModeEnum.None };
        open.Pressed += () => OS.ShellOpen(Folder);
        row.AddChild(open);
        var close = new Button { Text = "Dismiss", FocusMode = Control.FocusModeEnum.None };
        close.Pressed += () => { Previous = null; box.QueueFree(); };
        row.AddChild(close);
        return box;
    }

    /// <summary>I76_CRASH_TEST: one fault of the kind named, a few seconds in (thread, task, main, native, server).</summary>
    public static void Test(Node anywhere)
    {
        if (System.Environment.GetEnvironmentVariable("I76_CRASH_TEST") is not { Length: > 0 } kind) return;
        anywhere.GetTree().CreateTimer(3).Timeout += () =>
        {
            GD.Print($"I76_CRASH_TEST: {kind}");
            switch (kind)
            {
                case "thread": new System.Threading.Thread(() => throw new InvalidOperationException("I76_CRASH_TEST thread")) { Name = "crash test" }.Start(); break;
                case "task":
                    Task.Run(() => throw new InvalidOperationException("I76_CRASH_TEST task"));
                    anywhere.GetTree().CreateTimer(1).Timeout += () => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); };
                    break;
                case "main": throw new InvalidOperationException("I76_CRASH_TEST main");
                case "native": OS.Crash("I76_CRASH_TEST native"); break;
                case "server": CrashLog.Report("I76_CRASH_TEST server", new InvalidOperationException("I76_CRASH_TEST server")); break;
            }
        };
    }

    /// <summary>Under the root, outside the scene: it leaves the tree only when the SceneTree is finalized, on any quit.</summary>
    private partial class CleanExit : Node
    {
        public override void _ExitTree() => _log?.End();
    }

    /// <summary>The log's lines into the report's memory; and an exception Godot caught from a script (an error whose text is a .NET stack) is reported.</summary>
    private partial class Tap(CrashLog log) : Logger
    {
        public override void _LogMessage(string message, bool error) => log.Line(message);

        public override void _LogError(string function, string file, int line, string code, string rationale, bool editorNotify, int errorType,
            Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
        {
            string text = rationale.Length > 0 ? rationale : code;
            log.Line($"{(errorType == 1 ? "WARNING" : "ERROR")}: {text}\n   at: {function} ({file}:{line})");
            // on the main thread only: an exception that ends the process is reported by the handler above (Godot logs it too, from that thread)
            if (errorType != 1 && System.Environment.CurrentManagedThreadId == _mainThread && IsManagedException(text))
                log.Write("an exception a script threw, which Godot logged", null, fatal: false, detail: "\nexception:\n" + text);
        }
    }

    /// <summary>An error that is a .NET exception's text ("System.X: message\n   at ..."), as Godot logs an exception a C# callback threw.</summary>
    public static bool IsManagedException(string text) =>
        text.Contains("Exception", StringComparison.Ordinal) && text.Contains("\n   at ", StringComparison.Ordinal);
}
