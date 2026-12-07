using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using I76.Net;

namespace I76.Server;

/// <summary>
/// One driver of the roster (docs/server-control.md, <c>@i26-control</c>): a seat, a co-op lobby's member or a bot. <see cref="Ip"/> is
/// the connection's address, for the control channel only; the spectator feed leaves it out and says <see cref="AddressPrefix"/>
/// instead (<see cref="SpectatorWire.AddressPrefix"/>), never the address itself.
/// </summary>
public sealed record ObservedRosterPlayer(string Name, string Car, DriverVitals? Vitals, bool? Alive, int Deaths, int Kills, bool Bot, bool Ready,
    string? Ip,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AddressPrefix,
    int Team, int CarSerial, int? SortOrder, long JoinSequence);

/// <summary>The roster, once a second: the round, its clock, the last arrivals and the drivers (docs/server-control.md).</summary>
public sealed record ObservedRoster(DateTime At, int Round, string Arena, bool Over, int? BotTarget, int? RemainingSeconds,
    DateTime? ExtensionAt, int ExtensionMinutes, string? Outcome, bool Lobby, NetMeleeServer.HumanJoin[] RecentJoins, ObservedRosterPlayer[] Players);

/// <summary>The roster as the control channel and the spectator feed read it from a server.</summary>
public static class RosterCapture
{
    /// <summary>
    /// The roster now. <paramref name="prefixes"/>: the drivers' and arrivals' addresses as their prefix only (the spectator feed);
    /// otherwise whole (the control channel). A driver whose optional reading (race position, vitals) fails stays, without it.
    /// </summary>
    public static ObservedRoster Capture(NetMeleeServer server, bool telemetry, bool prefixes, ReportChannel ranking, ReportChannel vitals) => server.Invoke(h =>
    {
        var game = (h.Mode as MeleeMode)?.Game;
        var standings = telemetry && game?.Rules.Kind == I76.Sim.Missions.MeleeKind.Race
            ? ranking.Optional(() => ObservationCapture.RaceCards(game)) : null;
        var ctf = telemetry ? game?.Ctf : null;
        // a race's position, or a CTF flag carrier's (the latest pickup first); none otherwise
        int? SortOrder(I76.Sim.Missions.MeleePlayer player, DriverTally tally) =>
            ctf is null && standings is null ? null : ranking.OptionalValue(() =>
                ObservationCapture.FlagCarrierSortOrder(ctf, player, tally.LastFlagPickup) ?? standings?.GetValueOrDefault(player)?.Position);
        (string? Ip, string? Prefix) Address(System.Net.IPAddress? a) => prefixes ? (null, SpectatorWire.AddressPrefix(a)) : (a?.ToString(), null);
        var joins = server.RecentJoins;
        if (prefixes)
            joins = [.. joins.Select(j => j with { Ip = null, AddressPrefix = SpectatorWire.AddressPrefix(System.Net.IPAddress.TryParse(j.Ip, out var a) ? a : null) })];
        ObservedRosterPlayer[] players;
        if (server.InLobby)
            players = [.. server.LobbyRoster.Select(p =>
            {
                var (ip, prefix) = Address(server.LobbyPlayerAddress(p.Id));
                return new ObservedRosterPlayer(p.Name, telemetry ? p.Car : "", null, null, 0, 0, false, p.Ready, ip, prefix,
                    0, 0, null, server.LobbyHumanJoinSequence(p.Id));
            })];
        else
            players = [.. h.Seats.Select(s =>
            {
                var (ip, prefix) = Address((s.Connection as LiteNetLib.NetPeer)?.Address);
                return new ObservedRosterPlayer(s.Name, telemetry ? s.Actor.CarFile : "",
                    telemetry ? vitals.Optional(() => h.Vitals(s.Actor.Car, s.Actor.CarFile)) : null,
                    telemetry ? !s.Actor.Destroyed : null, s.Tally.Deaths, s.Tally.Kills, false, true, ip, prefix,
                    s.Actor.Team, s.CarSerial,
                    // only a melee seat has a melee player: a co-op seat is never read as one
                    s.Actor is MeleeActor melee ? SortOrder(melee.Player, s.Tally) : null,
                    server.HumanJoinSequence(s));
            }).Concat(h.Bots.Select(b => new ObservedRosterPlayer(b.Name, telemetry ? b.Player.CarFile : "",
                telemetry ? vitals.Optional(() => h.Vitals(b.Player.Car, b.Player.CarFile)) : null,
                telemetry ? !b.Player.Destroyed : null, b.Tally.Deaths, b.Tally.Kills, true, true, null, null,
                b.Player.Team, b.CarSerial, SortOrder(b.Player, b.Tally), 0)))];
        return new ObservedRoster(DateTime.UtcNow, server.Round, h.Arena, h.Over, (h.Mode as MeleeMode)?.BotLimit,
            server.RemainingSeconds, server.ExtensionAt, server.ExtensionMinutes, (h.Mode as CoopMode)?.Outcome, server.InLobby, joins, players);
    });

    /// <summary>
    /// The spectator feed's JSON: the control channel's (camelCase, <see cref="JsonSerializerDefaults.Web"/>) without the
    /// addresses' <c>ip</c>, which the feed never fills.
    /// </summary>
    public static JsonSerializerOptions FeedJson { get; } = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                info =>
                {
                    if (info.Type != typeof(ObservedRosterPlayer) && info.Type != typeof(NetMeleeServer.HumanJoin)) return;
                    for (int i = info.Properties.Count - 1; i >= 0; i--)
                        if (info.Properties[i].Name == "ip") info.Properties.RemoveAt(i);
                },
            },
        },
    };
}
