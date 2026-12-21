using System.Globalization;
using I76.Net;
using LiteNetLib;

namespace I76.Server;

/// <summary>
/// The dedicated server's chat commands (docs/multiplayer.md "Chat commands and votes"). A chat line starting with "/" is the
/// server's: it is not relayed, and the answer goes to its sender alone. /next, /previous, /random, a map picked in /maps
/// (<see cref="MapBrowser"/>), /extend and a co-op game's /retry open a vote, which passes on a strict majority of the players connected (the
/// proposer's yes counted) within <see cref="VoteSeconds"/>. The server's own lines are console notices
/// (<see cref="ServerChat.Label"/>). A listen host's game has none of this: the host picks its maps.
/// </summary>
public sealed partial class NetMeleeServer
{
    public const double VoteSeconds = 30;
    public const int MaxExtendMinutes = 15;
    public const string VotesOff = "Votes are off on this server.";
    // two lines, each within the chat's Protocol.MaxChat
    public const string ChatHelp = "Commands: /map, /maps [search], /time, /go, /next, /previous, /random, /extend 1-15, /retry, /yes, /no.";
    public const string DriverHelp = "Your driving: /stats (this map), /last (your last life), /car (your build). /help repeats this.";

    /// <summary>An open proposal: minutes to add, or a map to play (<see cref="Retry"/>: the co-op mission being played, again).</summary>
    private sealed record MapVote(NetPeer Proposer, int Minutes, string? Target, string Proposal, double Started, HashSet<NetPeer> Yes, HashSet<NetPeer> No, bool Retry = false);
    private MapVote? _mapVote;
    /// <summary>A player whose proposal was rejected or ran out proposes again only after <see cref="VoteSeconds"/> (server clock).</summary>
    private readonly Dictionary<NetPeer, double> _proposeAfter = [];

    /// <summary>The chat commands and announcements are on: a dedicated server's.</summary>
    private bool ServerCommands => !Options.ListenHost;

    /// <summary>The rotation's wall clock (<see cref="ServerOptions.MapMinutes"/>) runs: a versus server that carries on.</summary>
    private bool MapTimed => CarriesOn && Options.MapMinutes > 0;
    /// <summary>Seconds played on this map with somebody there, and the minutes voted on top of <see cref="ServerOptions.MapMinutes"/>.</summary>
    private double _mapPlayed, _mapClockAt;
    private int _mapExtension;
    /// <summary>The minutes the players' /extend votes added to this map's timer, against <see cref="ServerOptions.ExtendCapMinutes"/>.</summary>
    private int _votedExtension;
    private TimeSpan _previousMapLeft = TimeSpan.MaxValue, _previousMatchLeft = TimeSpan.MaxValue;
    private TimeSpan MapLeft => TimeSpan.FromSeconds((Options.MapMinutes + _mapExtension) * 60.0 - _mapPlayed);

    /// <summary>The maps the votes and /maps choose from, in order: a co-op game's missions (the game's list), else the rotation.</summary>
    private IReadOnlyList<string> Playlist => Options.Coop is not null
        ? [.. I76.Formats.Mission.MissionTitles.Coop(Host.Vfs.Install).Select(m => m.Stem)]
        : CarriesOn ? Options.Rotation : [];

    /// <summary>The map that /next, /previous or /random proposes; null when the playlist has none.</summary>
    private string? VoteTarget(string command)
    {
        var order = Playlist.Select(RoundPlan.Normalize).Where(a => a.Length > 0).ToList();
        string current = RoundPlan.Normalize(Host.Arena);
        if (command == "/random")
        {
            var others = order.Where(a => !a.Equals(current, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return others.Length == 0 ? null : others[Random.Shared.Next(others.Length)];
        }
        if (command == "/previous") order.Reverse();
        if (order.Count < 2) return null;
        // a co-op game's list does not wrap round: the last mission has no next
        if (Options.Coop is not null && current.Equals(order[^1], StringComparison.OrdinalIgnoreCase)) return null;
        string next = RoundPlan.NextArena(current, order);
        return next.Equals(current, StringComparison.OrdinalIgnoreCase) ? null : next;
    }

    /// <summary>A seated player's chat line: true when it was a command (answered, not relayed).</summary>
    private bool ChatCommand(Seat seat, string text)
    {
        // cleaned as a relayed line is: no control characters (a line break) reach the log
        text = MeleeHost.Clean(text, Protocol.MaxChat);
        if (!ServerCommands || CommandWords(text) is not { } words) return false;
        if (!seat.ChatRate.Allow(Host.Tick * Host.Session.TickSeconds, out bool first))
        {
            if (first) Reply(seat, "Too many chat lines. Wait a moment and try again.");
            return true;
        }
        Log?.Invoke($"chat: {seat.Name}: {text}");
        Command(words, (NetPeer)seat.Connection!, seat.Name, seat, t => Reply(seat, t));
        return true;
    }

    private static string[]? CommandWords(string text) =>
        text.TrimStart().StartsWith('/') ? text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : null;

    /// <summary>A server line to one seated player alone (held, as all chat, through a race countdown).</summary>
    private void Reply(Seat seat, string text)
    {
        if (Host.HoldChat is not null)
        {
            _heldChat.Enqueue(() => { if (StillSeated(seat)) Reply(seat, text); });
            return;
        }
        SendPrivateEvents(seat, [new ChatEvent(-1, ServerChat.Label(text))]);
    }

    /// <summary>A server line to everyone, in the game or in the co-op lobby.</summary>
    private void Announce(string text)
    {
        if (_lobbyOpen) LobbySay("Server", ServerChat.Label(text));
        else Host.Chat(null, ServerChat.Label(text));
    }

    /// <summary>A command from a seated player (<paramref name="seat"/>) or a lobby member (null).</summary>
    private void Command(string[] words, NetPeer peer, string name, Seat? seat, Action<string> reply)
    {
        var cmd = words[0].ToLowerInvariant();
        switch (cmd)
        {
            case "/help": reply(ChatHelp); reply(DriverHelp); return;
            case "/stats" or "/last" or "/car":
                if (words.Length != 1) reply($"Usage: {cmd}");
                else if (seat is null) reply($"{cmd} answers once you are driving.");
                else reply(cmd switch { "/stats" => Host.StatsLine(seat), "/last" => Host.LastLine(seat), _ => Host.CarLine(seat) });
                return;
            case "/map": reply(words.Length == 1 ? $"Now playing {Host.MapLabel(Host.Arena)}." : "Usage: /map"); return;
            case "/maps":
                if (seat is not null) OpenMapBrowser(seat, words[1..]);
                else reply("/maps opens once you are driving. Here: /next, /previous or /random.");
                return;
            case "/time": reply(words.Length == 1 ? TimeLeft() : "Usage: /time"); return;
            case "/go":
                if (words.Length != 1) reply("Usage: /go");
                else if (MapIsEnding()) reply("This map is ending. Try again on the next map.");
                else StartRaceCountdown(reply);
                return;
            case "/next" or "/previous" or "/random" or "/extend" or "/retry" or "/yes" or "/no": break;
            default: reply("Unknown command. Type /help for the list."); return;
        }
        if (!Options.Votes) { reply(VotesOff); return; }
        ExpireMapVote();
        if (cmd is "/yes" or "/no")
        {
            if (words.Length != 1) reply("Vote: /yes or /no");
            else if (_mapVote is null) reply("No vote is open.");
            else if (_mapVote.Yes.Contains(peer) || _mapVote.No.Contains(peer)) reply("Your vote is already counted.");
            else
            {
                (cmd == "/yes" ? _mapVote.Yes : _mapVote.No).Add(peer);
                reply(cmd == "/yes" ? "Your YES vote was counted." : "Your NO vote was counted.");
                CheckMapVote();
            }
            return;
        }
        int minutes = 0;
        string? target = null;
        if (cmd == "/retry")
        {
            if (words.Length != 1) reply("Usage: /retry");
            else if (Options.Coop is null) reply("/retry restarts a co-op mission only.");
            else if (_lobbyOpen) reply("The mission has not started yet.");
            else
            {
                target = RoundPlan.Normalize(Host.Arena);
                StartMapVote(peer, name, reply, 0, target, $"a restart of {Host.MapLabel(target)}", retry: true);
            }
            return;
        }
        if (cmd == "/extend")
        {
            if (!MapTimed) { reply("This room has no map timer to extend."); return; }
            if (words.Length != 2 || !int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes is < 1 or > MaxExtendMinutes)
            { reply($"Usage: /extend N (1-{MaxExtendMinutes} whole minutes)."); return; }
            int left = Math.Max(0, Options.ExtendCapMinutes - _votedExtension);
            if (minutes > left) { reply(left == 0 ? "No more time can be added to this map." : $"At most {left} more min can be added to this map."); return; }
        }
        else
        {
            if (words.Length != 1) { reply($"Usage: {cmd}"); return; }
            target = VoteTarget(cmd);
            if (target is null) { reply(cmd == "/random" ? "No other map in this playlist." : $"No {cmd[1..]} map in this playlist."); return; }
        }
        string proposal = cmd switch
        {
            "/extend" => $"+{minutes} min",
            "/random" => $"a random map ({Host.MapLabel(target!)})",
            _ => $"the {cmd[1..]} map ({Host.MapLabel(target!)})",
        };
        StartMapVote(peer, name, reply, minutes, target, proposal);
    }

    private void StartMapVote(NetPeer peer, string name, Action<string> reply, int minutes, string? target, string proposal, bool retry = false)
    {
        if (!Options.Votes) { reply(VotesOff); return; }
        ExpireMapVote();
        if (MapIsEnding()) { reply(retry ? "The mission is over." : "This map is ending. Try again on the next map."); return; }
        if (_agreed is { } coming) { reply($"{Host.MapLabel(coming.Target)} is next."); return; }
        if (_mapVote is { } open) { reply($"A vote for {open.Proposal} is open. Vote /yes or /no."); return; }
        foreach (var (p, until) in _proposeAfter.ToList()) if (Now >= until) _proposeAfter.Remove(p);
        if (_proposeAfter.TryGetValue(peer, out double after))
        { reply($"Your last proposal did not pass. Propose again in {Math.Ceiling(after - Now):0}s."); return; }
        var vote = _mapVote = new MapVote(peer, minutes, target, proposal, Now, [peer], [], retry);
        reply($"Requested {vote.Proposal}. Your YES is counted.");
        Log?.Invoke($"vote: {name} proposes {vote.Proposal}");
        if (target is not null && !retry) WarmNextRound(target);
        if (!CheckMapVote()) Announce($"{name} proposes {vote.Proposal}. Vote /yes or /no within {VoteSeconds:0}s.");
    }

    /// <summary>The map is over or about to change: no vote, countdown or list starts.</summary>
    private bool MapIsEnding() => Host.Mode.Ended || Host.Over || (MapTimed && MapLeft <= TimeSpan.Zero);

    private void ExpireMapVote()
    {
        if (_mapVote is { } vote && (Now - vote.Started >= VoteSeconds || MapIsEnding()))
        {
            _mapVote = null;
            if (!MapIsEnding()) _proposeAfter[vote.Proposer] = Now + VoteSeconds;
            Announce("Vote closed without changes.");
        }
    }

    /// <summary>The open vote counted against the players there now: true when it was decided (passed or rejected).</summary>
    private bool CheckMapVote()
    {
        ExpireMapVote();
        if (_mapVote is not { } vote) return false;
        int players = 0, yes = 0, no = 0;
        void Count(NetPeer p) { players++; if (vote.Yes.Contains(p)) yes++; else if (vote.No.Contains(p)) no++; }
        foreach (var s in _byPeer.Values) Count((NetPeer)s.Connection!);
        foreach (var m in _lobby) Count(m.Peer);
        if (yes == 0) { _mapVote = null; Announce("Vote closed: no yes votes remain."); return true; }
        if (players - no <= players / 2)
        {
            _mapVote = null;
            _proposeAfter[vote.Proposer] = Now + VoteSeconds;
            Announce("Vote rejected. No changes.");
            return true;
        }
        if (yes <= players / 2) return false;
        _mapVote = null;
        Log?.Invoke($"vote: {vote.Proposal} passed ({yes}/{players})");
        if (vote.Target is { } target)
        {
            string passed = $"Vote passed ({yes}/{players}).";
            if (!vote.Retry) WarmNextRound(target);
            if (GroundReady) PlayAgreed(target, passed, vote.Retry);
            else
            {
                // the game goes on meanwhile, rather than stand still for the seconds (a small server's minute) the map's ground takes
                _agreed = (target, passed);
                Announce($"{passed} {Host.MapLabel(target)} is next, in a moment.");
            }
        }
        else
        {
            _mapExtension += vote.Minutes;
            _votedExtension += vote.Minutes;
            _previousMapLeft = MapLeft;
            long seconds = (long)Math.Ceiling(MapLeft.TotalSeconds);
            Announce($"Vote passed ({yes}/{players}). Added {vote.Minutes} min; {seconds / 60}m {seconds % 60:00}s until the next map.");
        }
        return true;
    }

    /// <summary>A map voted in whose ground is still being made (<see cref="WarmNextRound"/>), and what the vote's announcement says.</summary>
    private (string Target, string Passed)? _agreed;

    private void PlayAgreed(string target, string passed, bool retry = false)
    {
        _agreed = null;
        int round = Round;
        StartNextRound(target);
        if (Round == round) Announce($"Vote passed, but {Host.MapLabel(target)} could not be built.");
        else Announce($"{passed} {(retry ? "Restarting" : "Now playing")} {Host.MapLabel(Host.Arena)}.");
    }

    internal void PlayAgreedForTests(string target) => PlayAgreed(target, "Vote passed.");

    /// <summary>
    /// Each tick: the open vote's count and expiry, the time left announced (<see cref="RoundPlan.Countdown"/>: a time limit's,
    /// and a timed rotation's), and the next map when that runs out. True when the rotation's time is up.
    /// </summary>
    private bool MapClockTick()
    {
        double now = Now, dt = _mapClockAt == 0 ? 0 : now - _mapClockAt;
        _mapClockAt = now;
        if (!ServerCommands) return false;
        CheckMapVote();
        if (Host.Mode is MeleeMode && Options.TimeLimit > 0 && Host.Seats.Count > 0 && !Host.Over && Host.Setup.Script is { } script)
        {
            var left = TimeSpan.FromSeconds(Options.TimeLimit - script.Host.Now);
            AnnounceLeft(_previousMatchLeft, left, "Match time remaining:", "");
            _previousMatchLeft = left;
        }
        if (!MapTimed) return false;
        // as the round's own clock, the rotation's stands still while nobody is there
        if (Host.Seats.Count > 0 || _waiting.Count > 0) _mapPlayed += dt;
        if (Host.Seats.Count > 0)
        {
            AnnounceLeft(_previousMapLeft, MapLeft, "Next map in", " Vote /extend N for more time.");
            _previousMapLeft = MapLeft;
        }
        return MapLeft <= TimeSpan.Zero;
    }

    /// <summary>
    /// /time: the map and its time left (a timed rotation's, else a melee's --time-limit), and the rotation's next map; a
    /// round that is over, the pause before the next.
    /// </summary>
    private string TimeLeft()
    {
        string map = Host.MapLabel(Host.Arena);
        if (Host.Over || Host.Mode.Ended)
            return CarriesOn && OverAt is { } over ? $"{map} is over. Next round in {Clock(Options.RoundPause - (Now - over))}." : $"{map} is over.";
        string? next = null;
        if (CarriesOn)
        {
            string arena = RoundPlan.NextArena(Host.Arena, Options.Rotation);
            next = arena.Equals(RoundPlan.Normalize(Host.Arena), StringComparison.OrdinalIgnoreCase) ? $"{map} again" : Host.MapLabel(arena);
        }
        if (MapTimed) return $"{map}: {Clock(MapLeft.TotalSeconds)} until the next map, {next}.";
        string line = Host.Mode is MeleeMode && Options.TimeLimit > 0 && Host.Setup.Script is { } script
            ? $"{map}: {Clock(Options.TimeLimit - script.Host.Now)} left." : $"{map}: no time limit.";
        return next is null ? line : $"{line} Next map: {next}.";
    }

    /// <summary>m:ss, or h:mm:ss from an hour; never below zero.</summary>
    internal static string Clock(double seconds)
    {
        int s = (int)Math.Round(Math.Max(0, seconds));
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    private void AnnounceLeft(TimeSpan previous, TimeSpan left, string what, string hint)
    {
        int minutes = RoundPlan.Countdown(previous, left);
        if (minutes > 0) Announce($"{what} {minutes} minute{(minutes == 1 ? "" : "s")}.{hint}");
    }

    /// <summary>The rotation's clock moved on as if played that long (tests).</summary>
    internal void PlayMapFor(double seconds) { lock (_lock) _mapPlayed += seconds; }

    /// <summary>A new map (not the same one again): the votes and the rotation's clock start afresh.</summary>
    private void MapChanged()
    {
        _mapVote = null;
        _mapPlayed = 0;
        _mapExtension = 0;
        _votedExtension = 0;
        _previousMapLeft = _previousMatchLeft = TimeSpan.MaxValue;
    }
}
