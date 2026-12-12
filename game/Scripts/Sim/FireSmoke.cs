namespace I76.Game.Sim;

/// <summary>
/// Graphic Detail's Fire &amp; Smoke ([port] fire_smoke, FireSmokeRow): the rebuilt fire and smoke on or off, for everything that draws
/// either way (WreckFire's volume, DamageSmoke's smoke model, the rockets' trails, the guns' puffs, a blast's dust, a dying car's
/// blasts). Off, each draws as it did before the row. Rendering only.
/// </summary>
public static class FireSmoke
{
    /// <summary>The row (Main.ApplyGraphics); I76_FIRE_SMOKE=1 or 0 overrides it for a run.</summary>
    public static bool Setting;

    private static readonly bool? Hook = System.Environment.GetEnvironmentVariable("I76_FIRE_SMOKE") switch { "1" => true, "0" => false, _ => null };

    public static bool On => Hook ?? Setting;
}
