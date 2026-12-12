namespace I76.Game.Sim;

/// <summary>
/// One of the Developer panel's Smoke levers: its [port] key, the name SmokeTune knows it by, its default, the steps the panel
/// offers (a value set by hand in the file is kept as written, within the first and last step), its words when it is a choice
/// (the file then holds the word; the steps are 0, 1, 2 ...), and its tooltip.
/// </summary>
public sealed record SmokeLever(string Key, string Tune, float Default, float[] Steps, string[]? Words, string Tip);

/// <summary>
/// The Developer panel's Smoke group (docs/dev-hooks.md): the rebuilt smoke's levers, live, saved in shell.cfg's [port] each only
/// when not its default. The model (legacy, stage 1 to 3; stage 3 by default), the opacity cap for young and old smoke, how much
/// smoke each source gives, how it spreads, rises, drifts and how long it lasts, soot's darkness, the lighting, the component
/// smoke and its colours, the layer's resolution. The run's hooks (I76_SMOKE_SOURCES,
/// I76_SMOKE_TUNE ...) win over the levers. Rendering only.
/// </summary>
public static class SmokeDial
{
    private static readonly string[] OffOn = ["off", "on"];
    private static SmokeLever Num(string name, float dflt, float[] steps, string tip) => new("smoke_" + name, name, dflt, steps, null, tip);
    private static SmokeLever Choice(string name, int dflt, string[] words, string tip) => new("smoke_" + name, name, dflt, [.. Enumerable.Range(0, words.Length).Select(i => (float)i)], words, tip);

    public static readonly SmokeLever[] Levers =
    [
        Num("mass", 0.5f, [0.15f, 0.25f, 0.35f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f], "The amount of every smoke (0.5; 1 was the first default)."),
        Num("minutes", 5f, [0.5f, 1f, 2f, 3f, 5f, 8f, 12f], "How long smoke lasts, minutes (5); it thins away over the last three tenths. Gun smoke, trails and damage smoke last a share of it."),
        Num("reach", 14f, [6f, 8f, 10f, 14f, 20f, 30f, 60f, 200f], "How far smoke spreads before it is gone, metres (14): it thins away from half that width, so smoke stays a cloud by its source. 200: as it was, every fire's smoke spreading for its whole life into a thin pall over the whole field."),
        Num("soot", 0.75f, [0f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f], "Soot's darkness: sooty smoke darker over 1, lighter under (0.75)."),
        Choice("parts", 1, OffOn, "Component smoke: a damaged car smokes from what is damaged, in that part's colour, at its place: engine blue to black (steam at the nose), brakes pale yellow at the wheels, a burst tyre dark at its wheel, suspension tan dust, a weapon acrid green-white at its mount, chassis rust-brown at the sill. off: by the health gauge, from the engine bay, as before."),
        Num("skid_amount", 2f, [0f, 0.5f, 1f, 1.5f, 2f, 3f, 4f, 6f], "Tyre skid smoke's amount (2): smoke in the ground's colour at the rear tyres while the car lays skid marks, gone in a couple of seconds. 0: none."),
        Choice("layer_res", LayerRes.Default, LayerRes.Words, "The smoke layer's resolution against the picture: half each way, two thirds, or full (sharper edges, more GPU time)."),
        new("fire_volume_len", "fire_volume_len", 2f, [0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f], null, "The burning wreck's flames' length over the body (2: some 2.9 m at full heat)."),
        new("fire_blast_opacity", "fire_blast_opacity", 0.75f, [0.3f, 0.4f, 0.5f, 0.6f, 0.75f, 0.9f, 1f], null, "How opaque an explosion's fireball and smoke are drawn (0.75; 1 as first made, which hid what was behind)."),
        new("fire_burn_s", "fire_burn_s", 180f, [10f, 30f, 60f, 120f, 180f, 300f, 600f], null, "Fire model volume: the seconds a wreck burns at its full (180), after the burst and before it fades."),
    ];

    /// <summary>A lever by its [port] key.</summary>
    public static SmokeLever? Find(string key) => Array.Find(Levers, l => l.Key == key);

    /// <summary>A key's text from the file as its value: a choice's word (or its number), a number kept within the lever's steps; null: absent or unreadable, the default.</summary>
    public static float? Parse(SmokeLever l, string? text)
    {
        text = text?.Trim().Trim('"');
        if (string.IsNullOrEmpty(text)) return null;
        if (l.Words is { } words)
        {
            int i = Array.FindIndex(words, w => string.Equals(w, text, StringComparison.OrdinalIgnoreCase));
            if (i < 0 && text.ToLowerInvariant() is "true" or "false") i = text.ToLowerInvariant() == "true" ? 1 : 0;
            if (i < 0 && int.TryParse(text, out int n) && n >= 0 && n < words.Length) i = n;
            return i < 0 ? null : i;
        }
        return float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) && float.IsFinite(v)
            ? Math.Clamp(v, l.Steps[0], l.Steps[^1]) : null;
    }

    /// <summary>A value as the file writes it: a choice's word, a number.</summary>
    public static string Text(SmokeLever l, float v) =>
        l.Words is { } words ? words[Math.Clamp((int)v, 0, words.Length - 1)] : v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The step nearest a value (the panel's slider or button).</summary>
    public static int Nearest(SmokeLever l, float v)
    {
        int best = 0;
        for (int i = 1; i < l.Steps.Length; i++) if (MathF.Abs(l.Steps[i] - v) < MathF.Abs(l.Steps[best] - v)) best = i;
        return best;
    }

    /// <summary>The levers that are not at their default (by [port] key), into the drawing (SmokeTune), at once.</summary>
    public static void Apply(IReadOnlyDictionary<string, float> values)
    {
        var tune = new Dictionary<string, float>();
        foreach (var l in Levers) if (values.TryGetValue(l.Key, out float v)) tune[l.Tune] = v;
        SmokeTune.SetDial(tune);
    }
}
