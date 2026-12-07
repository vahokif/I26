namespace I76.Server;

/// <summary>The spectator feed on the game's socket (docs/spectator-feed.md; <see cref="SpectatorFeedHost"/>).</summary>
public sealed partial class NetMeleeServer
{
    /// <summary>Null with <see cref="ServerOptions.SpectatorFeed"/> off: the port answers none of it.</summary>
    private readonly SpectatorFeedHost? _spectators;
    internal SpectatorFeedHost? Spectators => _spectators;

    /// <summary>The spectator feed's readers now (0 with it off).</summary>
    public int SpectatorReaders => _spectators?.Readers ?? 0;

    /// <summary>
    /// The spectator feed's first reader: the observation from now on, as <see cref="StartObserving"/> (what the host counts starts
    /// here), without the control channel's CB copy, which only a control channel takes.
    /// </summary>
    internal void StartObservingFeed()
    {
        lock (_lock) Host.StartObserving();
    }
}
