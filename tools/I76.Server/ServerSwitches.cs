namespace I76.ServerTool;

/// <summary>i26-server's switches whose default is on, each turned off by its --no- form.</summary>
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

    private static int LastIndex(IReadOnlyList<string> args, string flag)
    {
        for (int i = args.Count - 1; i >= 0; i--)
            if (args[i] == flag) return i;
        return -1;
    }
}
