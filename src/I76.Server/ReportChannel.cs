namespace I76.Server;

/// <summary>
/// One of the reports of the control channel and the spectator feed (docs/server-control.md, docs/spectator-feed.md: the roster, the
/// observation, the CB, and the roster's optional readings). An exception thrown while one is collected, serialized or written drops that sample (or that field: <see cref="Optional"/>)
/// and is logged, the first time with its stack and then at most once a minute; the next sample is tried as usual. Only the reports
/// run in it: never a command, the network or a simulation step, whose failures are the server's own.
/// </summary>
public sealed class ReportChannel(string name, Action<string>? log = null)
{
    private long nextDiagnostic;
    private bool stackLogged;

    /// <summary>The reading, or null when it failed.</summary>
    public T? Optional<T>(Func<T?> read) where T : class
    {
        T? result = null;
        Try(() => result = read());
        return result;
    }

    public int? OptionalValue(Func<int?> read)
    {
        int? result = null;
        Try(() => result = read());
        return result;
    }

    /// <summary>Runs the report; false when it threw.</summary>
    public bool Try(Action report)
    {
        try { report(); return true; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException or AccessViolationException))
        {
            long now = Environment.TickCount64;
            if (now >= nextDiagnostic)
            {
                nextDiagnostic = now + 60_000;
                string what = stackLogged ? $"{error.GetType().Name}: {error.Message}" : error.ToString();
                stackLogged = true;
                (log ?? Console.Error.WriteLine)($"Reporting error [{name}]; retrying on the next sample: {what}");
            }
            return false;
        }
    }
}
