namespace I76.Formats.Audio;

/// <summary>
/// Audio Control's Loudness ([port] loudness; the original has none): a hi-fi loudness button for quiet listening. At low
/// levels the ear loses the bass most and the top octave somewhat (the equal-loudness contours), so a low shelf at 120 Hz
/// and a high shelf at 8 kHz lift them and leave the midrange alone (under 0.3 dB from 300 Hz to 4 kHz at High), and a trim
/// takes the whole mix down by the larger lift. Off (the default) is the original's sound. The game's effects are 11025 Hz
/// (nothing over 5.5 kHz): the high shelf reaches the music, the movies and a sound pack's sounds.
/// </summary>
public static class LoudnessEq
{
    /// <summary>The rows' values, the amount of compensation.</summary>
    public static readonly string[] Names = ["Off", "Low", "Medium", "High"];
    private static readonly string[] Keys = ["off", "low", "medium", "high"];
    public const int Off = 0, Max = 3;

    /// <summary>The shelves' corners: 60 Hz gets +8.4 dB and 100 Hz +6 at High; 10 kHz +2.3, 16 kHz the full +3.</summary>
    public const float LowHz = 120f, HighHz = 8000f;
    private static readonly float[] LowDb = [0, 3, 6, 9], HighDb = [0, 1, 2, 3];

    /// <summary>A shelf: its corner and its gain (dB) well past the corner; half that at it.</summary>
    public readonly record struct Shelf(float Hz, float Db)
    {
        /// <summary>Godot's shelf gain for <see cref="Db"/>: its shelves give the square of their gain far from the corner and the gain itself at it (measured).</summary>
        public float GodotGain => MathF.Pow(10f, Db / 40f);
    }

    /// <summary>A level's EQ: the two shelves and the trim, dB.</summary>
    public readonly record struct Curve(Shelf Low, Shelf High, float TrimDb);

    public static int Clamp(int level) => Math.Clamp(level, Off, Max);

    /// <summary>
    /// The EQ at a level. The trim is the larger shelf's gain: the shelves sit at opposite ends of the band, so their sum
    /// never passes the larger one (measured on Godot's shelves: 8.99997 dB at most for 9 and 3), and a full-scale tone at any
    /// frequency leaves no louder than it came; what a phase shift adds to a transient's peak is Master's limiter's, after it.
    /// </summary>
    public static Curve At(int level)
    {
        int l = Clamp(level);
        return new(new(LowHz, LowDb[l]), new(HighHz, HighDb[l]), -Math.Max(LowDb[l], HighDb[l]));
    }

    public static string Key(int level) => Keys[Clamp(level)];

    /// <summary>A [port] loudness value; anything else is Off.</summary>
    public static int Parse(string? key)
    {
        int i = Array.IndexOf(Keys, key?.Trim().ToLowerInvariant());
        return i < 0 ? Off : i;
    }
}
