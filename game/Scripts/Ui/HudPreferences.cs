using I76.Game.Shell;

namespace I76.Game.Ui;

/// <summary>Compact instruments (Graphic Detail, Car &amp; Cockpit), applied on mission start and live from the in-game pad.</summary>
public static class HudPreferences
{
    public static bool Compact { get; private set; }
    /// <summary>The strip's share of the window's width in percent; 0 sizes it by the window's height.</summary>
    public static int WidthPercent { get; private set; }
    public static readonly int[] Widths = [0, 30, 40, 50, 60, 70, 80, 90, 100];
    public static readonly string[] WidthNames = ["Original", .. Widths.Skip(1).Select(x => $"{x}%")];
    public static int WidthIndex(ShellSettings s) => Array.IndexOf(Widths, Widths.MinBy(x => Math.Abs(x - s.CompactHudWidth)));
    public static void Apply(ShellSettings s)
    {
        Compact = s.CompactExternalHud;
        WidthPercent = s.CompactHudWidth;
    }
}
