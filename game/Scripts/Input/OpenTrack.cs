using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace I76.Game;

/// <summary>What the menus' Opentrack row shows.</summary>
public enum OpenTrackState { NotInstalled, Stopped, Running, Receiving }

/// <summary>
/// Finding opentrack, its state and its profile, apart from the engine and the machine so it can be tested. opentrack has no switch to
/// start tracking from its command line (its main() hands argv to Qt and reads nothing). What it does have, and the game uses: a
/// profile's [opentrack-ui] use-system-tray and start-in-tray (the window never shown, an icon in the tray instead), and its Options >
/// Game detection list (global settings, executable-list and executable-detector-enabled): once a second it looks at the running
/// programs and, when one listed runs, loads that one's profile and starts tracking by itself, stopping when it exits.
/// </summary>
public static class OpenTrack
{
    public enum Os { Windows, MacOS, Linux }

    public static Os Current => OperatingSystem.IsWindows() ? Os.Windows : OperatingSystem.IsMacOS() ? Os.MacOS : Os.Linux;

    /// <summary>The profile the game writes (on request).</summary>
    public const string ProfileName = "I26.ini";
    /// <summary>opentrack's settings folder name (its organisation name), under Documents.</summary>
    public const string Folder = "opentrack-2.3";

    private static string Exe(Os os) => os == Os.Windows ? "opentrack.exe" : "opentrack";

    /// <summary>
    /// The places opentrack may be, in order: the configured path (the program, its folder or its .app), then the usual installs:
    /// Windows' Program Files (both) and per-user Programs, then PATH; macOS's Applications (the system's, then the user's), then PATH;
    /// elsewhere PATH, then /usr/local, /usr, /opt and ~/.local.
    /// </summary>
    public static IEnumerable<string> Candidates(string configured, Os os, Func<string, string?> env, string home)
    {
        string exe = Exe(os);
        if (configured.Trim() is { Length: > 0 } c)
        {
            if (c.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || c.EndsWith(".app/", StringComparison.OrdinalIgnoreCase))
                yield return Path.Combine(c.TrimEnd('/'), "Contents", "MacOS", "opentrack");
            else
            {
                yield return c;
                yield return Path.Combine(c, exe);
                yield return Path.Combine(c, "bin", exe);
            }
        }
        if (os == Os.Windows)
        {
            foreach (var v in new[] { "ProgramFiles(x86)", "ProgramFiles", "ProgramW6432" })
                if (env(v) is { Length: > 0 } pf) yield return Path.Combine(pf, "opentrack", exe);
            if (env("LOCALAPPDATA") is { Length: > 0 } la) yield return Path.Combine(la, "Programs", "opentrack", exe);
        }
        else if (os == Os.MacOS)
        {
            yield return "/Applications/opentrack.app/Contents/MacOS/opentrack";
            yield return Path.Combine(home, "Applications", "opentrack.app", "Contents", "MacOS", "opentrack");
        }
        foreach (var dir in (env("PATH") ?? "").Split(os == Os.Windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return Path.Combine(dir, exe);
        if (os == Os.Linux)
        {
            yield return "/usr/local/bin/opentrack";
            yield return "/usr/bin/opentrack";
            yield return "/opt/opentrack/bin/opentrack";
            yield return Path.Combine(home, ".local", "bin", "opentrack");
        }
    }

    /// <summary>The first candidate that is a file, or null (not installed, or not where the game looks: set [port] opentrack_path).</summary>
    public static string? Find(string configured, Os os, Func<string, string?> env, string home, Func<string, bool> isFile) =>
        Candidates(configured, os, env, home).FirstOrDefault(isFile);

    /// <summary>The row's state: poses arriving win (a tracker on another machine too), then a running opentrack, then one found.</summary>
    public static OpenTrackState StateOf(bool found, bool running, bool receiving) =>
        receiving ? OpenTrackState.Receiving : running ? OpenTrackState.Running : found ? OpenTrackState.Stopped : OpenTrackState.NotInstalled;

    public static string Label(OpenTrackState s) => s switch
    {
        OpenTrackState.NotInstalled => "Missing",
        OpenTrackState.Stopped => "Stopped",
        OpenTrackState.Running => "Running",
        _ => "Tracking",
    };

    /// <summary>The game's start starts opentrack only with Opentrack Auto and Head Tracking on, opentrack found, none running and no poses arriving.</summary>
    public static bool ShouldAutoStart(bool auto, HeadTrackMode mode, OpenTrackState state) =>
        auto && mode != HeadTrackMode.Off && state == OpenTrackState.Stopped;

    /// <summary>
    /// The one line a mission shows a moment after it starts when Opentrack Auto and Head Tracking are on and no poses arrive (null
    /// otherwise): opentrack missing, not running, or running but not tracking (and then whether its setup is what is missing).
    /// </summary>
    public static string? MissionNotice(bool auto, HeadTrackMode mode, OpenTrackState state, bool setupReady) =>
        !auto || mode == HeadTrackMode.Off ? null : state switch
        {
            OpenTrackState.Receiving => null,
            OpenTrackState.NotInstalled => "Head tracking: opentrack not found",
            OpenTrackState.Stopped => "Head tracking: opentrack is not running",
            _ when !setupReady => "Head tracking: press Start in opentrack\n(Controls > Opentrack Profile makes it start itself)",
            _ => "Head tracking: opentrack is not tracking yet",
        };

    /// <summary>
    /// How opentrack is started: from its own folder (it finds its modules beside it) and, on Windows, with STARTF_USESHOWWINDOW and
    /// SW_SHOWMINNOACTIVE, so that a profile without the tray keys still opens minimized and does not take the game's focus.
    /// </summary>
    public readonly record struct StartSpec(string File, string Directory, bool MinimizedNoActivate);

    public static StartSpec Spec(Os os, string exe) => new(exe, Path.GetDirectoryName(exe) ?? "", os == Os.Windows);

    /// <summary>
    /// opentrack's profile folder as it reads it: portable (a portable.txt beside the program, Windows) its ini folder; otherwise
    /// Documents/opentrack-2.3, or on Linux the config folder's opentrack-2.3 when Documents has none. Null when it does not exist yet
    /// (opentrack makes it on its first run).
    /// </summary>
    public static string? ProfileDir(Os os, string? program, string documents, string configHome, Func<string, bool> isDir, Func<string, bool> isFile)
    {
        if (Portable(os, program, isFile))
            return isDir(Path.Combine(Path.GetDirectoryName(program!)!, "ini")) ? Path.Combine(Path.GetDirectoryName(program!)!, "ini") : null;
        string docs = Path.Combine(documents, Folder);
        if (isDir(docs)) return docs;
        if (os == Os.Linux && isDir(Path.Combine(configHome, Folder))) return Path.Combine(configHome, Folder);
        return null;
    }

    /// <summary>A portable opentrack (Windows: a portable.txt beside the program), whose global settings are globals.ini beside it.</summary>
    public static bool Portable(Os os, string? program, Func<string, bool> isFile) =>
        os == Os.Windows && program is not null && Path.GetDirectoryName(program) is { Length: > 0 } bin && isFile(Path.Combine(bin, "portable.txt"));

    /// <summary>
    /// Where opentrack keeps its global settings (QSettings("opentrack-2.3")): a portable one's globals.ini beside it; Windows'
    /// registry (null here: HKCU\Software\opentrack-2.3\OrganizationDefaults); Linux's config folder's opentrack-2.3.conf. macOS keeps
    /// them in a property list the game does not write (null).
    /// </summary>
    public static string? GlobalsFile(Os os, string? program, string configHome, Func<string, bool> isFile) =>
        Portable(os, program, isFile) ? Path.Combine(Path.GetDirectoryName(program!)!, "globals.ini")
        : os == Os.Linux ? Path.Combine(configHome, Folder + ".conf")
        : null;

    public const string RegistryKey = @"Software\opentrack-2.3\OrganizationDefaults";

    /// <summary>
    /// The game's profile: the neural-net webcam tracker (a face, no markers), the UDP output to this machine on the game's port, and
    /// opentrack in the tray from its start (no window over the game). The camera, the filter and the hotkeys stay opentrack's
    /// defaults: the player chooses the camera once in the tracker's settings.
    /// </summary>
    public static string ProfileText(int port) =>
        "[modules]\n" +
        "tracker-dll=neuralnet\n" +
        "protocol-dll=udp\n" +
        "filter-dll=accela-hamilton\n" +
        "\n" +
        "[udp-proto]\n" +
        "ip1=127\nip2=0\nip3=0\nip4=1\n" +
        $"port={port}\n" +
        "\n" +
        "[opentrack-ui]\n" +
        string.Concat(TrayKeys.Select(k => $"{k.Key}={k.Value}\n"));

    /// <summary>The profile's keys that start opentrack in the tray (main_settings: use-system-tray, start-in-tray, both false by default).</summary>
    public static readonly (string Key, string Value)[] TrayKeys = [("use-system-tray", "true"), ("start-in-tray", "true")];
    public const string UiGroup = "opentrack-ui";

    /// <summary>
    /// A profile with the tray keys added to its [opentrack-ui] group (made at the end if it has none), every other line as it was;
    /// a tray key already there keeps the player's value. Null when there is nothing to add. The file's own line ends are kept.
    /// </summary>
    public static string? WithTray(string ini) => WithKeys(ini, UiGroup, TrayKeys, replace: false);

    /// <summary>
    /// An ini text with keys set in a group: missing ones added after the group's last line (the group made at the end if absent);
    /// present ones changed only when <paramref name="replace"/>. Null when the text would not change.
    /// </summary>
    public static string? WithKeys(string ini, string group, IReadOnlyList<(string Key, string Value)> keys, bool replace)
    {
        string nl = ini.Contains("\r\n") ? "\r\n" : "\n";
        var lines = ini.Replace("\r\n", "\n").Split('\n').ToList();
        bool endsWithNl = lines.Count > 0 && lines[^1] == "";
        if (endsWithNl) lines.RemoveAt(lines.Count - 1);
        int start = lines.FindIndex(l => l.Trim() == $"[{group}]");
        bool changed = false;
        if (start < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim() != "") lines.Add("");
            lines.Add($"[{group}]");
            start = lines.Count - 1;
            changed = true;
        }
        int end = start + 1;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith('[')) end++;
        int last = end - 1;
        while (last > start && lines[last].Trim() == "") last--;   // after the group's last key, before the blank line that ends it
        foreach (var (key, value) in keys)
        {
            int at = -1;
            for (int i = start + 1; i < end; i++)
                if (lines[i].Split('=', 2)[0].Trim() == key) { at = i; break; }
            if (at >= 0)
            {
                if (!replace || lines[at] == $"{key}={value}") continue;
                lines[at] = $"{key}={value}";
            }
            else
            {
                lines.Insert(++last, $"{key}={value}");
                end++;
            }
            changed = true;
        }
        return changed ? string.Join(nl, lines) + nl : null;
    }

    public enum WriteResult { Written, Updated, Ready, NoFolder, Failed }

    /// <summary>
    /// The profile set up in the folder: written whole when no file of its name is there; otherwise the tray keys added to the one
    /// there (the player's camera and every other line kept). Ready when it already had them.
    /// </summary>
    public static WriteResult WriteProfile(string? dir, int port)
    {
        if (dir is null || !Directory.Exists(dir)) return WriteResult.NoFolder;
        string path = Path.Combine(dir, ProfileName);
        try
        {
            if (!File.Exists(path))
            {
                try
                {
                    using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                    var b = Encoding.UTF8.GetBytes(ProfileText(port));
                    f.Write(b, 0, b.Length);
                    return WriteResult.Written;
                }
                catch (IOException) when (File.Exists(path)) { }   // made meanwhile: updated below
            }
            if (WithTray(File.ReadAllText(path)) is not { } updated) return WriteResult.Ready;
            File.WriteAllText(path, updated);
            return WriteResult.Updated;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return WriteResult.Failed; }
    }

    /// <summary>The profile there has the tray keys (whatever their values: the player's choice).</summary>
    public static bool ProfileReady(string? dir) =>
        dir is not null && Path.Combine(dir, ProfileName) is var p && File.Exists(p) && SafeRead(p) is { } t && WithTray(t) is null;

    private static string? SafeRead(string p)
    {
        try { return File.ReadAllText(p); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string Label(WriteResult r) => r switch
    {
        WriteResult.Written => "Written",
        WriteResult.Updated => "Updated",
        WriteResult.Ready => "Ready",
        WriteResult.NoFolder => "No folder",
        _ => "Failed",
    };

    // ---- Game detection: opentrack's executable-list (records "\x1e" exe "\x1f" profile, as process_detector.cpp writes them)

    public const char RecordSeparator = '\x1e', UnitSeparator = '\x1f';
    public const string ListKey = "executable-list", EnabledKey = "executable-detector-enabled";
    /// <summary>The global key naming the profile opentrack opens with (detection sets it too when it starts a game's profile).</summary>
    public const string ProfileKey = "settings-filename";

    /// <summary>The profile opentrack opens with when its settings name none: its default.</summary>
    public const string DefaultProfile = "default.ini";
    /// <summary>The player's own profile for the detection list: the one opentrack's settings name, its default when none.</summary>
    public static string OwnProfile(string? named) => named is { Length: > 0 } ? named : DefaultProfile;

    /// <summary>The list's (program, profile) pairs, as opentrack reads them (empty or malformed records skipped).</summary>
    public static List<(string Exe, string Profile)> ParseGames(string? list)
    {
        var r = new List<(string, string)>();
        foreach (var rec in (list ?? "").Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (rec.Split(UnitSeparator) is [{ Length: > 0 } exe, { Length: > 0 } profile]) r.Add((exe, profile));
        return r;
    }

    /// <summary>
    /// The list with the game's programs added, each to the profile; a program already listed (opentrack compares names exactly) keeps
    /// the profile the player gave it. Null when every one is there.
    /// </summary>
    public static string? WithGames(string? list, IEnumerable<string> exes, string profile)
    {
        var have = ParseGames(list).Select(g => g.Exe).ToHashSet(StringComparer.Ordinal);
        var sb = new StringBuilder(list ?? "");
        bool changed = false;
        foreach (var e in exes)
            if (e.Length > 0 && have.Add(e)) { sb.Append(RecordSeparator).Append(e).Append(UnitSeparator).Append(profile); changed = true; }
        return changed ? sb.ToString() : null;
    }

    /// <summary>The list names every one of the game's programs (with any profile) and detection is on.</summary>
    public static bool GamesReady(string? list, bool enabled, IEnumerable<string> exes)
    {
        var have = ParseGames(list).Select(g => g.Exe).ToHashSet(StringComparer.Ordinal);
        return enabled && exes.All(have.Contains);
    }

    /// <summary>
    /// The names opentrack sees for the game's process: the running program's file name (Windows: as the process list shows it; a
    /// development build is the Godot executable's), and on Windows the release's i26.exe too, so a later release is detected as well.
    /// </summary>
    public static string[] GameExes(Os os, string? processPath, string? argv0)
    {
        var r = new List<string>();
        void add(string? p) { if (Path.GetFileName(p ?? "") is { Length: > 0 } n && !r.Contains(n, StringComparer.Ordinal)) r.Add(n); }
        add(processPath);
        if (os != Os.Windows) add(argv0);   // opentrack reads a process's first argument there
        if (os == Os.Windows) add("i26.exe");
        return r.ToArray();
    }

    // ---- QSettings' ini format (a portable opentrack's globals.ini, Linux's opentrack-2.3.conf): ungrouped keys under [General]

    /// <summary>A string as QSettings writes it in an ini file (qsettings.cpp iniEscapedString): control characters as \x escapes, a hex
    /// digit after one escaped too, quotes round a value with ; , or = in it.</summary>
    public static string IniEscape(string s)
    {
        var sb = new StringBuilder();
        bool quotes = false, escapeHex = false;
        foreach (char ch in s)
        {
            if (ch is ';' or ',' or '=') quotes = true;
            if (escapeHex && Uri.IsHexDigit(ch)) { sb.Append("\\x").Append(((int)ch).ToString("x")); continue; }
            escapeHex = false;
            switch (ch)
            {
                case '\0': sb.Append("\\0"); escapeHex = true; break;
                case '\a': sb.Append("\\a"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\v': sb.Append("\\v"); break;
                case '"' or '\\': sb.Append('\\').Append(ch); break;
                default:
                    if (ch <= 0x1f) { sb.Append("\\x").Append(((int)ch).ToString("x")); escapeHex = true; }
                    else sb.Append(ch);
                    break;
            }
        }
        string r = sb.ToString();
        return quotes || r.StartsWith(' ') || r.EndsWith(' ') ? $"\"{r}\"" : r;
    }

    /// <summary>A QSettings ini value read back (the escapes of <see cref="IniEscape"/>, quotes dropped).</summary>
    public static string IniUnescape(string v)
    {
        var sb = new StringBuilder();
        v = v.Trim();
        for (int i = 0; i < v.Length; i++)
        {
            char ch = v[i];
            if (ch == '"') continue;
            if (ch != '\\' || i + 1 >= v.Length) { sb.Append(ch); continue; }
            char e = v[++i];
            switch (e)
            {
                case 'a': sb.Append('\a'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'v': sb.Append('\v'); break;
                case 'x':
                    int n = 0, j = i + 1;
                    while (j < v.Length && Uri.IsHexDigit(v[j])) n = n * 16 + Convert.ToInt32(v[j++].ToString(), 16);
                    sb.Append((char)n);
                    i = j - 1;
                    break;
                case '0': sb.Append('\0'); break;
                default: sb.Append(e); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>An ungrouped value of a QSettings ini text ([General]), or null.</summary>
    public static string? IniValue(string? ini, string key)
    {
        bool general = false;
        foreach (var raw in (ini ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var l = raw.Trim();
            if (l.StartsWith('[')) { general = l == "[General]"; continue; }
            if (general && l.Split('=', 2) is [var k, var v] && k.Trim() == key) return IniUnescape(v);
        }
        return null;
    }
}

/// <summary>A process the game started, as <see cref="OpenTrackRunner"/> sees it.</summary>
public interface IOpenTrackProcess
{
    int Id { get; }
    bool HasExited { get; }
    /// <summary>Asked to close as the player's close would (its window's close), ended if it lingers.</summary>
    void Close();
}

/// <summary>The machine, as <see cref="OpenTrackRunner"/> needs it (a fake in the tests).</summary>
public interface IOpenTrackHost
{
    /// <summary>An opentrack runs that the game did not start (by its process name).</summary>
    bool OthersRunning(int? ours);
    IOpenTrackProcess? Launch(OpenTrack.StartSpec spec);
}

/// <summary>
/// The one opentrack the game started, if any: started at the game's start (Opentrack Auto) or from the menus, and closed when the game
/// exits. An opentrack the player started is never started over, nor closed: only the process the game started.
/// </summary>
public sealed class OpenTrackRunner(IOpenTrackHost host)
{
    private IOpenTrackProcess? _ours;
    private bool _bootDone;

    public bool OursRunning
    {
        get
        {
            try { return _ours is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public int? OursId => OursRunning ? _ours!.Id : null;

    public bool AnyRunning => OursRunning || host.OthersRunning(OursId);

    /// <summary>Starts opentrack when it is found and none runs; true when it was started.</summary>
    public bool Start(string? exe, OpenTrack.Os os)
    {
        if (exe is null || AnyRunning) return false;
        _ours = host.Launch(OpenTrack.Spec(os, exe));
        return _ours is not null;
    }

    /// <summary>
    /// The game's start, once a process: with Opentrack Auto and Head Tracking on, opentrack started (quietly) when it is found and none
    /// runs, so it is tracking before the mission is. Never in a quiet run (the person's devices are left alone).
    /// </summary>
    public bool StartAtBoot(bool auto, HeadTrackMode mode, bool quiet, string? exe, OpenTrack.Os os)
    {
        if (_bootDone) return false;
        _bootDone = true;
        if (quiet || !auto || mode == HeadTrackMode.Off) return false;
        if (!OpenTrack.ShouldAutoStart(auto, mode, OpenTrack.StateOf(exe is not null, AnyRunning, false))) return false;
        return Start(exe, os);
    }

    /// <summary>The game is exiting: the opentrack it started closed; one the player started is left running.</summary>
    public void StopOurs()
    {
        var p = Interlocked.Exchange(ref _ours, null);
        if (p is null) return;
        try { if (!p.HasExited) p.Close(); }
        catch (Exception) { }   // gone meanwhile
    }
}

/// <summary>The game's <see cref="OpenTrackRunner"/> on this machine, and the menus' setup of opentrack's profile and game detection.</summary>
public static class OpenTrackLauncher
{
    private static readonly OpenTrackRunner Runner = new(new SystemOpenTrackHost());
    private static bool _hooked;

    /// <summary>The log's lines (the engine's output; a tool without the engine sets its own).</summary>
    public static Action<string> Log { get; set; } = m => Godot.GD.Print(m);
    public static Action<string> LogError { get; set; } = m => Godot.GD.PrintErr(m);

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string ConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Home, ".config");

    /// <summary>The program, or null.</summary>
    public static string? Program(Shell.ShellSettings s) =>
        OpenTrack.Find(s.OpenTrackPath, OpenTrack.Current, Environment.GetEnvironmentVariable, Home, File.Exists);

    /// <summary>opentrack's profile folder on this machine, or null (see <see cref="OpenTrack.ProfileDir"/>).</summary>
    public static string? ProfileDir(Shell.ShellSettings s) =>
        OpenTrack.ProfileDir(OpenTrack.Current, Program(s), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), ConfigHome, Directory.Exists, File.Exists);

    private static string[] GameExes => OpenTrack.GameExes(OpenTrack.Current, Environment.ProcessPath, Environment.GetCommandLineArgs().FirstOrDefault());

    /// <summary>
    /// The menus' Opentrack Profile: I26.ini written for the game's port (or the tray keys added to the one there), and the game's
    /// programs added to opentrack's Game detection with that profile, detection turned on. The profile's result, or Failed when the
    /// detection list could not be written.
    /// </summary>
    public static OpenTrack.WriteResult WriteProfile(Shell.ShellSettings s)
    {
        var r = OpenTrack.WriteProfile(ProfileDir(s), s.HeadTrackPort);
        if (r is OpenTrack.WriteResult.NoFolder or OpenTrack.WriteResult.Failed) return r;
        bool? games = SetUpDetection(Program(s));
        if (games is null) return OpenTrack.WriteResult.Failed;
        return games == true && r == OpenTrack.WriteResult.Ready ? OpenTrack.WriteResult.Updated : r;
    }

    /// <summary>The row's label before a click: Write (no profile), Update (something to add), Ready.</summary>
    public static string SetupLabel(Shell.ShellSettings s)
    {
        string? dir = ProfileDir(s);
        if (dir is null || !File.Exists(Path.Combine(dir, OpenTrack.ProfileName))) return "Write";
        return OpenTrack.ProfileReady(dir) && DetectionReady(Program(s)) != false ? "Ready" : "Update";
    }

    /// <summary>Whether game detection is set up, with the I26 profile or the player's own (unknown, as on macOS, counts as set up).</summary>
    public static bool SetupReady(Shell.ShellSettings s) => DetectionReady(Program(s)) != false;

    /// <summary>Detection already names the game's programs and is on; null where the game cannot read it (macOS).</summary>
    private static bool? DetectionReady(string? program)
    {
        var g = ReadGlobals(program);
        return g is null ? null : OpenTrack.GamesReady(g.Value.List, g.Value.Enabled, GameExes);
    }

    /// <summary>The detection list and switch: true when changed, false when already set, null on failure or where not supported.</summary>
    /// <summary>
    /// With <paramref name="ownProfile"/> (Opentrack Auto at the game's start, no Opentrack Profile click): the game's programs go to the
    /// profile opentrack already opens with (the player's own, default.ini when none is named) and that choice is left alone.
    /// </summary>
    private static bool? SetUpDetection(string? program, bool ownProfile = false)
    {
        try
        {
            if (OpenTrack.GlobalsFile(OpenTrack.Current, program, ConfigHome, File.Exists) is { } file)
            {
                string text = File.Exists(file) ? File.ReadAllText(file) : "";
                string to = ownProfile ? OpenTrack.OwnProfile(OpenTrack.IniValue(text, OpenTrack.ProfileKey) is { } v ? OpenTrack.IniUnescape(v) : null) : OpenTrack.ProfileName;
                string? list = OpenTrack.WithGames(OpenTrack.IniValue(text, OpenTrack.ListKey), GameExes, to);
                var keys = new List<(string, string)> { (OpenTrack.EnabledKey, "true") };
                if (!ownProfile) keys.Add((OpenTrack.ProfileKey, OpenTrack.ProfileName));
                if (list is not null) keys.Add((OpenTrack.ListKey, OpenTrack.IniEscape(list)));
                if (OpenTrack.WithKeys(text, "General", keys, replace: true) is not { } updated) return false;
                File.WriteAllText(file, updated);
                return true;
            }
            if (!OperatingSystem.IsWindows()) return false;   // macOS: by hand (docs/playing.md)
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(OpenTrack.RegistryKey, writable: true);
            string? newList = OpenTrack.WithGames(key.GetValue(OpenTrack.ListKey) as string, GameExes,
                ownProfile ? OpenTrack.OwnProfile(key.GetValue(OpenTrack.ProfileKey) as string) : OpenTrack.ProfileName);
            bool was = string.Equals(key.GetValue(OpenTrack.EnabledKey) as string, "true", StringComparison.OrdinalIgnoreCase);
            bool profile = !ownProfile && key.GetValue(OpenTrack.ProfileKey) as string != OpenTrack.ProfileName;
            if (newList is not null) key.SetValue(OpenTrack.ListKey, newList, Microsoft.Win32.RegistryValueKind.String);
            if (!was) key.SetValue(OpenTrack.EnabledKey, "true", Microsoft.Win32.RegistryValueKind.String);   // QSettings keeps a bool as text
            // the profile it opens with: the I26 one, whose tray keys keep its window from showing at all (opentrack reads them from the
            // profile it opens with; detection would select it at the first game anyway)
            if (profile) key.SetValue(OpenTrack.ProfileKey, OpenTrack.ProfileName, Microsoft.Win32.RegistryValueKind.String);
            return newList is not null || !was || profile;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            OpenTrackLauncher.LogError($"opentrack: cannot write its game detection list: {e.Message}");
            return null;
        }
    }

    private static (string? List, bool Enabled)? ReadGlobals(string? program)
    {
        try
        {
            if (OpenTrack.GlobalsFile(OpenTrack.Current, program, ConfigHome, File.Exists) is { } file)
            {
                string text = File.Exists(file) ? File.ReadAllText(file) : "";
                return (OpenTrack.IniValue(text, OpenTrack.ListKey), OpenTrack.IniValue(text, OpenTrack.EnabledKey) == "true");
            }
            if (!OperatingSystem.IsWindows()) return null;
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(OpenTrack.RegistryKey);
            return (key?.GetValue(OpenTrack.ListKey) as string, string.Equals(key?.GetValue(OpenTrack.EnabledKey) as string, "true", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>The game's opentrack is alive.</summary>
    public static bool OursRunning => Runner.OursRunning;

    /// <summary>Any opentrack runs (the game's, or one by its process name: the player's).</summary>
    public static bool AnyRunning => Runner.AnyRunning;

    public static OpenTrackState State(Shell.ShellSettings s) =>
        OpenTrack.StateOf(Program(s) is not null, AnyRunning, HeadTracker.Receiving);

    private static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => StopOurs();
    }

    /// <summary>The menus' Opentrack row: starts opentrack (quietly) when it is found and none runs; true when it was started.</summary>
    public static bool Start(Shell.ShellSettings s)
    {
        Hook();
        return Runner.Start(Program(s), OpenTrack.Current);
    }

    /// <summary>
    /// The game's start (once a process, as soon as the settings are read, before the loading): with Opentrack Auto and Head Tracking
    /// on, opentrack started when it is found and none runs (docs/playing.md). Its game detection starts tracking by itself.
    /// </summary>
    public static void AtStartup(Shell.ShellSettings s)
    {
        Hook();
        // Opentrack Auto on and no Opentrack Profile click: tracking should still start by itself. opentrack then
        // ran the player's own profile with the game in no detection list, so tracking waited for its Start. Before it is started the
        // game's programs go into its Game detection with the profile it already opens with; nothing else of opentrack's is changed.
        bool quiet = false;
        if (s.OpenTrackAuto && s.HeadTrack != HeadTrackMode.Off && !quiet && Program(s) is { } program && DetectionReady(program) == false
            && SetUpDetection(program, ownProfile: true) == true)
            OpenTrackLauncher.Log("opentrack: the game added to its Game detection with the profile it opens with; tracking starts by itself");
        if (Runner.StartAtBoot(s.OpenTrackAuto, s.HeadTrack, quiet, Program(s), OpenTrack.Current) && DetectionReady(Program(s)) == false)
            OpenTrackLauncher.Log("opentrack: started; its game detection could not be set up, so tracking waits for its Start");
    }

    /// <summary>The game is exiting: the opentrack it started is closed (its window's close, as the player's would), then ended if it lingers.</summary>
    public static void StopOurs() => Runner.StopOurs();
}

/// <summary>
/// Starting and closing opentrack on this machine. Windows: CreateProcess with STARTF_USESHOWWINDOW / SW_SHOWMINNOACTIVE (a window it
/// shows opens minimized without the focus), then for its first 20 seconds the focus handed back if its window takes it from the game
/// all the same; closed by a WM_CLOSE to its own top-level windows (shown or in the tray), ended a second later if still there.
/// Elsewhere a plain start and a close.
/// </summary>
public sealed class SystemOpenTrackHost : IOpenTrackHost
{
    public bool OthersRunning(int? ours)
    {
        try
        {
            var found = Process.GetProcessesByName("opentrack");
            bool other = found.Any(p => p.Id != ours);
            foreach (var p in found) p.Dispose();
            return other;
        }
        catch (Exception) { return false; }
    }

    public IOpenTrackProcess? Launch(OpenTrack.StartSpec spec)
    {
        try
        {
            Process? p = OperatingSystem.IsWindows() && spec.MinimizedNoActivate ? Win32.StartQuiet(spec) : Process.Start(new ProcessStartInfo(spec.File)
            {
                UseShellExecute = false,
                WorkingDirectory = spec.Directory,
            });
            if (p is null) return null;
            OpenTrackLauncher.Log($"opentrack: started (pid {p.Id})");
            if (OperatingSystem.IsWindows()) Win32.GuardFocus(p.Id, Environment.ProcessId, TimeSpan.FromSeconds(20));
            return new Running(p);
        }
        catch (Exception e)
        {
            OpenTrackLauncher.LogError($"opentrack: cannot start {spec.File}: {e.Message}");
            return null;
        }
    }

    private sealed class Running(Process p) : IOpenTrackProcess
    {
        public int Id => p.Id;
        public bool HasExited => p.HasExited;

        public void Close()
        {
            try
            {
                bool asked;
                try { asked = OperatingSystem.IsWindows() ? Win32.PostClose(p.Id) : p.CloseMainWindow(); }
                catch (Exception) { asked = false; }
                if (!asked || !p.WaitForExit(1000)) p.Kill();   // (measured: it rarely ends by itself; the exit is not held long)
            }
            finally { p.Dispose(); }
        }
    }

    private static class Win32
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public int cb;
            public string? lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        private const int STARTF_USESHOWWINDOW = 0x1;
        private const short SW_SHOWMINNOACTIVE = 7;
        private const uint WM_CLOSE = 0x0010;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env,
            string? dir, ref STARTUPINFOW si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder name, int max);
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);

        /// <summary>opentrack started minimized without the focus (the first window it shows: ShowWindow's first call takes the start's show command).</summary>
        public static Process? StartQuiet(OpenTrack.StartSpec spec)
        {
            var si = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>(), dwFlags = STARTF_USESHOWWINDOW, wShowWindow = SW_SHOWMINNOACTIVE };
            var cmd = new StringBuilder($"\"{spec.File}\"");
            if (!CreateProcessW(spec.File, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, spec.Directory.Length > 0 ? spec.Directory : null, ref si, out var pi))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try { return Process.GetProcessById(pi.dwProcessId); }   // (our handle held meanwhile: the id cannot be reused)
            finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
        }

        private static uint Pid(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return pid; }

        /// <summary>opentrack's own top-level windows (Qt's "Qt…QWindowIcon" class; not its hidden helper windows), shown or not.</summary>
        private static List<IntPtr> Windows(int pid)
        {
            var r = new List<IntPtr>();
            var name = new StringBuilder(256);
            EnumWindows((h, _) =>
            {
                if (Pid(h) == pid && GetWindow(h, 4 /* GW_OWNER */) == IntPtr.Zero)
                {
                    name.Clear();
                    GetClassNameW(h, name, name.Capacity);
                    if (name.ToString().Contains("QWindowIcon", StringComparison.Ordinal)) r.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return r;
        }

        /// <summary>
        /// Its main window asked to close, shown or in the tray (as its close button). Measured with opentrack 2026.1.0: the window
        /// goes at once, but a process that was tracking had not ended 20 s later, so the caller ends it after a short wait. (WM_QUIT
        /// to its interface thread is worse: the C++ runtime's error box.) False when it has no window yet (still starting).
        /// </summary>
        public static bool PostClose(int pid)
        {
            var w = Windows(pid);
            foreach (var h in w) PostMessageW(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            return w.Count > 0;
        }

        /// <summary>
        /// For a while after the start, a window of opentrack's that takes the foreground straight from the game is minimized without
        /// activation and the game's window given the foreground back. A switch the player makes (from the taskbar or the tray) is not
        /// from the game's window, and is left alone.
        /// </summary>
        public static void GuardFocus(int otPid, int gamePid, TimeSpan span)
        {
            var t = new Thread(() =>
            {
                var until = DateTime.UtcNow + span;
                IntPtr last = GetForegroundWindow();
                while (DateTime.UtcNow < until)
                {
                    Thread.Sleep(50);
                    IntPtr fg = GetForegroundWindow();
                    if (fg == last || fg == IntPtr.Zero) continue;
                    if (Pid(fg) == otPid && Pid(last) == gamePid)
                    {
                        ShowWindowAsync(fg, SW_SHOWMINNOACTIVE);
                        SetForegroundWindow(last);
                        OpenTrackLauncher.Log("opentrack: its window took the focus; minimized, the game's window given it back");
                        continue;   // last stays the game's
                    }
                    last = fg;
                }
            }) { IsBackground = true, Name = "opentrack focus guard" };
            t.Start();
        }
    }
}
