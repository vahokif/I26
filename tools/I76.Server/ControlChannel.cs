using System.Globalization;
using System.Text.Json;
using I76.Server;

namespace I76.ServerTool;

/// <summary>Whether a supervisor may turn the control channel on (docs/server-control.md).</summary>
public enum ControlAvailability
{
    /// <summary>Off until a control-status line on stdin turns it on (the default).</summary>
    Available,
    /// <summary>On from the start (--control-status).</summary>
    On,
    /// <summary>Never on: control-status is refused, the commands are the console's lines as before (--no-control-status).</summary>
    Refused,
}

/// <summary>
/// i26-server's control channel (docs/server-control.md): the reports on stdout (<c>@i26-control</c>, <c>@i26-observe</c>,
/// <c>@i26-cb</c>) and the supervisor's commands on stdin. Until it is on it writes nothing and the host keeps nothing
/// (<see cref="ServerOptions.Observe"/>); a control-status line turns it on in the game under way (<see cref="NetMeleeServer.StartObserving"/>).
/// </summary>
public sealed class ControlChannel
{
    private readonly NetMeleeServer _server;
    private readonly ControlAvailability _availability;
    private readonly TextWriter _out;
    private readonly Action<string> _log;
    private readonly bool _telemetry, _sceneryChanges;
    private volatile bool _on;

    // the reports: each its own boundary (ReportChannel), so that one failing drops its sample alone
    private readonly ReportChannel _observationReport = new("spectator"), _cbReport = new("CB"), _rosterReport = new("roster"),
        _rankingReport = new("rank"), _vitalsReport = new("vitals");
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly ObservationPipe? _observationPipe;
    private ObservedScenery[]? _previousScenery;
    private ObservedResources? _resources;
    private long _nextResource, _nextIdle, _nextBaseline;
    private int _controlSample;

    /// <param name="incremental">--observe-incremental (<see cref="ObservationPipe"/>).</param>
    /// <param name="sceneryChanges">--observe-scenery-changes.</param>
    /// <param name="output">stdout: the reports and the answers (written whole lines, from the stdin thread too).</param>
    public ControlChannel(NetMeleeServer server, ControlAvailability availability, bool incremental, bool sceneryChanges, TextWriter output, Action<string> log)
    {
        _server = server;
        _availability = availability;
        _out = TextWriter.Synchronized(output);
        _log = log;
        _telemetry = server.Options.VehicleTelemetry;
        _sceneryChanges = sceneryChanges;
        _observationPipe = incremental ? new ObservationPipe() : null;
        if (availability == ControlAvailability.On) TurnOn();
    }

    /// <summary>The reports go out and the commands are taken.</summary>
    public bool On => _on;

    private void TurnOn()
    {
        _server.StartObserving();
        _on = true;
    }

    /// <summary>
    /// A console line's command (<paramref name="cmd"/> lower case, the rest <paramref name="arg"/>) when it is the channel's:
    /// control-status, and once the channel is on, its commands. False for any other line, and for all of them with
    /// --no-control-status but control-status itself.
    /// </summary>
    public bool Command(string cmd, string arg)
    {
        switch (cmd)
        {
            // the handshake: the reports from now on, after its answer
            case "control-status" when arg.Length == 0:
                if (_availability == ControlAvailability.Refused) { _out.WriteLine("@i26-control-status refused"); return true; }
                if (!_on) _server.StartObserving();
                _out.WriteLine("@i26-control-status on");
                _on = true;
                return true;
            case "custom-map" or "playlist-map" or "playlist-reset" or "playlist-reset-at" or "extend" when !_on:
                if (_availability == ControlAvailability.Refused) return false;
                _log($"{cmd}: the control channel is off (control-status turns it on)");
                return true;
            // ID ARGUMENT, each answered on stdout with its ID
            case "custom-map" or "playlist-map" or "playlist-reset" or "playlist-reset-at":
            {
                var request = arg.Split(' ', 2, StringSplitOptions.TrimEntries);
                if (request.Length != 2 || !Guid.TryParseExact(request[0], "N", out _)) { _log($"{cmd}: ID ARENA"); return true; }
                int round;
                try { round = _server.ResetPlaylist(request[1], sameArena: cmd == "playlist-reset", carryTime: cmd == "custom-map"); }
                catch (Exception e) { _log($"{cmd} {request[1]} failed: {e}"); round = -1; }
                _log(round >= 0 ? $"{cmd}: round {round + 1} on {request[1]}" : $"{cmd}: {request[1]} refused");
                _out.WriteLine($"@i26-reset {request[0]} {round}");
                return true;
            }
            case "extend":
            {
                var request = arg.Split(' ', 2, StringSplitOptions.TrimEntries);
                if (!Guid.TryParseExact(request[0], "N", out _)) { _log("extend: ID MINUTES"); return true; }
                string? error = request.Length == 2 && int.TryParse(request[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
                    ? _server.AdminExtend(minutes) : "Choose 1–15 minutes.";
                _out.WriteLine($"@i26-command {request[0]} {error ?? "ok"}");
                return true;
            }
        }
        return false;
    }

    /// <summary>The reports due at <paramref name="nowMs"/> (Environment.TickCount64; called ten times a second while on). Nothing while off.</summary>
    public void Sample(long nowMs)
    {
        if (!_on) return;
        _cbReport.Try(() =>
        {
            var cb = _server.TakeSpectatorCb();
            if (cb.Length > 0) _out.WriteLine("@i26-cb " + JsonSerializer.Serialize(cb, _json));
        });
        // a sample lost (or half written) is never the base of a delta: the next one is whole
        if (!_observationReport.Try(() => WriteObservation(nowMs))) _nextBaseline = 0;
        if (_controlSample++ % 10 == 0) _rosterReport.Try(WriteRoster);
    }

    // @i26-observe: the game as a spectator sees it (Observation), once a second while nobody plays; the first one whole
    private void WriteObservation(long nowMs)
    {
        if (nowMs < _nextIdle && _server.Players == 0 && !_server.Invoke(h => h.Bots.Count > 0 || h.Departing)) return;
        _nextIdle = nowMs + 1000;
        if (nowMs >= _nextResource || _resources is null) { _resources = ObservationCapture.ProcessResources(); _nextResource = nowMs + 1000; }
        var observation = ObservationCapture.Capture(_server, _resources);
        bool baseline = nowMs >= _nextBaseline;
        if (baseline) _nextBaseline = nowMs + 5000;
        if (_observationPipe is not null) observation = _observationPipe.Encode(observation, baseline);
        else if (_sceneryChanges)
        {
            // the damaged scenery only when it changed (null: as before; empty: none), whole at each baseline
            var scenery = observation.Scenery;
            observation = observation with { Scenery = !baseline && ReferenceEquals(scenery, _previousScenery) ? null : scenery ?? [] };
            _previousScenery = scenery;
        }
        _out.WriteLine("@i26-observe " + JsonSerializer.Serialize(observation, _json));
    }

    // @i26-control: the roster, the round and its clock. A driver whose optional reading fails stays, without it.
    private void WriteRoster()
    {
        var server = _server;
        bool telemetry = _telemetry;
        var state = server.Invoke(h =>
        {
            var game = (h.Mode as MeleeMode)?.Game;
            var standings = telemetry && game?.Rules.Kind == I76.Sim.Missions.MeleeKind.Race
                ? _rankingReport.Optional(() => ObservationCapture.RaceCards(game)) : null;
            var ctf = telemetry ? game?.Ctf : null;
            // a race's position, or a CTF flag carrier's (the latest pickup first); none otherwise
            int? SortOrder(I76.Sim.Missions.MeleePlayer player, DriverTally tally) =>
                ctf is null && standings is null ? null : _rankingReport.OptionalValue(() =>
                    ObservationCapture.FlagCarrierSortOrder(ctf, player, tally.LastFlagPickup) ?? standings?.GetValueOrDefault(player)?.Position);
            return new
            {
                at = DateTime.UtcNow, round = server.Round, arena = h.Arena, over = h.Over, botTarget = (h.Mode as MeleeMode)?.BotLimit,
                remainingSeconds = server.RemainingSeconds, extensionAt = server.ExtensionAt, extensionMinutes = server.ExtensionMinutes,
                outcome = (h.Mode as CoopMode)?.Outcome,
                lobby = server.InLobby,
                recentJoins = server.RecentJoins,
                // the address is the seat's (or lobby place's) own connection's; this goes only to the local control pipe
                players = server.InLobby
                    ? server.LobbyRoster.Select(p => new
                    {
                        name = p.Name, car = telemetry ? p.Car : "", vitals = (DriverVitals?)null,
                        alive = (bool?)null, deaths = 0, kills = 0, bot = false, ready = p.Ready,
                        ip = server.LobbyPlayerAddress(p.Id)?.ToString(),
                        team = 0, carSerial = 0, sortOrder = (int?)null, joinSequence = server.LobbyHumanJoinSequence(p.Id),
                    }).ToArray()
                    : h.Seats.Select(s => new
                    {
                        name = s.Name, car = telemetry ? s.Actor.CarFile : "",
                        vitals = telemetry ? _vitalsReport.Optional(() => h.Vitals(s.Actor.Car, s.Actor.CarFile)) : null,
                        alive = telemetry ? (bool?)!s.Actor.Destroyed : null,
                        deaths = s.Tally.Deaths, kills = s.Tally.Kills, bot = false, ready = true,
                        ip = (s.Connection as LiteNetLib.NetPeer)?.Address.ToString(),
                        team = s.Actor.Team, carSerial = s.CarSerial,
                        // only a melee seat has a melee player: a co-op seat is never read as one
                        sortOrder = s.Actor is MeleeActor melee ? SortOrder(melee.Player, s.Tally) : null,
                        joinSequence = server.HumanJoinSequence(s),
                    }).Concat(h.Bots.Select(b => new
                    {
                        name = b.Name, car = telemetry ? b.Player.CarFile : "",
                        vitals = telemetry ? _vitalsReport.Optional(() => h.Vitals(b.Player.Car, b.Player.CarFile)) : null,
                        alive = telemetry ? (bool?)!b.Player.Destroyed : null,
                        deaths = b.Tally.Deaths, kills = b.Tally.Kills, bot = true, ready = true,
                        ip = (string?)null, team = b.Player.Team, carSerial = b.CarSerial,
                        sortOrder = SortOrder(b.Player, b.Tally), joinSequence = 0L,
                    })).ToArray(),
            };
        });
        _out.WriteLine("@i26-control " + JsonSerializer.Serialize(state, _json));
    }
}
