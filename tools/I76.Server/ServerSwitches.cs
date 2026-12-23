namespace I76.ServerTool;

/// <summary>i26-server's switches that have a --no- form.</summary>
public static class ServerSwitches
{
    /// <summary>
    /// Smooth Terrain (docs/deviations.md): on unless --no-smooth-terrain, as the game's host form. --smooth-terrain, which turned it
    /// on when it was off by default, is still taken; given both, the later one counts.
    /// </summary>
    public static bool SmoothTerrain(IReadOnlyList<string> args)
    {
        int on = LastIndex(args, "--smooth-terrain"), off = LastIndex(args, "--no-smooth-terrain");
        return off < 0 || on > off;
    }

    /// <summary>
    /// The Christmas extras (docs/hidden-content.md §7): unlocked from 20 December to 6 January by the server's own date, any day with --hohoho,
    /// or as the environment's I76_CHRISTMAS (1, 0) forces it. They play only with --hidden as well.
    /// </summary>
    public static bool Christmas(IReadOnlyList<string> args, string? environment, DateTime now) =>
        I76.Formats.Festive.Christmas.Unlocked(I76.Formats.Festive.Christmas.ForcedBy(environment), typed: args.Contains("--hohoho"), now);

    /// <summary>The line to start with when --hohoho cannot do anything: Hidden Weapons &amp; Cars is off. Null when there is nothing to say.</summary>
    public static string? ChristmasNotice(IReadOnlyList<string> args) =>
        args.Contains("--hohoho") && !args.Contains("--hidden") ? "--hohoho needs --hidden (Hidden Weapons & Cars) too: without it Santa stays at home" : null;

    private static int LastIndex(IReadOnlyList<string> args, string flag)
    {
        for (int i = args.Count - 1; i >= 0; i--)
            if (args[i] == flag) return i;
        return -1;
    }
}
