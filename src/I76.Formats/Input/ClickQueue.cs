namespace I76.Formats.Input;

/// <summary>
/// The left clicks a menu has not handled yet, each where the button went down: one a frame, so a pointer that has already moved on
/// does not take the click with it, and two quick clicks in one slow frame are two. At most <see cref="Most"/> wait.
/// </summary>
public sealed class ClickQueue
{
    public const int Most = 4;
    private readonly Queue<(int X, int Y)> _waiting = new();

    /// <summary>The button went down at (x, y).</summary>
    public void Press(int x, int y) { if (_waiting.Count < Most) _waiting.Enqueue((x, y)); }

    /// <summary>The next click, or null; called once a frame.</summary>
    public (int X, int Y)? Take() => _waiting.Count > 0 ? _waiting.Dequeue() : null;

    /// <summary>Another screen is up: the clicks left were for the one before.</summary>
    public void Clear() => _waiting.Clear();
}
