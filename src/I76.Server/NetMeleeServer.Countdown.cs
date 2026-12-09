using I76.Net;
using LiteNetLib;

namespace I76.Server;

/// <summary>
/// /go: a ten second countdown to a race start agreed in chat, a line a second to everyone (READY, SET, GO). Other chat is held
/// back until two seconds after GO, so the cues are not lost among it, then delivered in order. One countdown a room every
/// <see cref="RaceCooldownSeconds"/>.
/// </summary>
public sealed partial class NetMeleeServer
{
    public const int RaceCountdownSeconds = 10, RaceCooldownSeconds = 30;
    private double? _raceStarted, _goAt;
    private int _raceSecondsLeft;
    /// <summary>The chat held through a countdown, delivered in order after it.</summary>
    private readonly Queue<Action> _heldChat = new();

    private void StartRaceCountdown(Action<string> reply)
    {
        if (_raceStarted is { } last && Now - last < RaceCooldownSeconds)
        {
            reply($"One race countdown per room every {RaceCooldownSeconds} seconds.");
            return;
        }
        _raceStarted = Now;
        _raceSecondsLeft = RaceCountdownSeconds;
        _goAt = null;
        Host.HoldPendingChat(HoldGameChat);
        RaceCue($"Race starts in {RaceCountdownSeconds} seconds. Other chat is held until 2 seconds after GO.");
    }

    private void UpdateRaceCountdown()
    {
        if (Host.HoldChat is null || _raceStarted is not { } start) return;
        if (MapIsEnding()) { ReleaseRaceChat(); return; }
        if (_goAt is { } go)
        {
            if (Now - go >= 2) ReleaseRaceChat();
            return;
        }
        int left = Math.Max(0, RaceCountdownSeconds - (int)(Now - start));
        if (left == _raceSecondsLeft) return;
        _raceSecondsLeft = left;
        RaceCue(left switch
        {
            3 => "3 - < ... > -",
            2 => "2 -- << READY >> --",
            1 => "1 ---- <<< SET >>> ----",
            0 => "-------- <<<<GO>>>> --------",
            _ => $"{left}...",
        });
        if (left == 0) _goAt = Now;
    }

    /// <summary>The countdown is over (or its map is): the held chat goes out.</summary>
    private void ReleaseRaceChat()
    {
        Host.HoldChat = null;
        while (_heldChat.TryDequeue(out var deliver)) deliver();
    }

    private bool StillSeated(Seat seat) => seat.Connection is NetPeer peer && _byPeer.GetValueOrDefault(peer.Id) == seat;

    /// <summary>A game chat line held: for the players there now, still there when it goes out.</summary>
    private void HoldGameChat(ChatEvent line)
    {
        var audience = _byPeer.Values.ToArray();
        var sender = audience.FirstOrDefault(s => s.Slot == line.From);
        _heldChat.Enqueue(() =>
        {
            // a driver gone by then: their slot may be somebody else's, so the line names them itself
            var message = sender is not null && !StillSeated(sender) ? new ChatEvent(-1, NetLines.Chat(sender.Name, line.Text)) : line;
            ObserveSaid(message);
            DeliverGameChat(message, audience.Where(StillSeated));
        });
    }

    /// <summary>A cue, past the hold, to everyone in the game or the co-op lobby.</summary>
    private void RaceCue(string text)
    {
        if (_lobbyOpen) DeliverLobbyChat("Server", ServerChat.Label(text), _lobby);
        else
        {
            var cue = new ChatEvent(-1, ServerChat.Label(text));
            ObserveSaid(cue);
            DeliverGameChat(cue, _byPeer.Values);
        }
    }

    /// <summary>A line everyone in the game is sent outside the tick's events (held, or a cue): the observation's console has it too.</summary>
    private void ObserveSaid(ChatEvent line)
    {
        if (Options.Observe && !_lobbyOpen) _feed.Observe(Host, [line]);
    }

    private void DeliverGameChat(ChatEvent line, IEnumerable<Seat> audience)
    {
        foreach (var seat in audience)
            if (!QuietDuringBrowse(seat, line)) SendPrivateEvents(seat, [line]);
    }

    /// <summary>
    /// Events to one seat alone, on its reliable channel (its names table as the tick's batches use it), dated this tick or
    /// <paramref name="tick"/>.
    /// </summary>
    private void SendPrivateEvents(Seat seat, IReadOnlyList<I76.Net.NetEvent> events, uint? tick = null)
    {
        _msg.Clear();
        _msg.Names = seat.Names;
        new EventBatch(tick ?? Host.Tick, events).Write(_msg, _sized);
        _msg.Names = null;
        ((NetPeer)seat.Connection!).Send(_msg.Span, DeliveryMethod.ReliableOrdered);
    }
}
