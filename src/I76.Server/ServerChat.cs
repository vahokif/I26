using System.Globalization;
using I76.Net;

namespace I76.Server;

/// <summary>
/// The dedicated server's own chat lines (docs/multiplayer.md "Chat commands and votes"). A server line that starts with "***" is
/// shown by the game as a console notice (the flags', the time limit's), not as "From Server:", so the server's answers and
/// announcements carry it; the player names that could pass for the server are not taken.
/// </summary>
public static class ServerChat
{
    /// <summary>The line as a console notice ("*** text"), cut to <see cref="Protocol.MaxChat"/>.</summary>
    public static string Label(string text)
    {
        var line = text.StartsWith("***", StringComparison.Ordinal) ? text : "*** " + text;
        return line.Length > Protocol.MaxChat ? line[..Protocol.MaxChat] : line;
    }

    /// <summary>
    /// A name that would read as the server's: "Server" (or "Server:..."), or one holding "***", compared as the screen shows
    /// it (cut as a join's name is, without spaces or invisible format characters, fullwidth letters as their ASCII).
    /// </summary>
    public static bool Reserved(string input)
    {
        var clean = new string(input.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > Protocol.MaxName) clean = clean[..Protocol.MaxName];
        var name = new string(clean.Where(c => !char.IsWhiteSpace(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .Select(c => c is >= '\uff01' and <= '\uff5e' ? (char)(c - 0xfee0) : c).ToArray());
        return name.Equals("Server", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Server:", StringComparison.OrdinalIgnoreCase)
            || name.Contains("***", StringComparison.Ordinal);
    }
}
