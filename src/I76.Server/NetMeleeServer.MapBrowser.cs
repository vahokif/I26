using I76.Net;
using I76.Sim.Session;
using NetPeer = LiteNetLib.NetPeer;

namespace I76.Server;

/// <summary>
/// /maps: a list of the room's maps that a parked player pages through with the car's own controls, shown a line at a time in
/// their console alone. Steering moves along it (held, it repeats), gas picks the map shown and gas again proposes it for a vote,
/// brake backs out. The pedals count only once let go after it opens. In a co-op game the mission being played is in the list,
/// marked, and cannot be proposed.
/// </summary>
internal sealed class MapBrowser((string Arena, string Label)[] maps, double now, string? current = null)
{
    /// <summary>The seat's input of this tick (<see cref="MeleeHost.Step"/>), taken by the server's next update.</summary>
    internal CarInput? Input;
    /// <summary>The chat that came while the list was open, shown when it closes (the last 20 lines).</summary>
    internal readonly Queue<string> MissedChat = new();
    internal string Selected => maps[_index].Arena;
    private bool IsCurrent => Selected.Equals(current, StringComparison.OrdinalIgnoreCase);
    internal string Display => _confirm ? $"Propose? Gas: yes | Brake: back | {maps[_index].Label}"
        : $"{_index + 1}/{maps.Length} {(IsCurrent ? "[Current] " : "")}{maps[_index].Label}";
    internal double LastAction { get; private set; } = now;
    internal double LastDisplay = now;
    private int _index, _steer;
    private bool _confirm, _armed, _pedal;
    private double _repeat;
    internal enum Action { None, Show, Close, Propose }

    private static bool Gas(CarInput i) => i.Has(CarButtons.ThrottleUp) || i.Has(CarButtons.Analog) && i.Throttle > 8192;
    private static bool Brake(CarInput i) => i.Has(CarButtons.ThrottleDown) || i.Has(CarButtons.Analog) && i.Throttle < -8192;
    internal static bool PedalDown(CarInput i) => Gas(i) || Brake(i);

    internal Action Navigate(CarInput input, double time)
    {
        bool pedal = PedalDown(input);
        bool left = input.Has(CarButtons.SteerLeft) || input.Has(CarButtons.Analog) && input.Steer > 8192;
        bool right = input.Has(CarButtons.SteerRight) || input.Has(CarButtons.Analog) && input.Steer < -8192;
        int direction = (right ? 1 : 0) - (left ? 1 : 0);
        // nothing counts until every control has been let go once
        if (!_armed)
        {
            _armed = !pedal && !left && !right;
            return Action.None;
        }
        bool press = pedal && !_pedal;
        _pedal = pedal;
        if (press)
        {
            LastAction = time;
            if (Brake(input) && !_confirm) return Action.Close;
            if (IsCurrent) return Action.Show;
            if (!Brake(input) && _confirm) return Action.Propose;
            _confirm = !Brake(input);
            return Action.Show;
        }
        if (!_confirm && !pedal && direction != 0 && (direction != _steer || time >= _repeat))
        {
            _repeat = time + (direction != _steer ? .5 : .25);
            _steer = direction;
            _index = (_index + direction + maps.Length) % maps.Length;
            LastAction = time;
            return Action.Show;
        }
        _steer = direction;
        return Action.None;
    }
}

public sealed partial class NetMeleeServer
{
    /// <summary>Seconds without a press before an open list closes by itself.</summary>
    public const double BrowserIdleSeconds = 60;

    private void BrowserLine(Seat seat, string text) => SendPrivateEvents(seat, [new ChatEvent(-1, ServerChat.Label(text))]);

    private void OpenMapBrowser(Seat seat, string[] search)
    {
        if (seat.Browser is not null) CloseBrowser(seat);
        if (MapIsEnding() || seat.Actor.Destroyed || seat.Actor.Car.Vel.LengthSquared() > 1)
        {
            BrowserLine(seat, "Park your car during an active round to browse maps.");
            return;
        }
        bool coop = Options.Coop is not null;
        string current = RoundPlan.Normalize(Host.Arena);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // a versus list holds the other maps; a co-op one every mission, the current one marked
        if (!coop) seen.Add(current);
        var maps = Playlist.Select(RoundPlan.Normalize)
            .Where(a => a.Length > 0 && seen.Add(a))
            .Select(a => (Arena: a, Label: Host.MapLabel(a)))
            .Where(m => search.All(term => m.Label.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (maps.Length == 0 || maps.All(m => m.Arena.Equals(current, StringComparison.OrdinalIgnoreCase)))
        {
            BrowserLine(seat, "No matching alternative in this room's playlist.");
            return;
        }
        seat.Browser = new MapBrowser(maps, Now, coop ? current : null);
        BrowserLine(seat, "Maps: steer to browse | gas to select | brake to exit.");
        BrowserLine(seat, seat.Browser.Display);
    }

    /// <summary>
    /// An event the browsing seat is not sent while its list is open: chat (kept for later) and the server's console lines, other
    /// cars' kills. The rest (the roster, the world) stays in order; a new host's line too.
    /// </summary>
    private bool QuietDuringBrowse(Seat seat, I76.Net.NetEvent e)
    {
        if (seat.Browser is not { } menu) return false;
        if (e is KillEvent kill) return kill.Victim != seat.CarSerial;
        if (e is not ChatEvent chat) return false;
        if (chat.From < 0) return chat.Text != NetLines.NewHost(null) && !chat.Text.EndsWith(" is now the host!", StringComparison.Ordinal);
        // the text, not a slot: the speaker may have gone by the time it is shown
        if (Host.Seats.FirstOrDefault(s => s.Slot == chat.From) is { } speaker)
        {
            if (menu.MissedChat.Count >= 20) menu.MissedChat.Dequeue();
            menu.MissedChat.Enqueue(NetLines.Chat(speaker.Name, chat.Text));
        }
        return true;
    }

    private void CloseBrowser(Seat seat)
    {
        var menu = seat.Browser!;
        seat.Browser = null;
        seat.ReleaseMenuPedals = true;
        foreach (var text in menu.MissedChat) SendPrivateEvents(seat, [new ChatEvent(-1, text)]);
    }

    /// <summary>Each tick: every open list's input of the tick, and the lists closed by a wreck, the map's end or idleness.</summary>
    private void UpdateMapBrowsers()
    {
        foreach (var seat in _byPeer.Values.ToList())
        {
            if (seat.Browser is not { } menu) continue;
            if (seat.Actor.Destroyed || MapIsEnding() || Now - menu.LastAction >= BrowserIdleSeconds)
            {
                CloseBrowser(seat);
                BrowserLine(seat, "Map browser closed.");
                continue;
            }
            if (menu.Input is not { } input) continue;
            menu.Input = null;
            switch (menu.Navigate(input, Now))
            {
                // the line again now and then, as other console lines push it up
                case MapBrowser.Action.None when Now - menu.LastDisplay >= 8:
                case MapBrowser.Action.Show:
                    BrowserLine(seat, menu.Display);
                    menu.LastDisplay = Now;
                    break;
                case MapBrowser.Action.Close:
                    CloseBrowser(seat);
                    BrowserLine(seat, "Map browser closed.");
                    break;
                case MapBrowser.Action.Propose:
                    CloseBrowser(seat);
                    StartMapVote((NetPeer)seat.Connection!, seat.Name, t => Reply(seat, t), 0, menu.Selected, Host.MapLabel(menu.Selected));
                    return;   // a vote passed at once (a player alone) has seated everyone again
            }
        }
    }
}
