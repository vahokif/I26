using System.Text.Json.Serialization;
using I76.Net;
using I76.Net.Hud;
using I76.Sim.Missions;

namespace I76.Server;

/// <summary>
/// One console line as the stock client's NetHud writes it. Kind is the HUD's FeedKind. Lines only one driver sees carry
/// <see cref="To"/> (their slot). A goal's end line is <see cref="Text"/> without the verdict, with the winners' and
/// the others' forms in <see cref="Won"/> and <see cref="Lost"/>. Car is a taken Reconfigure's car file, which the client names from its shell list. From is a chat speaker's or joiner's slot; Killer and
/// Victim are car serials (the HUD's own-kill and own-death highlights).
/// </summary>
public sealed record ObservedFeedLine(long Id, DateTime At, string Kind, string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Who = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? What = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WhoColour = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WhatColour = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? From = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Killer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Victim = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? To = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Won = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Lost = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WinSlot = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WinTeam = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Car = null);
/// <summary>A driver a spectator can watch the console as: their slot, car serial and team.</summary>
public sealed record ObservedFeedSeat(int Slot, int Car, int Team);
/// <summary>
/// The console's recent lines (HudFeed.ChatLife), the "and N more" count of rate-capped joins, leaves and kills, the
/// drivers, and Final: a melee's standings are up, which hide the console in both looks.
/// </summary>
public sealed record ObservedFeed(ObservedFeedLine[] Lines, ObservedFeedSeat[] Seats,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int More = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? MoreAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Final = false)
{
    public const int MaxLines = 100;
}

/// <summary>
/// A spectator's copy of the in-game console: NetHud.OnNews and its Say lines, fed the events every client is sent, through
/// the HUD's own HudFeed (its rate cap and lifetimes). The lines the server sends one client (command replies) and the
/// ones a client writes about its own car are kept with that driver's slot.
/// </summary>
internal sealed class SpectatorFeed
{
    private readonly HudFeed _feed = new();
    private readonly Dictionary<FeedEntry, ObservedFeedLine> _lines = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, (string Name, int Team)> _slots = [];
    private readonly HashSet<int> _gone = [];
    private readonly DateTime _start = DateTime.UtcNow;
    private long _id;

    private double Now => (DateTime.UtcNow - _start).TotalSeconds;

    /// <summary>A tick's events, after server lines are labelled (NetMeleeServer.Send).</summary>
    public void Observe(MeleeHost host, IReadOnlyList<NetEvent> events)
    {
        // Seats present before the first event keep their names; leavers keep theirs until their line is written.
        foreach (var (slot, name, team) in Drivers(host)) _slots.TryAdd(slot, (name, team));
        var rules = host.Mode.Rules;
        bool teams = rules.TeamPlay, nitro = host.Vfs.Install.IsNitro;
        string? Colour(int team) => (rules.TeamPlay || rules.Kind == MeleeKind.Ctf) && team > 0 ? HudTeamColours.Hex(rules.Kind, team) : null;
        string TeamName(int team) => MeleeGame.TeamName(rules.Kind, team);
        foreach (var e in events)
            switch (e)
            {
                case JoinedEvent j:
                    _slots[j.Slot] = (j.Name, j.Team);
                    _gone.Remove(j.Slot);
                    Add(FeedKind.Join, NetLines.Join(nitro, teams, j.Name, TeamName(j.Team)), l => l with
                    { Who = j.Name, WhoColour = Colour(teams ? j.Team : 0), From = j.Slot });
                    break;
                case LeftEvent left:
                    if (_gone.Add(left.Slot))
                    {
                        string name = SlotName(left.Slot);
                        Add(FeedKind.Leave, NetLines.Leave(nitro, name), l => l with
                        { Who = name, WhoColour = Colour(teams ? SlotTeam(left.Slot) : 0), From = left.Slot });
                    }
                    break;
                case KillEvent k:
                    {
                        var victimCar = host.CarInfoFor(k.Victim);
                        var killerCar = k.Attacker == 0 ? null : host.CarInfoFor(k.Attacker);
                        string victim = CarName(victimCar);
                        string? killer = k.Attacker == 0 ? null : CarName(killerCar);
                        Add(FeedKind.Kill, NetLines.Kill(victim, killer), l => l with
                        {
                            Who = killer,
                            What = victim,
                            Killer = k.Attacker == 0 ? null : k.Attacker,
                            Victim = k.Victim,
                            WhoColour = Colour(teams && k.Attacker != 0 ? killerCar?.Team ?? 0 : 0),
                            WhatColour = Colour(teams ? victimCar?.Team ?? 0 : 0),
                        });
                        break;
                    }
                case RenewedEvent { Respawn: false } r when host.CarInfoFor(r.Car) is { Owner: >= 0 } owner:
                    Private(owner.Owner, "regenerated  +400", FeedKind.Own);
                    break;
                // the server's "***" lines are the console's own notices; any other line of its is chat "From Server"
                case ChatEvent { From: < 0 } c when c.Text.StartsWith("***", StringComparison.Ordinal):
                    Add(FeedKind.Notice, c.Text, l => l);
                    break;
                case ChatEvent c:
                    {
                        string from = c.From < 0 ? "Server" : SlotName(c.From);
                        Add(FeedKind.Chat, NetLines.Chat(from, c.Text), l => l with
                        { Who = from, What = c.Text, WhoColour = c.From < 0 ? null : Colour(teams ? SlotTeam(c.From) : 0), From = c.From < 0 ? null : c.From });
                        break;
                    }
                case EndEvent end:
                    {
                        var goal = rules.Goal != MeleeGoal.None ? rules.Goal : rules.Kind == MeleeKind.Race ? MeleeGoal.Laps
                            : rules.Kind == MeleeKind.Ctf ? MeleeGoal.Captures : MeleeGoal.Points;
                        string winner = end.Winner >= 0 ? SlotName(end.Winner) : "?", team = TeamName(end.Team);
                        // Time up has no line of its own: the server's "*** Time limit has elapsed!" is it.
                        var lost = NetLines.End(end, nitro, goal, teams, int.MinValue, int.MinValue, winner, team, out _);
                        var won = NetLines.End(end, nitro, goal, teams, end.Winner, end.Team, winner, team, out _);
                        if (lost is null || won is null) break;
                        const string chump = " You lose, chump!";
                        Add(FeedKind.Notice, lost.EndsWith(chump, StringComparison.Ordinal) ? lost[..^chump.Length] : lost, l => l with
                        { Won = won, Lost = lost, WinSlot = teams ? null : end.Winner, WinTeam = teams ? end.Team : null });
                        break;
                    }
            }
        foreach (var (slot, name, team) in Drivers(host)) _slots[slot] = (name, team);
    }

    /// <summary>A line a client writes about itself (NetHud.Say: the regeneration, a Reconfigure's answer), kept for that driver.</summary>
    public void Private(int slot, string text, FeedKind kind = FeedKind.Own, string? car = null) =>
        Add(kind, text, l => l with { To = slot, Car = car });

    public ObservedFeed? Capture(MeleeHost host)
    {
        double now = Now;
        _feed.Expire(now);
        var recent = _feed.Recent(now, HudFeed.ChatLife, ObservedFeed.MaxLines);
        Keep(recent);
        if (recent.Count == 0 && _feed.More == 0) return null;
        var seats = host.Seats.Select(s => new ObservedFeedSeat(s.Slot, s.CarSerial, s.Actor.Team))
            .Concat(host.Bots.Select(b => new ObservedFeedSeat(b.Slot, b.CarSerial, b.Player.Team))).ToArray();
        return new([.. recent.Select(e => _lines[e])], seats, _feed.More, _feed.More > 0 ? _start.AddSeconds(_feed.MoreAt) : null,
            host.Mode is MeleeMode && host.Over);
    }

    private void Add(FeedKind kind, string text, Func<ObservedFeedLine, ObservedFeedLine> parts)
    {
        double now = Now;
        var entry = new FeedEntry(kind, text, now);
        if (!_feed.Add(entry)) return;
        _lines[entry] = parts(new(++_id, _start.AddSeconds(now), kind.ToString(), text));
        // HudFeed keeps at most HudFeed.Keep lines; what it dropped goes here too.
        if (_lines.Count > HudFeed.Keep * 2) Keep(_feed.Lines);
    }

    private void Keep(IEnumerable<FeedEntry> lines)
    {
        var kept = new HashSet<FeedEntry>(lines, ReferenceEqualityComparer.Instance);
        foreach (var old in _lines.Keys.Where(k => !kept.Contains(k)).ToList()) _lines.Remove(old);
    }

    private static IEnumerable<(int Slot, string Name, int Team)> Drivers(MeleeHost host) =>
        host.Seats.Select(s => (s.Slot, s.Name, s.Actor.Team)).Concat(host.Bots.Select(b => (b.Slot, b.Name, b.Player.Team)));

    // NetHud.SlotName: the standings' name, else the join's, else "player N".
    private string SlotName(int slot) => _slots.TryGetValue(slot, out var s) && s.Name.Length > 0 ? s.Name : $"player {slot + 1}";
    private int SlotTeam(int slot) => _slots.TryGetValue(slot, out var s) ? s.Team : 0;

    // NetHud.CarName
    private string CarName(CarInfo? car) => car switch
    {
        null => "?",
        { Owner: >= 0 } => car.Name.Length > 0 ? car.Name : SlotName(car.Owner),
        _ => I76.Formats.Shell.MeleeDrivers.ForFillEntity(car.Name) ?? $"AI {Path.GetFileNameWithoutExtension(car.Def)}",
    };
}
