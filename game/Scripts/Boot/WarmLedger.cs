namespace I76.Game.Boot;

/// <summary>
/// What the effects' rehearsal made (Main.WarmSteps): every node added to the tree for it, by instance id, and whether any is still
/// there once it is over. Nothing of it may reach play: a leak is reported and the rehearsal is not trusted.
/// </summary>
public sealed class WarmLedger
{
    private readonly Dictionary<ulong, string> _made = [];

    public int Count => _made.Count;

    /// <summary>A node made for the rehearsal (<paramref name="what"/>: its path, for the report).</summary>
    public void Made(ulong id, string what) => _made.TryAdd(id, what);

    public bool Contains(ulong id) => _made.ContainsKey(id);

    /// <summary>The ones still alive by <paramref name="alive"/> (in the tree), in the order they were made.</summary>
    public IReadOnlyList<string> Leaks(Func<ulong, bool> alive) => [.. _made.Where(kv => alive(kv.Key)).Select(kv => kv.Value)];
}
