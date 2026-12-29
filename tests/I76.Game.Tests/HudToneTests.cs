using I76.Formats.Imaging;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The HUD's colours (HudTone). The original draws its overlays into the frame the 3D view is in, so they reach the screen through
/// the same display as the cockpit's art on the dash: on the 3D card the damage panel's olive, palette (66, 72, 32), shows as the Glide
/// ramp takes it, (90, 96, 52), on the dash and on the 2D panel alike.
/// </summary>
public class HudToneTests
{
    [Fact]
    public void The1997CardShowsTheHudThroughTheGlideRamp()
    {
        var t = HudTone.Table(HudTone.Display.Card1997, MonitorBrightness.Default);
        Assert.Equal(MonitorBrightness.GlideRamp(), t);
        Assert.Equal((90, 96, 52), ((int)t[66], (int)t[72], (int)t[32]));
    }

    [Fact]
    public void TheTableFollowsTheLookAndMonitorBrightness()
    {
        Assert.Equal(MonitorBrightness.CardCurve(3), HudTone.Table(HudTone.Display.Card1997, 3));
        Assert.Equal(MonitorBrightness.CardCurve(7), HudTone.Table(HudTone.Display.Card1997, 7));
        // the software renderer shows the palette through the level's curve, no card ramp: at the shipped level the colours as they are
        var sw = HudTone.Table(HudTone.Display.Software1997, 3);
        for (int i = 0; i < 256; i++) Assert.Equal(i, sw[i]);
        Assert.Equal(MonitorBrightness.PaletteCurve(7), HudTone.Table(HudTone.Display.Software1997, 7));
    }

    [Fact]
    public void TheModernLookShowsTheHudThroughFilmic()
    {
        var t = HudTone.Table(HudTone.Display.Modern, 3, 1);
        // Filmic at white 1: black and white stay, the curve rises throughout
        Assert.Equal(0, t[0]);
        Assert.Equal(255, t[255]);
        for (int i = 1; i < 256; i++) Assert.True(t[i] >= t[i - 1]);
        // the panel's olive as the modern dash shows the same art: lifted, as Filmic lifts the dark middle
        Assert.Equal((82, 91, 38), ((int)t[66], (int)t[72], (int)t[32]));
        Assert.Equal((int)Math.Round(HudTone.ToSrgb(HudTone.Filmic(HudTone.ToLinear(128 / 255.0))) * 255), t[128]);
        // the brightness adjustment scales the result, as the environment's does after the tonemap
        var hi = HudTone.Table(HudTone.Display.Modern, 6, 1.21);
        Assert.True(hi[100] > t[100] + 10, $"{hi[100]} over {t[100]}");
        Assert.Equal(255, hi[255]);
    }

    [Fact]
    public void FilmicIsGodotsCurve()
    {
        // tonemap_filmic in Godot's tonemap shader, white 1: 1 maps to 1, 0 to 0, a mid grey of 0.18 to about 0.31
        Assert.Equal(1, HudTone.Filmic(1), 9);
        Assert.Equal(0, HudTone.Filmic(0), 9);
        Assert.InRange(HudTone.Filmic(0.18), 0.30, 0.31);
    }
}
