namespace I76.Server;

/// <summary>
/// What the next round is when a melee ends and the server carries on (docs/multiplayer.md "Rounds"): the same arena
/// again, or the next one of <see cref="ServerOptions.Rotation"/>, wrapping round. Pure, so the order is testable
/// without an install.
/// </summary>
public static class RoundPlan
{
    /// <summary>The minutes left that the server announces (a time limit's, a timed rotation's).</summary>
    public static readonly int[] Warnings = [15, 10, 5, 2, 1];

    /// <summary>
    /// The warning to announce as the time left goes from <paramref name="previous"/> to <paramref name="remaining"/>: the last
    /// of <see cref="Warnings"/> crossed (one line, after a stall too), 0 for none or when the time is up.
    /// </summary>
    public static int Countdown(TimeSpan previous, TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return 0;
        int warning = 0;
        foreach (int minutes in Warnings)
            if (previous.TotalMinutes > minutes && remaining.TotalMinutes <= minutes) warning = minutes;
        return warning;
    }

    /// <summary>An arena as named on the command line or in a rotation: without a ".msn", compared without case.</summary>
    public static string Normalize(string arena) =>
        arena.Trim() is var a && a.EndsWith(".msn", StringComparison.OrdinalIgnoreCase) ? a[..^4] : a.Trim();

    /// <summary>"a,b,c" (or ';' separated) as a rotation; empty names are dropped.</summary>
    public static IReadOnlyList<string> ParseRotation(string list) =>
        [.. list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Normalize).Where(a => a.Length > 0)];

    /// <summary>
    /// The arena after <paramref name="current"/>: the same one with no rotation; else the entry after it in the list
    /// (wrapping), or the list's first when the current arena is not in it (the arena the server started on).
    /// </summary>
    public static string NextArena(string current, IReadOnlyList<string> rotation)
    {
        current = Normalize(current);
        if (rotation.Count == 0) return current;
        int i = rotation.ToList().FindIndex(a => string.Equals(Normalize(a), current, StringComparison.OrdinalIgnoreCase));
        return Normalize(rotation[(i + 1) % rotation.Count]);
    }

    /// <summary>
    /// The options of the round after <paramref name="o"/>'s: <paramref name="o"/> with the next arena, its
    /// kind (a race or capture the flag arena names its own, and the goal that went with another kind is dropped), and
    /// a seed of its own (the last seed plus one, so a fixed --seed still replays). Scores start again by
    /// construction: it is a new game.
    /// </summary>
    public static ServerOptions Next(ServerOptions o)
    {
        string arena = NextArena(o.Arena, o.Rotation);
        var next = o with { Arena = arena, Seed = unchecked(o.Seed + 1) };
        if (string.Equals(arena, Normalize(o.Arena), StringComparison.OrdinalIgnoreCase)) return next;
        var (kind, teams) = ServerOptions.KindOf(arena);
        return next with
        {
            Kind = kind,
            Goal = kind == o.Kind ? o.Goal : I76.Sim.Missions.MeleeGoal.None,
            GoalValue = kind == o.Kind ? o.GoalValue : o.GoalValue > 0 ? DefaultLimit(kind) : 0,
            CtfTeams = kind == I76.Sim.Missions.MeleeKind.Ctf ? teams : o.CtfTeams,
        };
    }

    /// <summary>
    /// A co-op campaign's next mission (docs/multiplayer.md "Co-op campaigns"): after a win the one after <paramref name="o"/>'s in
    /// <see cref="ServerOptions.Rotation"/> (its first when the mission is not in it), after the last the first again with
    /// <see cref="ServerOptions.Loop"/>, else null (the campaign is over); after a failure, or a mission everyone left, the same
    /// mission again. Each with a seed of its own, as a melee's round.
    /// </summary>
    public static ServerOptions? NextCoop(ServerOptions o, bool? won)
    {
        string mission = Normalize(o.Coop ?? o.Arena);
        if (won == true)
        {
            var list = o.Rotation.Count > 0 ? o.Rotation : [mission];
            int i = list.ToList().FindIndex(a => string.Equals(Normalize(a), mission, StringComparison.OrdinalIgnoreCase));
            if (i == list.Count - 1 && !o.Loop) return null;
            mission = Normalize(list[(i + 1) % list.Count]).ToLowerInvariant();
        }
        return o with { Coop = mission, Arena = mission, Seed = unchecked(o.Seed + 1) };
    }

    /// <summary>
    /// The campaign a co-op game started on <paramref name="start"/> plays when no list is given: the missions of the install's co-op
    /// list (<c>MissionTitles.Coop</c>, the game's own order) in the same group as the start, from the list's first. I76's story is
    /// T01–T17 (the trip), its scenarios S01–S07 another; the Nitro Pack's is its whole list. The training ground (A01) is no trip
    /// mission (the original's shell has it apart): it is left out of the story, and a campaign started on it is that mission alone.
    /// Empty when the start is not in the list.
    /// </summary>
    public static IReadOnlyList<string> Campaign(IReadOnlyList<I76.Formats.Mission.MapListing> coop, string start)
    {
        start = Normalize(start);
        var at = coop.FirstOrDefault(m => m.Stem.Equals(start, StringComparison.OrdinalIgnoreCase));
        if (at is null) return [];
        if (Training(at)) return [at.Stem.ToLowerInvariant()];
        return [.. coop.Where(m => m.Group == at.Group && !Training(m)).Select(m => m.Stem.ToLowerInvariant())];
    }

    /// <summary>I76's training ground (A01, the Campaign group's 'a' mission).</summary>
    private static bool Training(I76.Formats.Mission.MapListing m) =>
        m.Group == I76.Formats.Mission.MissionTitles.Campaign && m.Stem.StartsWith('a');

    /// <summary>A limit for a round whose kind changed, when the host had set one (an unlimited game stays unlimited): the Nitro form's defaults.</summary>
    private static int DefaultLimit(I76.Sim.Missions.MeleeKind kind) => kind is I76.Sim.Missions.MeleeKind.Race or I76.Sim.Missions.MeleeKind.Ctf ? 3 : 0;
}
