using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace I76.Formats.Diagnostics;

/// <summary>
/// A GitHub issue made from a crash (the main menu's notice, docs/playing.md "Logs and bug reports"). A link to GitHub's new-issue
/// page can fill in the title and the text but not attach a file, and a link can only be so long, so the page gets what matters most
/// (<see cref="Url"/>: the build, the machine, the error and its first frames) and the whole report goes on the clipboard
/// (<see cref="Full"/>) for the player to paste under it. Nothing is sent: the player reads the page and submits it, or not.
/// The issue is public, so home folders and network addresses are taken out (<see cref="Scrub"/>).
/// </summary>
public sealed partial record IssueReport(string Title, string Excerpt, string Full)
{
    public const string NewIssue = "https://github.com/vahokif/I26/issues/new";
    /// <summary>The longest link made: Windows opens links of up to about 2080 characters (GitHub itself takes some 8000).</summary>
    public const int MaxUrl = 2000;
    /// <summary>The longest text for the clipboard: an issue holds 65536 characters.</summary>
    public const int MaxFull = 60000;
    private const int MaxTitle = 110;

    /// <summary>The issue for the last session: its crash report when it wrote one, else its log (a crash of the engine's own is in there). Null when neither can be read.</summary>
    public static IssueReport? From(CrashLog.Previous p, string? home = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var path in new[] { p.Report, p.Log })
            if (path is not null && Read(path) is { Length: > 0 } text) return Make(text, path == p.Report, p.Crashed, home);
        return null;
    }

    /// <summary>The issue for a crash report's or a log's text.</summary>
    public static IssueReport Make(string text, bool report, bool crashed, string? home)
    {
        text = Scrub(text.ReplaceLineEndings("\n"), home);
        var excerpt = report ? ReportExcerpt(text) : LogExcerpt(text);
        string? error = report ? excerpt.SkipWhile(l => l != "exception:").Skip(1).FirstOrDefault(l => l.Length > 0)
            : excerpt.FirstOrDefault(l => l.StartsWith("handle_crash:", StringComparison.Ordinal))?["handle_crash:".Length..].Trim();
        string title = (crashed ? "Crash" : "Error") + ": " + (error ?? (crashed ? "the game closed unexpectedly" : "the game recorded an error"));
        if (title.Length > MaxTitle) title = title[..Cut(title, MaxTitle)] + "…";
        if (text.Length > MaxFull)
        {
            // the start (the build and the machine) and the end (what went wrong)
            const int head = 6000;
            int from = Cut(text, text.Length - (MaxFull - head));
            text = text[..Cut(text, head)] + "\n[…]\n" + text[from..];
        }
        string full = $"<details><summary>{(report ? "Crash report" : "Log")}</summary>\n\n````\n{text.TrimEnd('\n')}\n````\n\n</details>\n";
        return new IssueReport(title, string.Join("\n", excerpt), full);
    }

    /// <summary>GitHub's new-issue page with the title and the text filled in; the excerpt loses lines from its end until the link fits.</summary>
    public string Url()
    {
        var lines = Excerpt.Split('\n').ToList();
        while (true)
        {
            string url = $"{NewIssue}?title={Uri.EscapeDataString(Title)}&body={Uri.EscapeDataString(Body(lines))}";
            if (url.Length <= MaxUrl || lines.Count == 0) return url;
            lines.RemoveAt(lines.Count - 1);
        }
    }

    private static string Body(List<string> lines) =>
        "**What were you doing?** (mission or arena; single player, host or joiner)\n\n\n"
        + "**Full report:** paste it here (Ctrl+V: I26 put it on your clipboard), or drag the file in from the logs folder\n\n\n"
        + (lines.Count > 0 ? "````\n" + string.Join("\n", lines) + "\n````\n" : "");

    /// <summary>A report's own part: all before the log's last lines.</summary>
    private static List<string> ReportExcerpt(string text)
    {
        int end = text.IndexOf("\nthe log's last ", StringComparison.Ordinal);
        return Shorten((end < 0 ? text : text[..end]).Split('\n').Skip(1));   // without "I26 crash report"
    }

    /// <summary>A log's header (from "=== I26"), then the engine's crash backtrace, or its last lines when there is none.</summary>
    private static List<string> LogExcerpt(string text)
    {
        var lines = text.TrimEnd('\n').Split('\n');
        int start = Array.FindIndex(lines, l => l.StartsWith("=== I26", StringComparison.Ordinal));
        var header = start < 0 ? [] : lines.Skip(start).Take(5).ToList();
        int crash = Array.FindLastIndex(lines, l => l.StartsWith("handle_crash:", StringComparison.Ordinal));
        var rest = crash >= 0 ? lines.Skip(crash) : lines.Skip(Math.Max(start < 0 ? 0 : start + 5, lines.Length - 12));
        return Shorten(header.Append("").Concat(rest));
    }

    /// <summary>Lines made short for the link: no source folders, no log folder, none of the crash handler's advice to report it.</summary>
    private static List<string> Shorten(IEnumerable<string> lines) =>
        [.. lines.Where(l => !l.StartsWith("log: ", StringComparison.Ordinal) && !l.StartsWith("Dumping the backtrace", StringComparison.Ordinal)
                && !l.StartsWith("Please report this I26 crash", StringComparison.Ordinal))
            .Select(l => SourceFolder().Replace(l, "$1"))
            .Select(l => l.Length > 300 ? l[..Cut(l, 300)] + "…" : l)];

    /// <summary>Home folders and network addresses out of a text that goes public.</summary>
    public static string Scrub(string text, string? home)
    {
        if (home is { Length: > 3 })
            foreach (var h in new[] { home, home.Replace('\\', '/') }.Distinct())
                text = text.Replace(h, "~", StringComparison.OrdinalIgnoreCase);
        text = HomeFolder().Replace(text, "$1[user]");
        text = V4().Replace(text, m => IPAddress.TryParse(m.Value, out _) ? "[address]" : m.Value);
        return V6().Replace(text, m => m.Value.Count(c => c == ':') > 2 && IPAddress.TryParse(m.Value, out _) ? "[address]" : m.Value);
    }

    /// <summary>A cut at <paramref name="at"/> that does not split a surrogate pair (half of one cannot go into a link).</summary>
    private static int Cut(string s, int at) => at > 0 && at < s.Length && char.IsLowSurrogate(s[at]) ? at - 1 : at;

    private static string? Read(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int max = 4 << 20;   // a log that ran away: its start and its end
            if (f.Length <= max) { using var r = new StreamReader(f, Encoding.UTF8); return r.ReadToEnd(); }
            var head = new byte[64 << 10];
            f.ReadExactly(head);
            var tail = new byte[max];
            f.Seek(-max, SeekOrigin.End);
            f.ReadExactly(tail);
            return Encoding.UTF8.GetString(head) + "\n" + Encoding.UTF8.GetString(tail);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"(?:[A-Za-z]:|~)?[\\/][^:()\n]*[\\/]([^\\/:()\n]+:(?:line )?\d+)")] private static partial Regex SourceFolder();
    [GeneratedRegex(@"((?:[A-Za-z]:)?[\\/](?:Users|home)[\\/])[^\\/\n:""']+", RegexOptions.IgnoreCase)] private static partial Regex HomeFolder();
    [GeneratedRegex(@"(?<![\w.])\d{1,3}(?:\.\d{1,3}){3}(?![\w.]*\w)")] private static partial Regex V4();
    [GeneratedRegex(@"(?<![\w:])[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,7}(?![\w:])")] private static partial Regex V6();
}
