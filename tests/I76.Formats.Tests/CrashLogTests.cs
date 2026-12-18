using I76.Formats.Diagnostics;
using Xunit;

namespace I76.Formats.Tests;

public sealed class CrashLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "i76-crashlog-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static readonly DateTime T0 = new(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);

    private static Exception Thrown(string message)
    {
        try { throw new InvalidOperationException(message); }
        catch (Exception e) { return e; }
    }

    [Fact]
    public void AReportHasTheExceptionTheSessionAndTheLastLines()
    {
        var log = new CrashLog(_dir, 100, T0) { Header = "=== I26 dev net 35 ===", Session = () => "network: client, arena m05" };
        for (int i = 0; i < CrashLog.KeepLines + 50; i++) log.Line($"line {i}");
        var path = log.Write("the server's tick failed", Thrown("boom"), fatal: false);
        Assert.NotNull(path);
        var text = File.ReadAllText(path!);
        Assert.Contains("=== I26 dev net 35 ===", text);
        Assert.Contains("session: network: client, arena m05", text);
        Assert.Contains("System.InvalidOperationException: boom", text);
        Assert.Contains($"line {CrashLog.KeepLines + 49}", text);
        Assert.DoesNotContain("line 49\n", text);   // only the last KeepLines
        Assert.Contains("line 50\n", text);
    }

    [Fact]
    public void TheSameFaultIsReportedOnceAndASessionWritesAFew()
    {
        var log = new CrashLog(_dir, 100, T0);
        var e = Thrown("same");
        Assert.NotNull(log.Write("worker", e, fatal: false));
        Assert.Null(log.Write("worker", e, fatal: false));
        for (int i = 0; i < 20; i++) log.Write("worker", null, fatal: false, detail: $"distinct {i}");
        Assert.Equal(CrashLog.ReportsPerSession, Directory.GetFiles(_dir, "crash-*.txt").Length);
        Assert.NotNull(log.Write("fatal", e, fatal: true));   // a fatal one is written past the budget
    }

    [Fact]
    public void OldReportsArePruned()
    {
        Directory.CreateDirectory(_dir);
        for (int i = 0; i < 15; i++) File.WriteAllText(Path.Combine(_dir, $"crash-2026-01-{i + 1:00}T00.00.00.txt"), "old");
        new CrashLog(_dir, 100, T0).Write("x", Thrown("new"), fatal: false);
        var left = Directory.GetFiles(_dir, "crash-*.txt").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(CrashLog.KeepReports, left.Count);
        Assert.DoesNotContain("crash-2026-01-01T00.00.00.txt", left);
    }

    [Fact]
    public void ACleanExitLeavesNoNotice()
    {
        var a = new CrashLog(_dir, 100, T0);
        Assert.Null(a.Begin((_, _) => false));
        a.End();
        Assert.Null(new CrashLog(_dir, 101, T0.AddMinutes(5)).Begin((_, _) => false));
    }

    [Fact]
    public void ASessionThatDiedIsFoundWithItsReportAndLog()
    {
        var a = new CrashLog(_dir, 100, T0);
        a.Begin((_, _) => false);
        var report = a.Write("unhandled exception", Thrown("dead"), fatal: true);
        // (no End: the process died). Godot moved its log aside at the next start
        File.WriteAllText(Path.Combine(_dir, "godot2026-12-18T10.05.00.log"), "the crashed run");
        File.WriteAllText(Path.Combine(_dir, "godot2026-12-17T09.00.00.log"), "an older run");
        File.WriteAllText(Path.Combine(_dir, "godot.log"), "this run");
        var b = new CrashLog(_dir, 101, T0.AddMinutes(5));
        var prev = b.Begin((_, _) => false);
        Assert.NotNull(prev);
        Assert.True(prev!.Crashed);
        Assert.Equal(report, prev.Report);
        Assert.EndsWith("godot2026-12-18T10.05.00.log", prev.Log);
        b.End();
        // the marker is used up: the start after a clean one sees nothing
        Assert.Null(new CrashLog(_dir, 102, T0.AddMinutes(9)).Begin((_, _) => false));
    }

    [Fact]
    public void ANativeCrashLeavesOnlyTheMarker()
    {
        new CrashLog(_dir, 100, T0).Begin((_, _) => false);
        var prev = new CrashLog(_dir, 101, T0.AddMinutes(5)).Begin((_, _) => false);
        Assert.True(prev!.Crashed);
        Assert.Null(prev.Report);
    }

    [Fact]
    public void ACleanSessionWithAReportIsNotACrash()
    {
        var a = new CrashLog(_dir, 100, T0);
        a.Begin((_, _) => false);
        var report = a.Write("worker", Thrown("caught"), fatal: false);
        a.End();
        var prev = new CrashLog(_dir, 101, T0.AddMinutes(5)).Begin((_, _) => false);
        Assert.NotNull(prev);
        Assert.False(prev!.Crashed);
        Assert.Equal(report, prev.Report);
    }

    [Fact]
    public void AnotherCopyStillRunningIsLeftAlone()
    {
        new CrashLog(_dir, 100, T0).Begin((_, _) => false);
        var b = new CrashLog(_dir, 101, T0.AddMinutes(1));
        Assert.Null(b.Begin((pid, start) => pid == 100 && start == T0));
        Assert.True(File.Exists(Path.Combine(_dir, "running-100.txt")));
    }

    [Fact]
    public void AMarkerOfGarbageOrAnUnwritableFolderNeverThrows()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "running-x.txt"), "start=99999999999999999999\nreport=../../etc/passwd\n");
        File.WriteAllBytes(Path.Combine(_dir, "running-7.txt"), [0xff, 0xfe, 0, 1, 2]);
        var prev = new CrashLog(_dir, 100, T0).Begin((_, _) => false);
        Assert.NotNull(prev);
        Assert.Null(prev!.Report);
        // a file where the folder should be: nothing is written, nothing thrown
        string blocked = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocked, "");
        var c = new CrashLog(blocked, 1, T0);
        Assert.Null(c.Begin((_, _) => false));
        Assert.Null(c.Write("x", Thrown("y"), fatal: true));
        c.End();
    }

    [Fact]
    public void ASessionProviderThatThrowsStillGivesAReport()
    {
        var log = new CrashLog(_dir, 100, T0) { Session = () => throw new NullReferenceException() };
        var path = log.Write("x", Thrown("y"), fatal: false);
        Assert.Contains("(not read: NullReferenceException)", File.ReadAllText(path!));
    }

    [Fact]
    public void ThisProcessIsAliveAndAnotherStartIsNot()
    {
        int pid = Environment.ProcessId;
        var start = CrashLog.ThisProcessStart();
        Assert.True(CrashLog.ProcessAlive(pid, start));
        Assert.False(CrashLog.ProcessAlive(pid, start.AddHours(-3)));
        Assert.False(CrashLog.ProcessAlive(int.MaxValue - 7, start));
    }
}
