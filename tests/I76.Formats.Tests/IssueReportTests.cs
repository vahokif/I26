using I76.Formats.Diagnostics;
using Xunit;

namespace I76.Formats.Tests;

public class IssueReportTests
{
    private const string Header = "=== I26 0.14.0, network protocol 35, started 2026-12-18T01:31:16+01:00 ===\nos: Windows 10.0.26100 (x86_64), .NET 8.0.31, Godot 4.7.2\n"
        + "gpu: NVIDIA GeForce RTX 3060 (NVIDIA), driver 32.0.15.6094\nrenderer: forward_plus, vulkan 1.4.312 (setting Auto)\nlook: modern, Smooth Terrain on (hosting on)\n"
        + "log: C:\\Users\\Jane Doe\\AppData\\Roaming\\I26\\logs\n";

    private static string Report(int frames, string message = "boom") => "I26 crash report\ntime: 2026-12-18T01:31:20+01:00, 5 s after the start\nwhat: x (the process ends)\n" + Header
        + "session: playing m05\nnetwork: client of 203.0.113.7:21976\n\nexception:\nSystem.InvalidOperationException: " + message + "\n"
        + string.Concat(Enumerable.Range(0, frames).Select(i => $"   at I76.Game.Some.Thing{i}() in C:\\Users\\Jane Doe\\src\\I26\\game\\Thing.cs:line {i}\n"))
        + "\nthe log's last 1 lines:\nplayer connected from [2001:db8::17]:21976\n";

    private static string Body(string url) => Uri.UnescapeDataString(url[(url.IndexOf("&body=", StringComparison.Ordinal) + 6)..]);

    [Fact]
    public void AReportFillsInTheTitleAndTheErrorAndTheRestIsForTheClipboard()
    {
        var r = IssueReport.Make(Report(3), report: true, crashed: true, home: @"C:\Users\Jane Doe");
        Assert.Equal("Crash: System.InvalidOperationException: boom", r.Title);
        string url = r.Url(), body = Body(url);
        Assert.StartsWith(IssueReport.NewIssue + "?title=Crash%3A%20System.InvalidOperationException%3A%20boom&body=", url);
        Assert.Contains("I26 0.14.0", body);
        Assert.Contains("driver 32.0.15.6094", body);
        Assert.Contains("at I76.Game.Some.Thing2() in Thing.cs:line 2", body);
        Assert.DoesNotContain("the log's last", body);
        Assert.Contains("the log's last 1 lines:", r.Full);
    }

    [Fact]
    public void NothingPersonalGoesOnThePage()
    {
        foreach (var home in new[] { @"C:\Users\Jane Doe", null })
        {
            var r = IssueReport.Make(Report(3), true, true, home);
            foreach (var s in new[] { Body(r.Url()), r.Full })
            {
                Assert.DoesNotContain("Jane", s);
                Assert.DoesNotContain("203.0.113.7", s);
                Assert.DoesNotContain("2001:db8", s);
            }
        }
        Assert.Equal("/home/[user]/games at 12:34:56, 1.4.312, std::x, [address]:80", IssueReport.Scrub("/home/jane/games at 12:34:56, 1.4.312, std::x, 10.0.0.2:80", null));
    }

    [Theory]
    [InlineData(400, "boom")]
    [InlineData(5, "ééé 日本語 🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗🚗")]
    public void TheLinkIsShortEnoughForWindows(int frames, string message)
    {
        string url = IssueReport.Make(Report(frames, message), true, true, null).Url();
        Assert.InRange(url.Length, 1, IssueReport.MaxUrl);
        Assert.Contains("I26 0.14.0", Body(url));
        Assert.EndsWith("````\n", Body(url));
    }

    [Fact]
    public void AnEngineCrashIsReadFromTheLog()
    {
        string log = "Godot Engine v4.7.2\n" + Header + string.Concat(Enumerable.Repeat("a line of play\n", 20000))
            + "handle_crash: Program crashed with signal 11\nEngine version: Godot\nDumping the backtrace. Please include this when reporting the bug on: x\n[1] libvulkan_radeon.so(+0x1234)\n-- END OF C++ BACKTRACE --\n";
        var r = IssueReport.Make(log, report: false, crashed: true, home: null);
        Assert.Equal("Crash: Program crashed with signal 11", r.Title);
        string body = Body(r.Url());
        Assert.Contains("I26 0.14.0", body);
        Assert.Contains("[1] libvulkan_radeon.so", body);
        Assert.DoesNotContain("a line of play", body);
        Assert.DoesNotContain("Dumping", body);
        Assert.InRange(r.Full.Length, 1, 65536);
        Assert.Contains("I26 0.14.0", r.Full);
        Assert.Contains("libvulkan_radeon.so", r.Full);
    }

    [Fact]
    public void ACleanLogOfASessionThatWasKilledSaysSo() =>
        Assert.Equal("Crash: the game closed unexpectedly", IssueReport.Make(Header + "sky made\n", false, true, null).Title);

    [Fact]
    public void NoFilesIsNoReport() => Assert.Null(IssueReport.From(new CrashLog.Previous(true, "/nonexistent/crash.txt", null)));
}
