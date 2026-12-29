namespace I76.Formats.Imaging;

/// <summary>
/// What the screen shows for a colour the HUD draws (the target box, the 2D panels, the handset): the same as for the cockpit's own
/// art on the 3D dash, which is drawn as painted, unlit. The original draws its 2D overlays into the same frame as the 3D view, so on
/// the 3D card they reach the screen through the same Glide gamma ramp as the dash (MonitorBrightness), and on the software renderer
/// through the same palette. The port's HUD is Godot's 2D canvas over the 3D view, which the environment's tonemap and colour
/// correction do not reach; this table is that path for one sRGB channel value, 0..255 in and out, for whichever display the view has.
/// </summary>
public static class HudTone
{
    /// <summary>The view's display: the modern look (Filmic), the 1997 look on the 3D card or on the software renderer.</summary>
    public enum Display { Modern, Card1997, Software1997 }

    /// <summary>
    /// The table for <paramref name="display"/> at Monitor Brightness <paramref name="level"/>; <paramref name="modernBrightness"/> is the
    /// modern look's brightness adjustment for that level (1 at the shipped level).
    /// </summary>
    public static byte[] Table(Display display, int level, double modernBrightness = 1)
    {
        switch (display)
        {
            case Display.Card1997: return MonitorBrightness.CardCurve(level);
            case Display.Software1997: return MonitorBrightness.PaletteCurve(level);
        }
        var t = new byte[256];
        for (int i = 0; i < 256; i++) t[i] = (byte)Math.Clamp((int)Math.Round(Modern(i / 255.0, modernBrightness) * 255), 0, 255);
        return t;
    }

    /// <summary>
    /// The modern look's display of the cockpit's painted art (sRGB <paramref name="s"/>, 0..1): its linear colour is the light the
    /// art emits, which Godot's Filmic tonemap (white 1) takes to the screen, then the environment's brightness adjustment.
    /// </summary>
    public static double Modern(double s, double brightness = 1) => Math.Clamp(ToSrgb(Filmic(ToLinear(Math.Clamp(s, 0, 1)))) * brightness, 0, 1);

    public static double ToLinear(double s) => s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);

    public static double ToSrgb(double l) => l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;

    /// <summary>Godot's Filmic tonemap (Uncharted 2's curve with its exposure bias of 2) at white 1, linear in and out.</summary>
    public static double Filmic(double x)
    {
        static double H(double v)
        {
            const double a = 0.22 * 4, b = 0.30 * 2, c = 0.10, d = 0.20, e = 0.01, f = 0.30;
            return (v * (a * v + c * b) + d * e) / (v * (a * v + b) + d * f) - e / f;
        }
        return Math.Clamp(H(Math.Max(x, 0)) / H(1), 0, 1);
    }
}
