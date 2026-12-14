using System.Text.RegularExpressions;
using I76.Formats.Mission;
using I76.Game.Shell;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The modern look's dash lamps (DashLight, Graphic Detail's Dash Lamps): the speedometer's and tachometer's needles are lit faces in the
/// original, near black under a night preset, while the dial faces are painted art shown as painted. With the lamps on the needles show
/// their own colour, warmed: in full at night, a share by day; off by default (the original's), and the 1997 look untouched.
/// </summary>
public class DashLightTests
{
    private static string Repo(params string[] path)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine([dir, .. path]))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!, .. path])).ReplaceLineEndings("\n");
    }

    private static Dictionary<string, string> Cfg(ShellSettings s)
    {
        var keys = new Dictionary<string, string>();
        s.WriteDashLight((k, v) => keys[k] = v.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return keys;
    }

    [Fact]
    public void OffByDefaultAndTheKeyRoundTripsOnlyWhenOn()
    {
        Assert.Equal(0, DashLight.Default);
        Assert.Equal(0, new ShellSettings().DashLight);
        Assert.Empty(Cfg(new ShellSettings()));
        var text = Cfg(new ShellSettings { DashLight = 40 });
        Assert.Equal(new Dictionary<string, string> { ["dash_light"] = "40" }, text);
        var back = new ShellSettings();
        back.ReadDashLight(k => text.GetValueOrDefault(k));
        Assert.Equal(40, back.DashLight);
        // absent or not a number: off; out of range: the end
        Assert.Equal(0, DashLight.Parse(null));
        Assert.Equal(0, DashLight.Parse("bright"));
        Assert.Equal(200, DashLight.Parse("999"));
        Assert.Equal(0, DashLight.Parse("-3"));
        // the row's steps: Off first, a percent the file holds shows as the nearest
        Assert.Equal("Off", DashLight.Names[0]);
        Assert.Equal(0, DashLight.StepOf(0));
        Assert.Equal(Array.IndexOf(DashLight.Steps, 100), DashLight.StepOf(90));
        Assert.Equal(DashLight.Steps.Length - 1, DashLight.StepOf(200));
        // Graphic Detail copies it with its page (Reset, Cancel)
        var to = new ShellSettings();
        GraphicsPages.Copy(GraphicsRow.DashLamps, new ShellSettings { DashLight = 150 }, to);
        Assert.Equal(150, to.DashLight);
    }

    [Fact]
    public void TheLampsAreFullAtNightAndKeepAShareByDay()
    {
        foreach (var p in Lighting.Presets)
        {
            float level = DashLight.Level(Daylight.Of(p.IsDay, p.Intensity), 100);
            if (!p.IsDay) Assert.Equal(DashLight.DayMatch, level);
            else Assert.Equal(DashLight.DayMatch * MathF.Max(1f - Math.Clamp(p.Intensity, 0f, 1f), DashLight.DayShare), level, 5);
        }
        // 100 at night: the share of the needle's colour that shows it as light as by day (a fifth: the whole colour is a pink no daylight gives)
        Assert.InRange(DashLight.DayMatch, 0.1f, 0.4f);
        // by day the lamps keep a share: the dials are in the cabin's shade
        Assert.Equal(DashLight.DayShare * DashLight.DayMatch, DashLight.Level(1f, 100), 5);
        Assert.InRange(DashLight.DayShare, 0.3f, 0.9f);
        Assert.Equal(DashLight.DayMatch, DashLight.Level(0f, 100), 5);
        Assert.Equal(DashLight.DayShare * DashLight.DayMatch, DashLight.Level(0.625f, 100), 5);   // dusk: the day's share still
        Assert.Equal(0.8f * DashLight.DayMatch, DashLight.Level(0.2f, 100), 5);
        Assert.Equal(1.5f * DashLight.DayMatch, DashLight.Level(0f, 150), 5);
        // off: nothing, by day or night
        Assert.Equal(0f, DashLight.Level(0f, 0));
        Assert.Equal(0f, DashLight.Level(1f, DashLight.Default));
    }

    [Fact]
    public void TheLevelReachesTheNeedlesMaterialInTheModernLookOnly()
    {
        var shader = Repo("game", "Shaders", "object.gdshaderinc");
        // the global, declared in the project, and the material flag
        Assert.Matches(@"(?m)^global uniform float " + DashLight.Global + ";", shader);
        Assert.Matches(@"(?m)^uniform bool " + DashLight.Uniform + " = false;", shader);
        Assert.Contains("\n" + DashLight.Global + "={", Repo("game", "project.godot"));
        // the emission: the face's colour times the lamp's level, in the modern look's half of the fragment (after #else, before #endif)
        int lamp = shader.IndexOf("if (" + DashLight.Uniform + ") EMISSION += c.rgb * DASH_LAMP * " + DashLight.Global, StringComparison.Ordinal);
        Assert.True(lamp > 0);
        int frag = shader.IndexOf("void fragment()", StringComparison.Ordinal);
        int modern = shader.IndexOf("#else", shader.IndexOf("#ifdef FAITHFUL\n\tALBEDO = i76_out", frag, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.InRange(lamp, modern, shader.IndexOf("#endif", modern, StringComparison.Ordinal));
        // the needles' material takes the flag, the lamp is warm white at unit luminance, and the level is set with the daylight and the setting
        var main = Repo("game", "Scripts", "Boot", "Main.cs");
        Assert.Contains("own.SetShaderParameter(I76.Game.Sim.DashLight.Uniform, true);", main);
        var c = Regex.Match(shader, @"const vec3 DASH_LAMP = vec3\(([\d.]+), ([\d.]+), ([\d.]+)\);").Groups;
        float r = float.Parse(c[1].Value, System.Globalization.CultureInfo.InvariantCulture), g = float.Parse(c[2].Value, System.Globalization.CultureInfo.InvariantCulture), b = float.Parse(c[3].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(0.2126f * r + 0.7152f * g + 0.0722f * b, 0.99f, 1.01f);
        Assert.True(r > g && g > b);
        Assert.Matches(@"Daylight\.Current = I76\.Game\.Sim\.Daylight\.Of\(light\.IsDay, light\.Intensity\);\n\s*I76\.Game\.Sim\.DashLight\.Refresh\(\);", main);
        Assert.Matches(@"DashLight\.Percent = s\.DashLight;\n\s*I76\.Game\.Sim\.DashLight\.Refresh\(\);", main);
    }
}
