using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace I76.Formats.Diagnostics;

/// <summary>
/// Crash reports and the "closed unexpectedly" marker (docs/playing.md "Logs and bug reports"). The game keeps one
/// (<see cref="Current"/>) over its log folder (user://logs): the last log lines in memory, and a report file
/// (crash-TIME.txt) for an exception that would end the process or a thread of the game's (the server's tick, a worker), with
/// the exception, the session (host or client, the map, the players) and the lines before it. A marker (running-PID.txt) says a
/// session is under way; a clean exit removes it, so a marker left by a process that is gone is a session that ended without one.
/// Nothing here may stop the game: every file error is swallowed, and the files are bounded in size and number.
/// No Godot: the dedicated server and the tests use it too.
/// </summary>
public sealed class CrashLog
{
    public const int KeepLines = 200, KeepReports = 10, ReportsPerSession = 5, MaxLineChars = 2000;
    public const int MaxExceptionChars = 64 * 1024;

    /// <summary>The game's, once it is installed; <see cref="Report"/> goes to it.</summary>
    public static CrashLog? Current { get; set; }

    /// <summary>A fault on a thread of the game's that was caught (the server's tick, a worker): a report, and the game goes on.</summary>
    public static void Report(string where, Exception e) => Current?.Write(where, e, fatal: false);

    public string Dir { get; }
    /// <summary>The build, the machine and the settings, as the log's header says them.</summary>
    public string Header { get; set; } = "";
    /// <summary>What the session is now (host or client, the map, the players); read when a report is written, on any thread.</summary>
    public Func<string>? Session { get; set; }

    private readonly object _lock = new();
    private readonly Queue<string> _lines = new();
    private readonly HashSet<string> _seen = [];
    private readonly int _pid;
    private readonly DateTime _start;
    private string? _marker;
    private int _written;
    private bool _fatal;

    public CrashLog(string dir, int pid, DateTime processStartUtc)
    {
        Dir = dir;
        _pid = pid;
        _start = processStartUtc;
    }

    /// <summary>Reports written this session.</summary>
    public int Written { get { lock (_lock) return _written; } }

    /// <summary>A line of the log (any thread); the last <see cref="KeepLines"/> go into a report.</summary>
    public void Line(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (_lock)
            foreach (var raw in text.TrimEnd('\n').Split('\n'))
            {
                _lines.Enqueue(raw.Length > MaxLineChars ? raw[..MaxLineChars] + " …" : raw);
                while (_lines.Count > KeepLines) _lines.Dequeue();
            }
    }

    public string[] LastLines() { lock (_lock) return [.. _lines]; }

    /// <summary>
    /// Writes a report (crash-TIME.txt) and returns its path; null when none was written: the same fault again this session, more
    /// than <see cref="ReportsPerSession"/> already, or the folder not writable. Any thread; never throws.
    /// </summary>
    public string? Write(string kind, Exception? e, bool fatal, string? detail = null)
    {
        try
        {
            string key = kind + "|" + (e is null ? detail : e.GetType().FullName + "|" + FirstFrame(e));
            lock (_lock)
            {
                if (!fatal && (!_seen.Add(key) || _written >= ReportsPerSession)) return null;
                if (fatal) _seen.Add(key);
                _written++;
                _fatal |= fatal;
            }
            string text = Text(kind, e, fatal, detail);
            Directory.CreateDirectory(Dir);
            var now = DateTime.Now;
            string path = Path.Combine(Dir, $"crash-{now:yyyy-MM-ddTHH.mm.ss}.txt");
            for (int n = 2; File.Exists(path) && n < 100; n++) path = Path.Combine(Dir, $"crash-{now:yyyy-MM-ddTHH.mm.ss}-{n}.txt");
            File.WriteAllText(path, LogPrivacy.Clean(text));
            Prune();
            lock (_lock) if (_marker is not null) TryAppend(_marker, $"report={Path.GetFileName(path)}\n");
            return path;
        }
        catch (Exception) { return null; }   // a report must never be the crash
    }

    /// <summary>A report's text.</summary>
    public string Text(string kind, Exception? e, bool fatal, string? detail = null)
    {
        var sb = new StringBuilder();
        sb.Append("I26 crash report\n");
        sb.Append(CultureInfo.InvariantCulture, $"time: {DateTime.Now:yyyy-MM-ddTHH:mm:sszzz}, {(DateTime.UtcNow - _start).TotalSeconds:0} s after the start\n");
        sb.Append($"what: {kind}{(fatal ? " (the process ends)" : " (caught; the game went on)")}\n");
        if (Header.Length > 0) sb.Append(Header.TrimEnd('\n')).Append('\n');
        string session;
        try { session = Session?.Invoke() ?? ""; }
        catch (Exception se) { session = $"(not read: {se.GetType().Name})"; }
        sb.Append("session: ").Append(session.Length > 0 ? session.TrimEnd('\n') : "none").Append('\n');
        if (detail is { Length: > 0 }) sb.Append(detail.TrimEnd('\n')).Append('\n');
        if (e is not null)
        {
            string ex = e.ToString();
            sb.Append("\nexception:\n").Append(ex.Length > MaxExceptionChars ? ex[..MaxExceptionChars] + "\n…" : ex).Append('\n');
        }
        var lines = LastLines();
        sb.Append(CultureInfo.InvariantCulture, $"\nthe log's last {lines.Length} lines:\n");
        foreach (var l in lines) sb.Append(l).Append('\n');
        return sb.ToString();
    }

    private static string FirstFrame(Exception e)
    {
        var st = e.StackTrace;
        if (string.IsNullOrEmpty(st)) return "";
        int nl = st.IndexOf('\n');
        return (nl < 0 ? st : st[..nl]).Trim();
    }

    /// <summary>Only the newest <see cref="KeepReports"/> reports stay.</summary>
    public void Prune()
    {
        try
        {
            foreach (var old in new DirectoryInfo(Dir).GetFiles("crash-*.txt").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(KeepReports))
                old.Delete();
        }
        catch (Exception) { }
    }

    /// <summary>How the session before this one ended, when it did not end cleanly or left reports.</summary>
    public sealed record Previous(bool Crashed, string? Report, string? Log);

    /// <summary>
    /// The session starts: the markers of sessions that are over are read and removed (one whose process still runs, another copy of
    /// the game on the same folder, is left alone), and this one's is written. Returns the latest finished session that crashed or
    /// left a report, or null. <paramref name="alive"/> says whether a process (id, start time) still runs.
    /// </summary>
    public Previous? Begin(Func<int, DateTime, bool>? alive = null)
    {
        alive ??= ProcessAlive;
        Previous? found = null;
        DateTime foundAt = DateTime.MinValue;
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var f in new DirectoryInfo(Dir).GetFiles("running-*.txt"))
            {
                var m = ReadMarker(f.FullName);
                if (m.Pid == _pid && m.Start == _start) continue;
                if (m.Pid != 0 && alive(m.Pid, m.Start)) continue;
                try { f.Delete(); } catch (Exception) { }
                if (!m.Clean || m.Report is not null)
                {
                    var at = m.Start == DateTime.MinValue ? f.LastWriteTimeUtc : m.Start;
                    if (found is null || at > foundAt)
                    {
                        string? report = m.Report is { } r && File.Exists(Path.Combine(Dir, r)) ? Path.Combine(Dir, r) : null;
                        found = new Previous(!m.Clean, report, PreviousLog());
                        foundAt = at;
                    }
                }
            }
            _marker = Path.Combine(Dir, $"running-{_pid}.txt");
            File.WriteAllText(_marker, $"pid={_pid}\nstart={_start.Ticks}\n");
        }
        catch (Exception) { }
        return found;
    }

    /// <summary>A clean exit: the marker goes (or says clean, when this session wrote reports, so the next start can point at them).</summary>
    public void End()
    {
        lock (_lock)
        {
            if (_marker is null || _fatal) return;
            try
            {
                if (_written == 0) File.Delete(_marker);
                else TryAppend(_marker, "clean=1\n");
            }
            catch (Exception) { }
            _marker = null;
        }
    }

    /// <summary>
    /// The logs of the runs before cleaned of folders and addresses (<see cref="LogPrivacy.CleanOldLogs"/>), after <see cref="Begin"/>.
    /// Not while another copy of the game runs on this folder: Godot may have moved the log that copy still writes.
    /// </summary>
    public int CleanOldLogs(string? home = null)
    {
        try { if (Directory.GetFiles(Dir, "running-*.txt").Any(f => Path.GetFileName(f) != $"running-{_pid}.txt")) return 0; }
        catch (Exception) { return 0; }
        return LogPrivacy.CleanOldLogs(Dir, home);
    }

    private static void TryAppend(string path, string text)
    {
        try { File.AppendAllText(path, text); } catch (Exception) { }
    }

    private readonly record struct Marker(int Pid, DateTime Start, bool Clean, string? Report);

    private static Marker ReadMarker(string path)
    {
        int pid = 0; DateTime start = DateTime.MinValue; bool clean = false; string? report = null;
        try
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.StartsWith("running-", StringComparison.Ordinal)) int.TryParse(name["running-".Length..], out pid);
            foreach (var line in File.ReadLines(path).Take(64))
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line[..eq], v = line[(eq + 1)..].Trim();
                if (k == "start" && long.TryParse(v, out long t) && t >= DateTime.MinValue.Ticks && t <= DateTime.MaxValue.Ticks) start = new DateTime(t, DateTimeKind.Utc);
                else if (k == "clean") clean = v == "1";
                else if (k == "report" && v.Length > 0 && v.IndexOfAny(['/', '\\']) < 0) report = v;
            }
        }
        catch (Exception) { }
        return new Marker(pid, start, clean, report);
    }

    /// <summary>The log of the session before this one: Godot moved it aside at this start (godotTIME.log, the newest of them).</summary>
    public string? PreviousLog()
    {
        try
        {
            return new DirectoryInfo(Dir).GetFiles("godot*.log").Where(f => f.Name != "godot.log")
                .OrderByDescending(f => f.Name, StringComparer.Ordinal).FirstOrDefault()?.FullName;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Whether the process of that id is the one that started then (a recycled id is another program).</summary>
    public static bool ProcessAlive(int pid, DateTime startUtc)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (p.HasExited) return false;
            return startUtc == DateTime.MinValue || Math.Abs((p.StartTime.ToUniversalTime() - startUtc).TotalSeconds) < 2;
        }
        catch (Exception) { return false; }
    }

    /// <summary>This process's start (UTC), as <see cref="ProcessAlive"/> compares it.</summary>
    public static DateTime ThisProcessStart()
    {
        try { using var p = System.Diagnostics.Process.GetCurrentProcess(); return p.StartTime.ToUniversalTime(); }
        catch (Exception) { return DateTime.UtcNow; }
    }
}
