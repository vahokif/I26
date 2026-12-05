namespace I76.Net;

/// <summary>
/// The CB key in a co-op game (the port's, docs/multiplayer.md "CB voice"): one key for the poetry request and for talking. A tap
/// (let go within <see cref="TapSeconds"/>) asks for a poem; a hold talks, from the moment it becomes one (the voice is held back
/// until then, so a tap sends nothing). With nothing to talk with (CB Voice off, the CB off or muted, no microphone) every press
/// asks at once and a hold talks no more. A melee has no poems: its key talks from the press.
/// </summary>
public sealed class CbKey
{
    public const double TapSeconds = 0.25;
    private double _pressAt;
    private bool _was, _tapOnly;

    /// <summary>What one frame of the key does.</summary>
    /// <param name="Poem">Ask the server for a poem now.</param>
    /// <param name="Pressed">The key went down this frame on a press that may become a talk (open the microphone).</param>
    /// <param name="Early">Held, but not yet long enough to tell a tap from a hold: keep what the microphone hears, send nothing.</param>
    /// <param name="Talk">The key is a talk key now.</param>
    public readonly record struct Step(bool Poem, bool Pressed, bool Early, bool Talk);

    /// <param name="pressed">The key is down (and the game takes it: no menu over it).</param>
    /// <param name="now">Seconds, any steady clock.</param>
    /// <param name="canTalk">CB Voice on, the CB allowed, joined, a microphone chosen.</param>
    public Step Frame(bool pressed, double now, bool canTalk)
    {
        bool poem = false, down = false;
        if (pressed && !_was)
        {
            _pressAt = now;
            _tapOnly = !canTalk;
            if (_tapOnly) poem = true;
            else down = true;
        }
        else if (!pressed && _was && !_tapOnly && now - _pressAt < TapSeconds) poem = true;
        _was = pressed;
        bool early = pressed && !_tapOnly && now - _pressAt < TapSeconds;
        return new Step(poem, down, early, pressed && !early && !_tapOnly);
    }

    /// <summary>The press is long enough to be a hold (the notices about talking wait for this).</summary>
    public bool Held(bool pressed, double now) => pressed && now - _pressAt >= TapSeconds;
}
