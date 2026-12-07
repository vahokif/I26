using System.Diagnostics;
using LiteNetLib;

namespace I76.Server;

/// <summary>
/// What the control channel (docs/server-control.md) reads and asks of the server besides the observation: the drivers' order of
/// arrival, the time limit's extension, and a map change or restart that keeps the connected drivers. Only i26-server's
/// control channel uses it; the joins are kept only with <see cref="ServerOptions.Observe"/>.
/// </summary>
public sealed partial class NetMeleeServer
{
    /// <summary>
    /// The observation from now on (<see cref="ServerOptions.Observe"/>, and the CB's copy), in a game under way: what the host
    /// counts and keeps (the tallies, the arrivals, the console's and the lobby chat's copies) starts here, the damaged scenery
    /// is read whole. The rounds after keep it; it is not turned off again.
    /// </summary>
    public void StartObserving()
    {
        lock (_lock)
        {
            Host.StartObserving();
            ObserveCb = true;
        }
    }

    /// <summary>
    /// A player's arrival: its order on this server, the name it came in with and its address (<see cref="Ip"/>, the control channel's;
    /// the spectator feed has only <see cref="AddressPrefix"/>).
    /// </summary>
    public sealed record HumanJoin(long Sequence, string Name, string? Ip = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? AddressPrefix = null);
    private readonly Queue<HumanJoin> _recentJoins = new();
    // a connection keeps its number after the list of arrivals has moved on
    private readonly Dictionary<int, long> _joinSequences = [];
    private long _joinSequence;
    /// <summary>The last 64 arrivals, oldest first.</summary>
    public HumanJoin[] RecentJoins { get { lock (_lock) return [.. _recentJoins]; } }

    /// <summary>The arrival number of a seat's connection (0: none, or not observed).</summary>
    public long HumanJoinSequence(Seat seat)
    {
        lock (_lock) return seat.Connection is NetPeer peer ? _joinSequences.GetValueOrDefault(peer.Id) : 0;
    }

    /// <summary>The arrival number of the lobby player with this id (0: none).</summary>
    public long LobbyHumanJoinSequence(int id)
    {
        lock (_lock) return _lobby.Find(m => m.Id == id) is { } member ? _joinSequences.GetValueOrDefault(member.Peer.Id) : 0;
    }

    /// <summary>A connection's first seat or lobby place (a round change's re-seating is not an arrival).</summary>
    private void NoteArrival(NetPeer peer, string name)
    {
        _joinSequences[peer.Id] = ++_joinSequence;
        var address = peer.Address.IsIPv4MappedToIPv6 ? peer.Address.MapToIPv4() : peer.Address;
        _recentJoins.Enqueue(new(_joinSequence, name, address.ToString()));
        if (_recentJoins.Count > 64) _recentJoins.Dequeue();
    }

    private SpectatorFeed _feed = new();

    /// <summary>The observation's copy of the in-game console (<see cref="SpectatorFeed"/>). Under the lock.</summary>
    internal ObservedFeed? ObserveFeed() => _feed.Capture(Host);

    /// <summary>When an administrator last extended the time limit (<see cref="AdminExtend"/>), and by how many minutes; none in a new round.</summary>
    public DateTime? ExtensionAt { get; private set; }
    public int ExtensionMinutes { get; private set; }

    /// <summary>The seconds left of a melee's time limit; null without one, or once the melee is over.</summary>
    public int? RemainingSeconds
    {
        get
        {
            lock (_lock)
                return Host.Mode is MeleeMode m && m.Game.Rules.TimeLimit > 0 && !Host.Over && !m.Ended && Host.Setup.Script is { } script
                    ? Math.Max(0, (int)Math.Ceiling(m.Game.Rules.TimeLimit - script.Host.Now)) : null;
        }
    }

    /// <summary>
    /// An administrator adds 1 to 15 minutes to the melee's time limit (the clients are told in chat; their HUD's clock still counts
    /// to the limit their accept gave). Null when done, else why not.
    /// </summary>
    public string? AdminExtend(int minutes)
    {
        lock (_lock)
        {
            if (minutes is < 1 or > 15) return "Choose 1–15 minutes.";
            if (RemainingSeconds is not > 0 || Host.Mode is not MeleeMode melee) return "No active map timer to extend.";
            melee.Game.Rules.TimeLimit += minutes * 60;
            ExtensionAt = DateTime.UtcNow;
            ExtensionMinutes = minutes;
            Log?.Invoke($"the time limit is extended by {minutes} min to {melee.Game.Rules.TimeLimit:0} s");
            Chat($"*** The time limit has been extended by {minutes} minute{(minutes == 1 ? "" : "s")}");
            return null;
        }
    }

    // the connections a reset carried in the middle of a round: their first inputs on the new map are checked (SeatIn)
    private readonly HashSet<int> _carriedMidRound = [];

    /// <summary>
    /// The control channel's map change: <paramref name="arena"/> (a melee's arena, a co-op game's mission) starts now as a new round,
    /// the connected drivers carried into it as between rounds (their seats, cars and teams; a custom map is offered first), the scores
    /// starting again; a rotation goes on from it. <paramref name="sameArena"/>: only a restart of the arena being played.
    /// <paramref name="carryTime"/>: a melee without rounds keeps the time left of its limit (none: refused once it ran out).
    /// A co-op game changes its mission only while nobody is seated (in its lobby, or empty). Returns the new round's number, or −1
    /// when it was not done (a join under way, a refused change, an arena that could not be built).
    /// </summary>
    public int ResetPlaylist(string arena, bool sameArena = false, bool carryTime = false)
    {
        lock (_lock)
        {
            // a join under way still expects the old arena (its accept, its map offer)
            if (_waiting.Count != 0 || _requests.Count != 0 || _invites.Count != 0) return -1;
            arena = RoundPlan.Normalize(arena);
            if (arena.Length == 0 || sameArena && !Host.Arena.Equals(arena, StringComparison.OrdinalIgnoreCase)) return -1;
            var old = Host.Options;
            ServerOptions next;
            if (old.Coop is not null)
            {
                if (_byPeer.Count != 0 || carryTime) return -1;
                next = old with { Coop = arena.ToLowerInvariant(), Arena = arena.ToLowerInvariant(), Seed = unchecked(old.Seed + 1) };
            }
            else
            {
                next = RoundPlan.Next(old with { Rotation = [arena] }) with { Rotation = old.Rotation };
                if (carryTime)
                {
                    if (CarriesOn || Host.Over || Host.Setup.Script is not { } script) return -1;
                    float left = Host.MatchTimeLimit - script.Host.Now;
                    if (Host.MatchTimeLimit > 0 && left <= 0) return -1;
                    next = next with { TimeLimit = Host.MatchTimeLimit > 0 ? left : 0 };
                }
            }
            if (!StartRound(next, fallback: false, midRound: !Host.Over)) return -1;
            if (Options.Coop is not null && Options.Lobby && _byPeer.Count == 0) { _lobbyOpen = true; SendLobby(); }
            return Round;
        }
    }
}
