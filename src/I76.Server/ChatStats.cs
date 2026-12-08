using System.Globalization;
using I76.Sim.Damage;
using I76.Sim.Vehicles;

namespace I76.Server;

/// <summary>
/// The private answers to /stats, /last and /car (docs/multiplayer.md "Chat commands and votes"): the sender's own
/// <see cref="DriverTally"/> and build ratings (<see cref="DriverPerformance"/>), a line each within the chat's
/// <see cref="I76.Net.Protocol.MaxChat"/>.
/// </summary>
public static class ChatStats
{
    private static readonly CultureInfo Us = CultureInfo.InvariantCulture;
    private const double MetersPerMile = 1609.344;

    private static string Count(long n, string thing) => string.Create(Us, $"{n} {thing}{(n == 1 ? "" : "s")}");
    private static string Hits(long hits, long fired) =>
        fired > 0 ? string.Create(Us, $"{hits}/{fired} hits ({Math.Round(100.0 * hits / fired)}%)") : "no shots";
    private static string Miles(double meters) => string.Create(Us, $"{meters / MetersPerMile:0.0} mi");

    /// <summary>/stats: this map's kills, deaths, hits, distance, top speed and longest life.</summary>
    public static string Match(int kills, int deaths, DrivingStats d) =>
        string.Create(Us, $"This map: {Count(kills, "kill")}, {Count(deaths, "death")}, {Hits(d.Hits, d.Fired)}, {Miles(d.Meters)}, top {d.TopMph} mph, longest life {NetMeleeServer.Clock(d.LifeSeconds)}.");

    /// <summary>/last: the last life that ended on this map, and what ended it.</summary>
    public static string Last(LifeRecord? life)
    {
        if (life?.Stats is not { } d) return "No finished life on this map yet. /stats shows your totals so far.";
        string end = life.Killer is { } killer ? (life.Teammate ? $"Teamkilled by {killer}." : $"Killed by {killer}.")
            : life.Self ? "You destroyed your own car."
            : life.Cause == DeathCause.Fall ? "Died in a fall."
            : life.Cause == DeathCause.Rollover ? "Died in a rollover."
            : "Destroyed.";
        return string.Create(Us, $"Last life {NetMeleeServer.Clock(d.LifeSeconds)}, {Miles(d.Meters)}, top {d.TopMph} mph, {Hits(d.Hits, d.Fired)}, {Count(d.Kills, "kill")}. {end}");
    }

    /// <summary>/car: the build's weight, power, flat-road top speed and forward firepower.</summary>
    public static string Car(string? model, DriverPerformance? p)
    {
        string name = model ?? "Your car";
        var parts = new List<string>();
        if (p is { WeightLb: > 0, PeakHp: > 0 })
            parts.Add(string.Create(Us, $"{p.WeightLb:#,0} lb, {p.PeakHp:0.#} hp ({p.WeightLb / p.PeakHp:0.00} lb/hp)"));
        if (p?.TopMph is double top && top > 0) parts.Add(string.Create(Us, $"top {top:0} mph"));
        if (p?.Forward is { } f)
        {
            // one decimal below 10 lb/s
            if (f.ArmorLb > 0) parts.Add($"guns strip {f.ArmorLb.ToString(f.ArmorLb < 10 ? "0.#" : "0", Us)} lb/s armor");
            if (f.FireDps > 0) parts.Add(string.Create(Us, $"fire {f.FireDps:0} dps"));
        }
        return parts.Count == 0 ? $"{name}: no build ratings for this car." : $"{name}: {string.Join(", ", parts)}.";
    }
}

public sealed partial class MeleeHost
{
    /// <summary>A kill credited to a car no player or bot drives: a mission's AI, named by its car.</summary>
    private string AiCarName(Vehicle v) => v.IsEmplacement ? "a gun emplacement" : v.IsHeli ? "a helicopter"
        : v.Definition is { } d && Loadout(d)?.Model is { } model ? $"an AI {model}" : "an AI car";

    internal string StatsLine(Seat s) => ChatStats.Match(s.Tally.Kills, s.Tally.Deaths, s.Tally.Match);
    internal string LastLine(Seat s) => ChatStats.Last(s.Tally.LastLife);
    internal string CarLine(Seat s) => ChatStats.Car(Loadout(s.Actor.Car.Definition ?? s.Actor.CarFile)?.Model, Performance(s.Actor.Car));
}
