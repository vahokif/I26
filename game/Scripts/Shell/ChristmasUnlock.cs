using I76.Formats.Festive;

namespace I76.Game.Shell;

/// <summary>
/// Whether the Christmas extras (<see cref="Christmas"/>, docs/hidden-content.md §7) are out for this player: by the local date, by the password typed on the
/// main menu (for the run), or forced by --christmas / --no-christmas or I76_CHRISTMAS. That alone decides in single player. A network game has them
/// only with its host's Hidden Weapons &amp; Cars on and unlocked there; a joiner's own date or password never counts in it. The falling snow alone goes by <see cref="Own"/> everywhere. Only the menus, a host's setup and that snow ask; the simulation never does.
/// </summary>
public static class ChristmasUnlock
{
    private static bool _typed;

    /// <summary>--christmas (true), --no-christmas (false); null leaves it to the environment and the rule.</summary>
    public static bool? Force { get; set; }

    /// <summary>The host's word while in its game (<see cref="I76.Net.JoinAccept.Christmas"/>); null out of one.</summary>
    public static bool? Host { get; set; }

    /// <summary>What the network forms say of the game being set up or picked; null in the local ones.</summary>
    public static Func<bool>? Net { get; set; }

    /// <summary>This player's own: what single player goes by, and the unlock of a game they host.</summary>
    public static bool Own => Christmas.Unlocked(Force ?? Christmas.ForcedBy(System.Environment.GetEnvironmentVariable(Christmas.ForceVariable)), _typed, DateTime.Now);

    public static bool On => Host ?? Net?.Invoke() ?? Own;

    /// <summary>The last letters typed on the main menu.</summary>
    private static string _letters = "";

    /// <summary>Takes what was typed on the main menu since the last frame; true when it completes the password and the extras are out.</summary>
    public static bool Typed(string text)
    {
        foreach (char c in text)
        {
            _letters += char.ToUpperInvariant(c);
            if (_letters.Length > Christmas.Password.Length) _letters = _letters[^Christmas.Password.Length..];
            if (_letters != Christmas.Password) continue;
            _letters = "";
            _typed = true;
            return Own;
        }
        return false;
    }
}
