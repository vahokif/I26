using System.Text.RegularExpressions;
using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// A shell.cfg save keeps the keys this build does not know (ShellSettings.KeptOnSave): Save wrote the file from its own keys alone, so
/// a build sharing the user folder with an older or newer one dropped every key the other had added at its first save.
/// </summary>
public class SettingsKeysTests
{
    private static string Source(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "I76.sln"))) return File.ReadAllText(Path.Combine(d.FullName, rel));
        throw new FileNotFoundException(rel);
    }

    /// <summary>KnownKeys is every key ShellSettings reads or writes: a key added to Load or Save fails here until it is listed.</summary>
    [Fact]
    public void TheKnownKeysAreTheOnesLoadAndSaveUse()
    {
        var text = Source("game/Scripts/Shell/Shell.cs");
        text = text[text.IndexOf("public sealed class ShellSettings", StringComparison.Ordinal)..];
        var used = Regex.Matches(text, "\\(\"(shell|port|nitro)\", \"([a-z0-9_]+)\"").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToHashSet();
        // the play flags and difficulty are written for either game by a variable section
        foreach (var section in new[] { "shell", "nitro" }) { used.Add((section, "play")); used.Add((section, "difficulty")); }
        Assert.Empty(used.Except(ShellSettings.KnownKeys).Select(k => $"{k.Item1}/{k.Item2}"));
        Assert.Empty(ShellSettings.KnownKeys.Except(used).Select(k => $"{k.Item1}/{k.Item2}"));
    }

    [Fact]
    public void ASaveKeepsTheKeysAndSectionsThisBuildDoesNotKnow()
    {
        (string, string)[] disk =
        [
            ("shell", "version"), ("port", "vegetation"),
            ("port", "look_1997"),                                  // known, and left out by this save (off): it goes
            ("port", "developer_tools"),                            // the older name, read only to carry it over: it goes
            ("port", "terrain_shadows"), ("port", "smart_ai"),      // another build's keys: kept
            ("other", "flag"),                                      // another build's section: kept
        ];
        var written = new HashSet<(string, string)> { ("shell", "version"), ("port", "vegetation") };
        var kept = ShellSettings.KeptOnSave(disk, (s, k) => written.Contains((s, k))).ToList();
        Assert.Equal([("port", "terrain_shadows"), ("port", "smart_ai"), ("other", "flag")], kept);
    }

    /// <summary>A key this build writes is never also carried over from the file (the file's word would replace this save's).</summary>
    [Fact]
    public void AKeyTheSaveWritesIsNotCarriedOver() =>
        Assert.Empty(ShellSettings.KeptOnSave([("port", "smart_ai")], (s, k) => true));
}
