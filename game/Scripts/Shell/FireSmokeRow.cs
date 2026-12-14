namespace I76.Game.Shell;

/// <summary>
/// Fire &amp; Smoke ([port] fire_smoke, Graphic Detail > Effects, the modern look's): Original (the default: the wreck's fire and the puff
/// smoke as they were) or Rebuilt (the wreck's fire as a body of flame inside the charred hull, and smoke that rises, levels off and
/// spreads, from damage, rockets, guns and blasts: I76.Game.Sim.FireSmoke). Forward+ only; the 1997 look is unchanged.
/// </summary>
public static class FireSmokeRow
{
    public const int Original = 0, Rebuilt = 1;
    public static readonly string[] Names = ["Original", "Rebuilt"];
    public const string Label = "Fire & Smoke";
    private static readonly string[] Words = ["original", "rebuilt"];

    public static int Index(ShellSettings s) => Math.Clamp(s.FireSmoke, Original, Rebuilt);
    public static void Put(ShellSettings s, int v) => s.FireSmoke = Math.Clamp(v, Original, Rebuilt);
    public static void Step(ShellSettings s) => s.FireSmoke = (Index(s) + 1) % Names.Length;

    /// <summary>The file's word; none, or one this version does not know, is Original.</summary>
    public static int FromFile(string? word) => Math.Max(0, Array.IndexOf(Words, word?.Trim().ToLowerInvariant()));
    public static string Word(int v) => Words[Math.Clamp(v, Original, Rebuilt)];
}
