using I76.Game;
using Xunit;
using Os = I76.Game.OpenTrack.Os;

namespace I76.Game.Tests;

/// <summary>Starting opentrack from the menus: where it is looked for, the row's state, when a mission starts it and the profile the game writes.</summary>
public class OpenTrackTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] vars) =>
        k => vars.FirstOrDefault(v => v.Key == k).Value;

    private static Func<string, bool> Files(params string[] paths) =>
        p => paths.Contains(p.Replace('\\', '/'), StringComparer.Ordinal);

    [Fact] public void WindowsLooksInProgramFilesBothKindsThenPerUserThenPath()
    {
        var env = Env(("ProgramFiles(x86)", "C:/PF86"), ("ProgramFiles", "C:/PF"), ("LOCALAPPDATA", "C:/U/AppData/Local"), ("PATH", "C:/tools"));
        var c = OpenTrack.Candidates("", Os.Windows, env, "C:/U").Select(p => p.Replace('\\', '/')).ToList();
        Assert.Equal(["C:/PF86/opentrack/opentrack.exe", "C:/PF/opentrack/opentrack.exe", "C:/U/AppData/Local/Programs/opentrack/opentrack.exe", "C:/tools/opentrack.exe"], c);
        Assert.Equal("C:/PF/opentrack/opentrack.exe", OpenTrack.Find("", Os.Windows, env, "C:/U", Files("C:/PF/opentrack/opentrack.exe"))?.Replace('\\', '/'));
        Assert.Null(OpenTrack.Find("", Os.Windows, env, "C:/U", Files()));                       // not installed: nothing, quietly
    }

    [Fact] public void TheConfiguredPathComesFirstAsAProgramAFolderOrAnApp()
    {
        var env = Env(("ProgramFiles(x86)", "C:/PF86"));
        Assert.Equal("D:/ot/opentrack.exe",
            OpenTrack.Find("D:/ot", Os.Windows, env, "C:/U", Files("D:/ot/opentrack.exe", "C:/PF86/opentrack/opentrack.exe"))?.Replace('\\', '/'));
        Assert.Equal("D:/x/ot.exe", OpenTrack.Find("D:/x/ot.exe", Os.Windows, env, "C:/U", Files("D:/x/ot.exe"))?.Replace('\\', '/'));
        Assert.Equal("/Users/u/Apps/opentrack.app/Contents/MacOS/opentrack",
            OpenTrack.Find("/Users/u/Apps/opentrack.app", Os.MacOS, Env(), "/Users/u", Files("/Users/u/Apps/opentrack.app/Contents/MacOS/opentrack"))?.Replace('\\', '/'));
        // a configured path that is not there falls back to the usual places
        Assert.Equal("C:/PF86/opentrack/opentrack.exe",
            OpenTrack.Find("D:/gone", Os.Windows, env, "C:/U", Files("C:/PF86/opentrack/opentrack.exe"))?.Replace('\\', '/'));
    }

    [Fact] public void MacLooksInApplicationsThenPath()
    {
        var c = OpenTrack.Candidates("", Os.MacOS, Env(("PATH", "/opt/homebrew/bin")), "/Users/u").Select(p => p.Replace('\\', '/')).ToList();
        Assert.Equal(["/Applications/opentrack.app/Contents/MacOS/opentrack", "/Users/u/Applications/opentrack.app/Contents/MacOS/opentrack",
            "/opt/homebrew/bin/opentrack"], c);
    }

    [Fact] public void LinuxLooksOnPathThenTheUsualPlaces()
    {
        var c = OpenTrack.Candidates("", Os.Linux, Env(("PATH", "/usr/bin:/users/u/bin")), "/users/u").Select(p => p.Replace('\\', '/')).ToList();
        Assert.Equal(["/usr/bin/opentrack", "/users/u/bin/opentrack", "/usr/local/bin/opentrack", "/usr/bin/opentrack", "/opt/opentrack/bin/opentrack",
            "/users/u/.local/bin/opentrack"], c);
        Assert.DoesNotContain(c, p => p.EndsWith(".exe"));
    }

    [Theory]
    [InlineData(false, false, false, OpenTrackState.NotInstalled, "Missing")]
    [InlineData(true, false, false, OpenTrackState.Stopped, "Stopped")]
    [InlineData(true, true, false, OpenTrackState.Running, "Running")]
    [InlineData(false, true, false, OpenTrackState.Running, "Running")]      // running from somewhere the game does not look
    [InlineData(true, true, true, OpenTrackState.Receiving, "Tracking")]
    [InlineData(false, false, true, OpenTrackState.Receiving, "Tracking")]  // a tracker on another machine
    public void TheRowsStateIsReceivingThenRunningThenFound(bool found, bool running, bool receiving, OpenTrackState want, string label)
    {
        Assert.Equal(want, OpenTrack.StateOf(found, running, receiving));
        Assert.Equal(label, OpenTrack.Label(want));
    }

    [Fact] public void AMissionStartsOpentrackOnlyWhenAskedTrackingIsOnAndItIsStopped()
    {
        Assert.True(OpenTrack.ShouldAutoStart(true, HeadTrackMode.Analog, OpenTrackState.Stopped));
        Assert.True(OpenTrack.ShouldAutoStart(true, HeadTrackMode.Digital, OpenTrackState.Stopped));
        Assert.False(OpenTrack.ShouldAutoStart(false, HeadTrackMode.Analog, OpenTrackState.Stopped));      // Opentrack Auto off
        Assert.False(OpenTrack.ShouldAutoStart(true, HeadTrackMode.Off, OpenTrackState.Stopped));          // Head Tracking off
        Assert.False(OpenTrack.ShouldAutoStart(true, HeadTrackMode.Analog, OpenTrackState.Running));       // the player's own runs
        Assert.False(OpenTrack.ShouldAutoStart(true, HeadTrackMode.Analog, OpenTrackState.Receiving));     // poses already come
        Assert.False(OpenTrack.ShouldAutoStart(true, HeadTrackMode.Analog, OpenTrackState.NotInstalled));
    }

    [Fact] public void TheProfileFolderIsDocumentsOrPortableOrLinuxsConfig()
    {
        Func<string, bool> dirs(params string[] d) => p => d.Contains(p.Replace('\\', '/'));
        Assert.Equal("C:/U/Documents/opentrack-2.3", OpenTrack.ProfileDir(Os.Windows, "C:/PF86/opentrack/opentrack.exe", "C:/U/Documents", "",
            dirs("C:/U/Documents/opentrack-2.3"), Files())?.Replace('\\', '/'));
        Assert.Equal("D:/ot/ini", OpenTrack.ProfileDir(Os.Windows, "D:/ot/opentrack.exe", "C:/U/Documents", "",
            dirs("C:/U/Documents/opentrack-2.3", "D:/ot/ini"), Files("D:/ot/portable.txt"))?.Replace('\\', '/'));
        Assert.Equal("/users/u/.config/opentrack-2.3", OpenTrack.ProfileDir(Os.Linux, null, "/users/u/Documents", "/users/u/.config",
            dirs("/users/u/.config/opentrack-2.3"), Files())?.Replace('\\', '/'));
        Assert.Null(OpenTrack.ProfileDir(Os.MacOS, null, "/Users/u/Documents", "/Users/u/.config", dirs(), Files()));   // never run: none yet
    }

    [Fact] public void TheProfileIsTheWebcamTrackerSendingUdpHereInTheTray()
    {
        string text = OpenTrack.ProfileText(4242);
        Assert.Contains("[modules]\ntracker-dll=neuralnet\nprotocol-dll=udp\n", text);
        Assert.Contains("[udp-proto]\nip1=127\nip2=0\nip3=0\nip4=1\nport=4242\n", text);
        Assert.Contains("[opentrack-ui]\nuse-system-tray=true\nstart-in-tray=true\n", text);   // main_settings' keys: no window from the start
        Assert.Contains("port=5555", OpenTrack.ProfileText(5555));
        Assert.Null(OpenTrack.WithTray(text));                                                     // nothing to add to the game's own
    }

    [Fact] public void AProfileThereKeepsEveryLineAndGetsOnlyTheMissingTrayKeys()
    {
        string dir = Path.Combine(Path.GetTempPath(), "i26-opentrack-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(OpenTrack.WriteResult.NoFolder, OpenTrack.WriteProfile(dir, 4242));
        Assert.Equal(OpenTrack.WriteResult.NoFolder, OpenTrack.WriteProfile(null, 4242));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, OpenTrack.ProfileName);
        try
        {
            Assert.False(OpenTrack.ProfileReady(dir));
            Assert.Equal(OpenTrack.WriteResult.Written, OpenTrack.WriteProfile(dir, 4242));
            Assert.Equal(OpenTrack.ProfileText(4242), File.ReadAllText(path));
            Assert.True(OpenTrack.ProfileReady(dir));
            Assert.Equal(OpenTrack.WriteResult.Ready, OpenTrack.WriteProfile(dir, 5555));            // never written over
            Assert.Contains("port=4242", File.ReadAllText(path));

            // a profile the player tuned (a camera, offsets; Windows line ends): the keys added to its [opentrack-ui], all else kept
            string own = "[modules]\r\ntracker-dll=neuralnet\r\nprotocol-dll=udp\r\n\r\n[neuralnet-tracker]\r\ncamera-name=Cam [1]\r\n\r\n" +
                "[opentrack-ui]\r\ncamera-offset-pitch=1\r\nenable-camera-offset=true\r\n\r\n[opentrack-mappings]\r\nyaw-alt=false\r\n";
            File.WriteAllText(path, own);
            Assert.False(OpenTrack.ProfileReady(dir));
            Assert.Equal(OpenTrack.WriteResult.Updated, OpenTrack.WriteProfile(dir, 4242));
            Assert.Equal("[modules]\r\ntracker-dll=neuralnet\r\nprotocol-dll=udp\r\n\r\n[neuralnet-tracker]\r\ncamera-name=Cam [1]\r\n\r\n" +
                "[opentrack-ui]\r\ncamera-offset-pitch=1\r\nenable-camera-offset=true\r\nuse-system-tray=true\r\nstart-in-tray=true\r\n\r\n" +
                "[opentrack-mappings]\r\nyaw-alt=false\r\n", File.ReadAllText(path));
            Assert.Equal(OpenTrack.WriteResult.Ready, OpenTrack.WriteProfile(dir, 4242));
            Assert.Equal("Ready", OpenTrack.Label(OpenTrack.WriteResult.Ready));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact] public void TheTrayKeysGoInAGroupOfTheirOwnWhenThereIsNoneAndAPlayersValueStays()
    {
        Assert.Equal("[modules]\ntracker-dll=pt\n\n[opentrack-ui]\nuse-system-tray=true\nstart-in-tray=true\n", OpenTrack.WithTray("[modules]\ntracker-dll=pt\n"));
        Assert.Equal("[opentrack-ui]\nuse-system-tray=true\nstart-in-tray=true\n", OpenTrack.WithTray(""));
        // the player turned the tray off: kept; only the other key is added
        Assert.Equal("[opentrack-ui]\nuse-system-tray=false\nstart-in-tray=true\n", OpenTrack.WithTray("[opentrack-ui]\nuse-system-tray=false\n"));
        Assert.Null(OpenTrack.WithTray("[opentrack-ui]\nstart-in-tray=false\nuse-system-tray=false\n"));
        // a key of the same name in another group is not this group's
        Assert.Equal("[x]\nstart-in-tray=true\n\n[opentrack-ui]\nuse-system-tray=true\nstart-in-tray=true\n",
            OpenTrack.WithTray("[x]\nstart-in-tray=true\n"));
    }

    [Fact] public void GameDetectionGetsTheGamesProgramsOnceAndKeepsThePlayersRows()
    {
        const char RS = '\x1e', US = '\x1f';
        string players = $"{RS}I76.EXE{US}default.ini{RS}i76.exe{US}default.ini";   // as opentrack's registry value holds it
        Assert.Equal([("I76.EXE", "default.ini"), ("i76.exe", "default.ini")], OpenTrack.ParseGames(players));
        string? list = OpenTrack.WithGames(players, ["Godot_v4.7.2-stable_mono_win64.exe", "i26.exe"], "I26.ini");
        Assert.Equal(players + $"{RS}Godot_v4.7.2-stable_mono_win64.exe{US}I26.ini{RS}i26.exe{US}I26.ini", list);
        Assert.Null(OpenTrack.WithGames(list, ["i26.exe"], "I26.ini"));                               // there already
        Assert.Null(OpenTrack.WithGames($"{RS}i26.exe{US}mine.ini", ["i26.exe"], "I26.ini"));         // the player's own profile for it stays
        Assert.Equal($"{RS}I26.exe{US}I26.ini", OpenTrack.WithGames(null, ["I26.exe"], "I26.ini"));    // opentrack compares names exactly
        Assert.Empty(OpenTrack.ParseGames($"{RS}{US}x.ini{RS}lone"));                                  // malformed rows skipped, as opentrack does

        Assert.True(OpenTrack.GamesReady(list, true, ["i26.exe"]));
        Assert.False(OpenTrack.GamesReady(list, false, ["i26.exe"]));                                 // detection off
        Assert.False(OpenTrack.GamesReady(players, true, ["i26.exe"]));
    }

    [Fact] public void TheGamesProgramNamesAreTheRunningOnesAndTheRelease()
    {
        Assert.Equal(["Godot_v4.7.2-stable_mono_win64.exe", "i26.exe"],
            OpenTrack.GameExes(Os.Windows, @"C:\g\Godot_v4.7.2-stable_mono_win64.exe", null));
        Assert.Equal(["i26.exe"], OpenTrack.GameExes(Os.Windows, @"D:\I26\i26.exe", null));
        Assert.Equal(["i26.x86_64", "run"], OpenTrack.GameExes(Os.Linux, "/opt/i26/i26.x86_64", "/opt/i26/run"));
    }

    [Fact] public void QtsIniEscapesRoundTripTheDetectionList()
    {
        string list = "\x1eI76.exe\x1f" + "default.ini\x1ei26.exe\x1fI26.ini";
        // qsettings.cpp: a control character as \x1e / \x1f, and every hex digit straight after one escaped too (d, e, f, a of "default")
        Assert.Equal(@"\x1eI76.exe\x1f\x64\x65\x66\x61ult.ini\x1ei26.exe\x1fI26.ini", OpenTrack.IniEscape(list));
        Assert.Equal(list, OpenTrack.IniUnescape(OpenTrack.IniEscape(list)));
        Assert.Equal("\"a=b\"", OpenTrack.IniEscape("a=b"));
        Assert.Equal("a=b", OpenTrack.IniUnescape("\"a=b\""));

        string globals = "[General]\nsettings-filename=default.ini\nexecutable-list=" + OpenTrack.IniEscape(list) + "\n";
        Assert.Equal(list, OpenTrack.IniValue(globals, OpenTrack.ListKey));
        Assert.Equal("default.ini", OpenTrack.IniValue(globals, "settings-filename"));
        Assert.Null(OpenTrack.IniValue("[Other]\nexecutable-list=x\n", OpenTrack.ListKey));
        Assert.Equal("[General]\nsettings-filename=default.ini\nexecutable-detector-enabled=true\n",
            OpenTrack.WithKeys("[General]\nsettings-filename=default.ini\n", "General", [(OpenTrack.EnabledKey, "true")], replace: true));
        Assert.Equal("[General]\nexecutable-detector-enabled=true\n",
            OpenTrack.WithKeys("[General]\nexecutable-detector-enabled=false\n", "General", [(OpenTrack.EnabledKey, "true")], replace: true));
    }

    [Fact] public void GlobalSettingsAreAPortablesIniLinuxsConfOrWindowsRegistry()
    {
        Assert.Equal("D:/ot/globals.ini", OpenTrack.GlobalsFile(Os.Windows, "D:/ot/opentrack.exe", "", Files("D:/ot/portable.txt"))?.Replace('\\', '/'));
        Assert.Null(OpenTrack.GlobalsFile(Os.Windows, "C:/PF/opentrack/opentrack.exe", "", Files()));     // the registry
        Assert.Equal("/users/u/.config/opentrack-2.3.conf", OpenTrack.GlobalsFile(Os.Linux, "/usr/bin/opentrack", "/users/u/.config", Files())?.Replace('\\', '/'));
        Assert.Null(OpenTrack.GlobalsFile(Os.MacOS, "/Applications/opentrack.app/Contents/MacOS/opentrack", "/Users/u/.config", Files()));
    }

    [Fact] public void OpentrackStartsFromItsFolderMinimizedWithoutTheFocusOnWindows()
    {
        var w = OpenTrack.Spec(Os.Windows, @"C:\PF\opentrack\opentrack.exe");
        Assert.Equal((@"C:\PF\opentrack\opentrack.exe", true), (w.File, w.MinimizedNoActivate));
        Assert.Equal(@"C:\PF\opentrack", w.Directory.Replace('/', '\\'));
        Assert.False(OpenTrack.Spec(Os.Linux, "/usr/bin/opentrack").MinimizedNoActivate);
        Assert.False(OpenTrack.Spec(Os.MacOS, "/Applications/opentrack.app/Contents/MacOS/opentrack").MinimizedNoActivate);
    }

    private sealed class FakeHost : IOpenTrackHost
    {
        public bool Others;
        public readonly List<OpenTrack.StartSpec> Launched = [];
        public readonly List<FakeProcess> Processes = [];
        public bool OthersRunning(int? ours) => Others;
        public IOpenTrackProcess? Launch(OpenTrack.StartSpec spec)
        {
            Launched.Add(spec);
            var p = new FakeProcess(100 + Processes.Count);
            Processes.Add(p);
            return p;
        }
    }

    private sealed class FakeProcess(int id) : IOpenTrackProcess
    {
        public int Id => id;
        public bool HasExited { get; set; }
        public int Closes;
        public void Close() { Closes++; HasExited = true; }
    }

    private const string Exe = @"C:\PF\opentrack\opentrack.exe";

    [Fact] public void TheGamesStartStartsOpentrackOnceWhenAskedAndNoneRuns()
    {
        var host = new FakeHost();
        var r = new OpenTrackRunner(host);
        Assert.True(r.StartAtBoot(true, HeadTrackMode.Analog, quiet: false, Exe, Os.Windows));
        Assert.Equal([OpenTrack.Spec(Os.Windows, Exe)], host.Launched);
        Assert.True(host.Launched[0].MinimizedNoActivate);
        Assert.False(r.StartAtBoot(true, HeadTrackMode.Analog, quiet: false, Exe, Os.Windows));        // once a process (a scene reload runs _Ready again)
        Assert.Single(host.Launched);
        Assert.True(r.OursRunning);
        Assert.False(r.Start(Exe, Os.Windows));                                                          // the menus' row: ours runs already
        Assert.Single(host.Launched);
    }

    [Theory]
    [InlineData(false, HeadTrackMode.Analog, false, true, false)]   // Opentrack Auto off
    [InlineData(true, HeadTrackMode.Off, false, true, false)]       // Head Tracking off
    [InlineData(true, HeadTrackMode.Digital, true, true, false)]    // a quiet run leaves the person's devices alone
    [InlineData(true, HeadTrackMode.Digital, false, false, false)]  // not installed
    [InlineData(true, HeadTrackMode.Digital, false, true, true)]
    public void TheGamesStartStartsItOnlyWithAutoTrackingOnAndFound(bool auto, HeadTrackMode mode, bool quiet, bool found, bool started)
    {
        var host = new FakeHost();
        Assert.Equal(started, new OpenTrackRunner(host).StartAtBoot(auto, mode, quiet, found ? Exe : null, Os.Windows));
        Assert.Equal(started ? 1 : 0, host.Launched.Count);
    }

    [Fact] public void AnOpentrackThePlayerStartedIsLeftAloneAndNeverClosed()
    {
        var host = new FakeHost { Others = true };
        var r = new OpenTrackRunner(host);
        Assert.False(r.StartAtBoot(true, HeadTrackMode.Analog, false, Exe, Os.Windows));
        Assert.False(r.Start(Exe, Os.Windows));
        Assert.Empty(host.Launched);
        Assert.True(r.AnyRunning);
        r.StopOurs();                                                                                    // nothing of ours: nothing closed
        Assert.Empty(host.Processes);
    }

    [Fact] public void AtExitOnlyTheOneTheGameStartedIsClosedAndOnlyOnce()
    {
        var host = new FakeHost();
        var r = new OpenTrackRunner(host);
        Assert.True(r.Start(Exe, Os.Windows));
        host.Others = true;                                                                              // the player starts one of their own meanwhile
        r.StopOurs();
        r.StopOurs();
        Assert.Equal(1, host.Processes[0].Closes);
        Assert.False(r.OursRunning);

        // ours closed by the player before the game exits: not closed again
        var host2 = new FakeHost();
        var r2 = new OpenTrackRunner(host2);
        r2.Start(Exe, Os.Windows);
        host2.Processes[0].HasExited = true;
        Assert.False(r2.OursRunning);
        r2.StopOurs();
        Assert.Equal(0, host2.Processes[0].Closes);
        Assert.True(r2.Start(Exe, Os.Windows));                                                          // and the row may start it again
    }

    [Fact] public void AMissionSaysInOneLineWhatIsMissingWhenNoPosesArrive()
    {
        Assert.Null(OpenTrack.MissionNotice(false, HeadTrackMode.Analog, OpenTrackState.Running, false));     // Opentrack Auto off: silent
        Assert.Null(OpenTrack.MissionNotice(true, HeadTrackMode.Off, OpenTrackState.Running, false));
        Assert.Null(OpenTrack.MissionNotice(true, HeadTrackMode.Analog, OpenTrackState.Receiving, false));    // tracking: nothing to say
        Assert.Equal("Head tracking: opentrack not found", OpenTrack.MissionNotice(true, HeadTrackMode.Analog, OpenTrackState.NotInstalled, true));
        Assert.Equal("Head tracking: opentrack is not running", OpenTrack.MissionNotice(true, HeadTrackMode.Digital, OpenTrackState.Stopped, true));
        Assert.StartsWith("Head tracking: press Start in opentrack\n", OpenTrack.MissionNotice(true, HeadTrackMode.Analog, OpenTrackState.Running, false));
        Assert.Equal("Head tracking: opentrack is not tracking yet", OpenTrack.MissionNotice(true, HeadTrackMode.Analog, OpenTrackState.Running, true));
    }

    [Fact]
    public void AutoAddsTheGameToThePlayersOwnProfile()
    {
        // a real machine: default.ini, the 1997 game listed, I26 not; Opentrack Auto adds the game to that profile and keeps the rest
        Assert.Equal("default.ini", OpenTrack.OwnProfile(null));
        Assert.Equal("default.ini", OpenTrack.OwnProfile(""));
        Assert.Equal("mine.ini", OpenTrack.OwnProfile("mine.ini"));
        string had = $"{OpenTrack.RecordSeparator}I76.EXE{OpenTrack.UnitSeparator}default.ini";
        string[] exes = OpenTrack.GameExes(OpenTrack.Os.Windows, @"C:\godot\Godot_v4.7.2-stable_mono_win64.exe", null);
        Assert.False(OpenTrack.GamesReady(had, true, exes));
        string list = OpenTrack.WithGames(had, exes, OpenTrack.OwnProfile("default.ini"))!;
        Assert.StartsWith(had, list);
        Assert.True(OpenTrack.GamesReady(list, true, exes));
        Assert.All(OpenTrack.ParseGames(list), g => Assert.Equal("default.ini", g.Profile));
        Assert.Null(OpenTrack.WithGames(list, exes, "default.ini"));   // nothing more to add the next time
    }
}
