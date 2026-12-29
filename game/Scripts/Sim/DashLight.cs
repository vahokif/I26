namespace I76.Game.Sim;

/// <summary>
/// The modern look's dash lamps (Graphic Detail's Dash Lamps; off by default): the speedometer's and tachometer's needles lit as by a lamp
/// behind the dial. The original lights the needles as any object face, by the scene's light, while the dial faces are painted art shown
/// as painted: measured in the original (retail 1.0, 640x480), the faces read the same by day and at night and the needles fall from
/// Oklab L 0.29-0.35 by day to 0.17 at night, a dark maroon on the black face. With the lamps on the needles also show their own colour,
/// warmed as a 12 V instrument bulb's light: in full at night, <see cref="DayShare"/> of it by day (the dials sit in the cabin's shade).
/// [port] dash_light in percent: 100 shows a needle at night as light as the sun shows it by day; I76_DASH_LIGHT overrides the file for
/// a run. The 1997 look is untouched.
/// </summary>
public static class DashLight
{
    /// <summary>Off: the original's needles.</summary>
    public const int Default = 0;
    /// <summary>The steps Graphic Detail's row offers.</summary>
    public static readonly int[] Steps = [0, 50, 100, 150];
    public static readonly string[] Names = [.. Steps.Select(p => p == 0 ? "Off" : $"{p}%")];
    public static int Percent = Default;
    public static readonly int? Hook = int.TryParse(System.Environment.GetEnvironmentVariable("I76_DASH_LIGHT"), out int h) ? h : null;

    /// <summary>The file's word (0 to 200), the default when absent or not a number.</summary>
    public static int Parse(string? s) => int.TryParse(s, out int p) ? Math.Clamp(p, 0, 200) : Default;

    /// <summary>The row's step for a percent: the nearest.</summary>
    public static int StepOf(int percent)
    {
        int best = 0;
        for (int i = 1; i < Steps.Length; i++) if (Math.Abs(Steps[i] - percent) < Math.Abs(Steps[best] - percent)) best = i;
        return best;
    }

    /// <summary>
    /// The share of the needle's painted colour that dash_light 100 shows at night: measured in the modern look (3440x1440, the dash
    /// glanced down), T01's needles by day at Oklab L 0.45 and 0.40 (speedometer, tachometer), T06's at night with this share 0.43 and
    /// 0.43 (0.25: 0.46; 0.35: 0.51; the whole colour: 0.64, a pink that no daylight shows).
    /// </summary>
    public const float DayMatch = 0.2f;

    /// <summary>
    /// The share of the night's level the lamps keep by day: the dials sit in the cabin's shade, where the scene's light alone leaves
    /// the needles a dark maroon on the black faces (86,31,31 in a noon capture).
    /// </summary>
    public const float DayShare = 0.6f;

    /// <summary>The lamps' level at <paramref name="daylight"/> (Daylight.Of: 1 in full sun, 0 at night): the share of the needle's colour shown, <see cref="DayShare"/> of the night's by day.</summary>
    public static float Level(float daylight, int percent) => Math.Clamp(percent, 0, 200) / 100f * DayMatch * MathF.Max(1f - Math.Clamp(daylight, 0f, 1f), DayShare);

    /// <summary>The level now: the setting (or the hook) at the mission's daylight.</summary>
    public static float Current => Level(Daylight.Current, Hook ?? Percent);

    /// <summary>The object shader's global (object.gdshaderinc, the materials with dash_lamp).</summary>
    public const string Global = "i76_dash_light";
    /// <summary>The material flag of the faces the lamps light (the needles).</summary>
    public const string Uniform = "dash_lamp";

    public static void Refresh() => I76.Game.World.ObjectLight.Set(Global, Current);
}
