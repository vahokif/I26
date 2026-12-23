using System.Text.RegularExpressions;
using I76.Formats.Diagnostics;
using Xunit;

namespace I76.Formats.Tests;

public sealed class LogPrivacyTests : IDisposable
{
    private const string Homes = "/" + "home";   // apart, for PublicTreeTests
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "i76-logprivacy-" + Guid.NewGuid().ToString("N"));
    public LogPrivacyTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void ANameIsTheSamePlayerInEveryLine()
    {
        LogPrivacy.Learn("Zed Quux");
        LogPrivacy.Learn("Zed");
        LogPrivacy.Learn("[TAG] Zoë.*");
        string a = LogPrivacy.Clean("Zed Quux connected"), b = LogPrivacy.Clean("kill: Zed destroyed by Zed Quux (Zedder's)"), c = LogPrivacy.Clean("leave: [TAG] Zoë.* (slot 3)");
        Assert.Matches(@"^Player \d+ connected$", a);
        string quux = a[..^" connected".Length];
        var m = Regex.Match(b, @"^kill: (Player \d+) destroyed by (Player \d+) \(Zedder's\)$");
        Assert.True(m.Success, b);
        Assert.Equal(quux, m.Groups[2].Value);
        Assert.NotEqual(quux, m.Groups[1].Value);
        Assert.Matches(@"^leave: Player \d+ \(slot 3\)$", c);
    }

    [Fact]
    public void AChatLineIsItsLength()
    {
        LogPrivacy.Learn("Xaviera");
        Assert.Matches(@"^\[server\] chat: Player \d+: \(22 characters\)$", LogPrivacy.Clean("[server] chat: Xaviera: my number is: 555 1234"));
        Assert.Equal("chat: server: (5 characters)", LogPrivacy.Clean("chat: server: hello"));
    }

    [Fact]
    public void AddressesAreNumberedAndVersionsStay()
    {
        string s = LogPrivacy.Scrub("from 203.0.113.7:21976, 192.168.1.5:80, [2001:db8::17]:21976, again 203.0.113.7", null);
        var m = Regex.Match(s, @"^from (\[address \d+\]):21976, \[LAN address \d+\]:80, \[\[address \d+\]\]:21976, again (\[address \d+\])$");
        Assert.True(m.Success, s);
        Assert.Equal(m.Groups[1].Value, m.Groups[2].Value);
        foreach (var same in new[] { "at 12:34:56, 2026-12-18T01:31:16+01:00", "vulkan 1.4.363, driver 32.0.15.6094", "Version=8.0.0.0", "std::vector", "127.0.0.1:21976", "0.0.0.0" })
            Assert.Equal(same, LogPrivacy.Scrub(same, null));
        Assert.Equal($"C:\\Users\\[user]\\I26, {Homes}/[user]/x, ~/y", LogPrivacy.Scrub($"C:\\Users\\Jane Doe\\I26, {Homes}/jane/x, /data/jd/y", "/data/jd"));
    }

    [Fact]
    public void TheLogsOfRunsBeforeAreCleanedOnce()
    {
        string old = Path.Combine(_dir, "godot2026-12-18T01.29.31.log"), now = Path.Combine(_dir, "godot.log");
        File.WriteAllText(old, $"log: {Homes}/jane/logs\npeer 203.0.113.9:1\n");
        File.WriteAllText(now, $"log: {Homes}/jane/logs\n");
        var at = new DateTime(2026, 12, 18, 1, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(old, at);
        var log = new CrashLog(_dir, 100, at);
        File.WriteAllText(Path.Combine(_dir, "running-7.txt"), "");
        Assert.Equal(0, log.CleanOldLogs("/none"));   // another copy of the game may still write it
        File.Delete(Path.Combine(_dir, "running-7.txt"));
        Assert.Equal(1, log.CleanOldLogs("/none"));
        Assert.Matches("^log: " + Homes + @"/\[user\]/logs\npeer \[address \d+\]:1\n" + Regex.Escape(LogPrivacy.CleanedMark) + "\n$", File.ReadAllText(old));
        Assert.Equal(at, File.GetLastWriteTimeUtc(old));
        Assert.Contains("jane", File.ReadAllText(now));
        Assert.Equal(0, log.CleanOldLogs("/none"));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public void ACrashReportNamesNobody()
    {
        LogPrivacy.Learn("Wilhelmina");
        var log = new CrashLog(_dir, 100, DateTime.UtcNow) { Session = () => "players: Wilhelmina (slot 1)" };
        log.Line("peer 203.0.113.7:21976");
        string text = File.ReadAllText(log.Write("x", new InvalidOperationException("Wilhelmina's car"), false)!);
        Assert.DoesNotContain("Wilhelmina", text);
        Assert.DoesNotContain("203.0.113.7", text);
    }
}
