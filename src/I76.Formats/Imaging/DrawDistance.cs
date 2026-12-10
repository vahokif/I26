namespace I76.Formats.Imaging;

/// <summary>
/// The port's Draw Distance (Graphic Detail), independent of the look: Original draws terrain and objects only to the
/// original's far clip (the world camera rebuild: 600 with Visibility Range on) with the sky's horizon beyond; Far draws to
/// 20 km as this port always did. View only: the game's own ranges (AI, weapons, visibility checks) are unaffected.
/// </summary>
public static class DrawDistance
{
    public const int Original = 0, Far = 1;
    public static readonly string[] Names = ["Original", "Far"];

    /// <summary>The original's far clip, metres from the eye: every stock map's (WRLD's Far Clip Dist).</summary>
    public const float OriginalClip = 600f;
    /// <summary>The nearest a map's far clip is taken at.</summary>
    public const float MinMapClip = 100f;
    public const float FarClip = 20000f;
    /// <summary>The modern look's distance fade at Original: clear to FogBegin, wholly sky by FogEnd, a little inside the clip so no edge shows.</summary>
    public const float FogBegin = 200f, FogEnd = 560f;

    /// <summary>A stored value as a setting: anything unknown or missing is Far, the default.</summary>
    public static int Parse(int? raw) => raw is Original ? Original : Far;

    /// <summary>The camera's far plane for a setting.</summary>
    public static float CameraFar(int setting) => setting == Original ? OriginalClip : FarClip;

    /// <summary>
    /// The 1997 look's far plane for a setting: at Original, the map's own far clip (<see cref="MapClip"/>); Far as the modern look's.
    /// </summary>
    public static float CameraFar1997(int setting, float mapClip) => setting == Original ? mapClip : FarClip;

    /// <summary>
    /// A map's far clip: WRLD's Far Clip Dist (an int, payload +0x137), which the original's world loader makes the camera's far plane
    /// with Visibility Range on. 600 in every stock mission, the base game's and the Nitro Pack's; a custom map can set its own. A map
    /// without one (0 or less, a short chunk) keeps 600; one nearer than 100 or farther than the Far setting's 20 km is held there.
    /// </summary>
    public static float MapClip(int? farClipDist) =>
        farClipDist is > 0 and var d ? System.Math.Clamp((float)d, MinMapClip, FarClip) : OriginalClip;

    /// <summary>Whether the modern look fades its distance into the sky (it hides the clip at Original; at Far nothing is clipped).</summary>
    public static bool ModernFog(int setting) => setting == Original;

    /// <summary>
    /// Whether the modern sky draws the mission's horizon panels: at Original, in place of the 3D ring, and only for a mission that has panels
    /// (a Nitro arena may name none, n01 and n03 among them; the unset texture array would read as white).
    /// </summary>
    public static bool ModernPanels(int setting, bool missionHasPanels) => ModernFog(setting) && missionHasPanels;
}
