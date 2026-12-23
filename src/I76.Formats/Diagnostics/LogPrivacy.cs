using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace I76.Formats.Diagnostics;

/// <summary>
/// Keeps people out of the game's log files, which players attach to public bug reports (docs/playing.md "Logs and bug reports").
/// The network's lines are cleaned as they are written (<see cref="Clean"/>): a player's name is "Player 1" (the same one all
/// session), an address "[address 1]" (or "[LAN address 1]"), a chat line its length. What the engine writes itself can still name
/// the player's home folder, so the logs of the runs before are cleaned at the next start (<see cref="CleanOldLogs"/>).
/// I76_LOG_NAMES=1 leaves everything in, for a developer's own tests. The dedicated server's console is its admin's and keeps names.
/// </summary>
public static partial class LogPrivacy
{
    public static bool Off { get; } = Environment.GetEnvironmentVariable("I76_LOG_NAMES") == "1";

    /// <summary>The last line of a log this has cleaned, so that it is not read again at every start.</summary>
    public const string CleanedMark = "(cleaned by I26: no home folder or addresses)";

    /// <summary>What marks a bot's name (it stays: it is nobody's).</summary>
    public const string BotSuffix = " (bot)";

    private static readonly object Lock = new();
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Addresses = new(StringComparer.Ordinal);
    private static Regex? _names;

    /// <summary>A player's name, met on the wire or given here: no line cleaned from now on says it.</summary>
    public static void Learn(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.EndsWith(BotSuffix, StringComparison.Ordinal)) return;
        lock (Lock)
        {
            // a server that sees names without end keeps the first ones apart and the rest as one
            if (Names.ContainsKey(name) || Names.Count >= 2000) return;
            Names[name] = $"Player {Names.Count + 1}";
            _names = null;
        }
    }

    /// <summary>A line (or a report) without the names learnt, addresses, chat and the home folder.</summary>
    public static string Clean(string text)
    {
        if (Off) return text;
        lock (Lock)
        {
            if (Names.Count > 0)
            {
                // the longest first: "Jane Doe" before "Jane"
                _names ??= new Regex(@"(?<!\w)(?:" + string.Join("|", Names.Keys.OrderByDescending(n => n.Length).Select(Regex.Escape)) + @")(?!\w)", RegexOptions.CultureInvariant);
                text = _names.Replace(text, m => Names[m.Value]);
            }
        }
        text = Chat().Replace(text, m => $"{m.Groups[1].Value}({m.Groups[2].Length} characters)");
        return Scrub(text, Home);
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Home folders and network addresses out of a text.</summary>
    public static string Scrub(string text, string? home)
    {
        if (home is { Length: > 3 })
            foreach (var h in new[] { home, home.Replace('\\', '/') }.Distinct())
                text = text.Replace(h, "~", StringComparison.OrdinalIgnoreCase);
        text = HomeFolder().Replace(text, "$1[user]");
        text = V4().Replace(text, m => Address(m.Value));
        return V6().Replace(text, m => m.Value.Count(c => c == ':') > 2 ? Address(m.Value) : m.Value);
    }

    /// <summary>An address's stand-in; what is no address (or this machine's own, which says nothing) stays.</summary>
    private static string Address(string s)
    {
        if (!IPAddress.TryParse(s, out var ip) || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return s;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        string key = ip.ToString();
        lock (Lock)
        {
            if (Addresses.TryGetValue(key, out var a)) return a;
            string kind = Local(ip) ? "LAN address" : "address";
            if (Addresses.Count >= 2000) return $"[{kind}]";
            return Addresses[key] = $"[{kind} {Addresses.Count + 1}]";
        }
    }

    private static bool Local(IPAddress ip)
    {
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>
    /// Cleans the folder's logs of runs that are over (godotTIME.log; godot.log is this run's) of home folders and addresses, each once.
    /// A log that cannot be read or written is left. Any thread; never throws. Returns how many it rewrote.
    /// </summary>
    public static int CleanOldLogs(string dir, string? home = null)
    {
        if (Off) return 0;
        int n = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).GetFiles("godot*.log"))
                if (!f.Name.Equals("godot.log", StringComparison.OrdinalIgnoreCase) && !Marked(f)) n += CleanFile(f, home ?? Home) ? 1 : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return n;
    }

    private static bool Marked(FileInfo f)
    {
        try
        {
            using var s = f.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int k = (int)Math.Min(s.Length, CleanedMark.Length + 2);
            s.Seek(-k, SeekOrigin.End);
            var b = new byte[k];
            s.ReadExactly(b);
            return Encoding.UTF8.GetString(b).TrimEnd().EndsWith(CleanedMark, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }   // not readable: not ours to touch
    }

    private static bool CleanFile(FileInfo f, string home)
    {
        string tmp = f.FullName + ".tmp";
        try
        {
            var at = f.LastWriteTimeUtc;
            // Godot writes "\n"; a line at a time, so a log that ran away does not fill the memory
            using (var r = new StreamReader(f.FullName, Encoding.UTF8))
            using (var w = new StreamWriter(tmp, false, new UTF8Encoding(false)) { NewLine = "\n" })
            {
                while (r.ReadLine() is { } line) w.WriteLine(Scrub(line, home));
                w.WriteLine(CleanedMark);
            }
            File.Move(tmp, f.FullName, true);
            File.SetLastWriteTimeUtc(f.FullName, at);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (Exception) { }
            return false;
        }
    }

    [GeneratedRegex(@"(\bchat: (?:Player \d+|[^:\n]*): )(.+)")] private static partial Regex Chat();
    [GeneratedRegex(@"((?:[A-Za-z]:)?[\\/](?:Users|home)[\\/])(?!\[user\])[^\\/\n:""']+", RegexOptions.IgnoreCase)] private static partial Regex HomeFolder();
    [GeneratedRegex(@"(?<![\w.]|Version=)\d{1,3}(?:\.\d{1,3}){3}(?![\w.]*\w)")] private static partial Regex V4();
    [GeneratedRegex(@"(?<![\w:])[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,7}(?:\d{0,3}(?:\.\d{1,3}){3})?(?![\w:])")] private static partial Regex V6();
}
