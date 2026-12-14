using I76.Game.Shell;
using I76.Game.Ui;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The port's driving rules ([port] solid_cliffs, handbrake_keeps_steering, engine_off_coasts): off, the original's, unless the file
/// says true; written only when on; set from the Developer panel's Settings, from the next mission start.
/// </summary>
public class DrivingRulesSettingTests
{
    private static readonly (string Key, Func<ShellSettings, bool> Of)[] Rules =
    [
        ("solid_cliffs", s => s.SolidCliffs),
        ("handbrake_keeps_steering", s => s.HandbrakeKeepsSteering),
        ("engine_off_coasts", s => s.EngineOffCoasts),
    ];

    private static string ShellSource()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "I76.sln"))) return File.ReadAllText(Path.Combine(d.FullName, "game", "Scripts", "Shell", "Shell.cs"));
        throw new FileNotFoundException("Shell.cs");
    }

    [Fact]
    public void EachIsOffUntilChosenAndTheDeveloperPanelSetsIt()
    {
        foreach (var (key, of) in Rules)
        {
            var s = new ShellSettings();
            Assert.False(of(s), key);
            var e = DevSettings.All.Single(d => d.Key == key);
            Assert.Equal("false", e.Values[e.Get(s)]);
            Assert.Equal(DevWhen.NextMission, e.When);
            e.Set(s, 1);
            Assert.True(of(s), key);
            Assert.Equal(1, e.Get(s));
        }
    }

    [Fact]
    public void EachIsReadOffByDefaultAndWrittenOnlyWhenOn()
    {
        var shell = ShellSource();
        foreach (var (key, _) in Rules)
        {
            Assert.Contains($"GetValue(\"port\", \"{key}\", false)", shell);
            Assert.Contains($"c.SetValue(\"port\", \"{key}\", true);", shell);
            Assert.DoesNotContain($"c.SetValue(\"port\", \"{key}\", false)", shell);
        }
    }
}
