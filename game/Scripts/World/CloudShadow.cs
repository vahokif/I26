using Godot;

namespace I76.Game.World;

/// <summary>
/// The shadow of the mission sky's own clouds (docs/cloud-shadows.md). A shader slides a point of the world up
/// the sun onto the sky's dome and takes the sun out of it wherever the sheet shows cloud, so a shadow arrives
/// under the cloud hanging over it and the two drift together. Nothing is drawn and no light is cast: that is
/// what lets it cover the whole extended terrain without a shadow cascade, and cost a texture fetch instead. The
/// sheet is where the sky puts it — over the eye, out to the dome's own edge — so the shade reaches the ground the
/// sky can have cloud over and no further, which is the difference between a cloud shadow and a cloud seen
/// through a distant mountain. Only the modern look asks for it — the 1997 look lights the world from the mission's
/// own ramp and has no sun to lose (docs/deviations.md).
/// The strength, the sky's fill and the look are decided here; the shaders only multiply by the result.
/// </summary>
public static class CloudShadow
{
    /// <summary>
    /// How much of the sun a thick cloud takes by day. What is left is the sky's fill, which the shaders give
    /// back, so this is the depth of the shade and not of black: 0.65 leaves a desert shade about half as bright
    /// as the sun beside it. I76_CLOUD_SHADOW overrides it (0 turns the feature off).
    /// </summary>
    public static readonly float DayStrength = Env("I76_CLOUD_SHADOW", 0.65f);

    /// <summary>
    /// The same by moonlight, which is a fiftieth of daylight and needs the ground lit enough to drive on.
    /// </summary>
    public static readonly float NightStrength = DayStrength * 0.4f;

    /// <summary>
    /// The sky's fill is the environment's ambient, which for the modern look is the sky's own radiance times
    /// AmbientLightEnergy; this scales the estimate the shaders add back (I76_CLOUD_FILL). Too high and a shade
    /// looks milky, too low and it looks like a bruise: matched on captures, as the night sky's gain was.
    /// </summary>
    public static readonly float FillGain = Env("I76_CLOUD_FILL", 1.0f);

    /// <summary>
    /// How much of a paint's mirror the thickest cloud takes (I76_CLOUD_SHINE, 0 leaves the shine alone).
    /// A hull is mostly reflection and the engine gives no per-pixel hold on the sun's specular, so a shade that
    /// only touches the albedo leaves a car mirror-bright over shaded ground; this takes a share of the shine
    /// with the shade instead. It is deliberately a share: the same lobe carries the sky's reflection, and the
    /// sky overhead is still bright on a cloudy day. Matched on captures, as the fill was.
    /// </summary>
    public static readonly float Shine = Env("I76_CLOUD_SHINE", 0.6f);

    /// <summary>
    /// Graphic Detail's Cloud Speed, and what each choice divides the scroll by. The sky and the shade read one
    /// global, so a quarter speed is a quarter for both and a shadow cannot run ahead of its cloud.
    /// </summary>
    public static readonly string[] SpeedNames = ["Normal", "Half", "Quarter"];
    public static readonly float[] Speeds = [1.0f, 0.5f, 0.25f];

    private static float _strength;       // the mission's, before the look turns it off
    private static bool _mode1997;
    private static bool _enabled = true;  // Graphic Detail's Cloud Shadows
    private static bool _sceneOff;        // a scene that lights itself is up: the garage, with its own noon
    private static int _speed;
    private static Vector3 _fill;

    /// <summary>
    /// The cloud sheet, its dome and its levels come off the mission's modern sky material, so the shadow
    /// cannot drift from the sky it belongs to: same texture, same dome scale, same scroll, same thresholds.
    /// Null, or a sky with no sheet, and there is nothing to cast a shadow.
    /// </summary>
    public static void Configure(ShaderMaterial? sky, Color skyMean)
    {
        if (sky is null) return;
        if (sky.GetShaderParameter("clouds").As<Texture2D>() is not { } tex) return;
        // the sheet through the rendering server and not ObjectLight: what that remembers is put back over a live
        // mission, and a mission's texture freed by then would go with it
        RenderingServer.GlobalShaderParameterSet("i76_cloud_tex", tex);
        var radius = Param(sky, "radius", 6000.0f);
        var drop = Param(sky, "drop", 5400.0f);
        ObjectLight.Set("i76_cloud_dome", new Vector2(radius, drop));
        ObjectLight.Set("i76_cloud_scroll", Param(sky, "scroll_per_second", 0.02997f));
        ObjectLight.Set("i76_cloud_shine", Shine);
        _sceneOff = false;    // a mission's own sky: whatever scene was up before this is gone
        ObjectLight.Set("i76_cloud_speed", Speeds[_speed]);
        // the sheet's open-sky and cloud colours, measured per mission (SkyColours.Measure), read as the sky reads
        // them; the cover ramp over that cloudiness is the sky's, with the capture hook over it: I76_CLOUD_SPAN=0,0.05
        // reads the whole sheet as cloud, which is how a shade is looked at without waiting for one to blow over the car
        RenderingServer.GlobalShaderParameterSet("i76_cloud_sky_ref", sky.GetShaderParameter("sky_ref").VariantType == Variant.Type.Vector3 ? sky.GetShaderParameter("sky_ref").AsVector3() : new Vector3(0.05f, 0.12f, 0.45f));
        RenderingServer.GlobalShaderParameterSet("i76_cloud_ref", sky.GetShaderParameter("cloud_ref").VariantType == Variant.Type.Vector3 ? sky.GetShaderParameter("cloud_ref").AsVector3() : new Vector3(0.8f, 0.8f, 0.8f));
        var span = System.Environment.GetEnvironmentVariable("I76_CLOUD_SPAN")?.Split(',') is [var lo, var hi]
            && float.TryParse(lo, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var l)
            && float.TryParse(hi, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h)
            ? new Vector2(l, h) : new Vector2(0.03f, 0.75f);
        ObjectLight.Set("i76_cloud_span", span);
        var mean = skyMean.SrgbToLinear();   // the shader works in linear, the measured colours are stored sRGB
        _fill = new Vector3(mean.R, mean.G, mean.B) * FillGain;
    }

    /// <summary>
    /// The sun (Godot frame, toward it, as the object shaders have it), whether it is day, and how much ambient
    /// the environment sends with that sky. Called whenever the sky is rebuilt, which is how the strength and
    /// the fill follow the hour.
    /// </summary>
    public static void SetSun(Vector3 sun, bool day, float ambientEnergy)
    {
        _strength = day ? DayStrength : NightStrength;
        ObjectLight.Set("i76_cloud_sun", sun);
        // the fill is what the sky gives a surface per unit albedo, and the environment's ambient is that
        ObjectLight.Set("i76_cloud_fill", _fill * ambientEnergy);
        Apply();
    }

    /// <summary>The 1997 look: no sun, so nothing for a cloud to step in front of.</summary>
    public static void SetLook(bool mode1997)
    {
        _mode1997 = mode1997;
        Apply();
    }

    /// <summary>
    /// Rebase moved a new part of the map to the centre; the pattern stays where the map has it, so a shadow
    /// does not jump sideways as the trip covers a tile.
    /// </summary>
    public static void SetOrigin(System.Numerics.Vector3 gameOrigin) =>
        ObjectLight.Set("i76_cloud_anchor", I76.Game.Sim.Coords.ToGodot(gameOrigin));

    /// <summary>
    /// Graphic Detail's Cloud Shadows. Off leaves the sky and its clouds drawn as they were; only nothing under
    /// them darkens any more. The 1997 look has nothing to turn off: its light is the mission's ramp, and a
    /// cloud never steps in front of that.
    /// </summary>
    public static void SetEnabled(bool on)
    {
        _enabled = on;
        Apply();
    }

    /// <summary>
    /// Graphic Detail's Cloud Speed: an index into <see cref="Speeds"/>. Both the sky's drift and the shade's
    /// multiply the engine's own clock, so a change slides the pattern once rather than carrying its place over;
    /// what cannot happen is the two parting company.
    /// </summary>
    public static void SetSpeed(int choice)
    {
        _speed = SpeedFor(choice);
        ObjectLight.Set("i76_cloud_speed", Speeds[_speed]);
    }

    /// <summary>The setting, with I76_CLOUD_SPEED (0 or normal, 1 or half, 2 or quarter) over it: the capture hook for the drift.</summary>
    public static int SpeedFor(int setting) => System.Environment.GetEnvironmentVariable("I76_CLOUD_SPEED")?.ToLowerInvariant() switch
    {
        "0" or "normal" => 0, "1" or "half" => 1, "2" or "quarter" => 2, _ => Math.Clamp(setting, 0, Speeds.Length - 1),
    };

    /// <summary>
    /// Where the sun above a point of the world (Godot frame, so the eye is at the origin) meets the sky's sheet,
    /// or null where there is no sheet over that point. The sky draws its clouds on a sphere of <paramref
    /// name="radius"/> whose centre sits <paramref name="drop"/> below the eye, so it covers the ground only out to
    /// about sqrt(r²−d²) — and a point past that has its sun coming from the sky behind it, not from under cloud.
    /// The shaders do this per pixel; it is here as a number a test can hold, since the bug it pins — a shade on a
    /// peak 6 km out, reading as cloud inside the rock — is geometry rather than taste. The sun is the unit
    /// direction the shaders have, and the crossing is the far one: the sheet above, never the one under.
    /// </summary>
    public static Vector3? SheetHit(Vector3 point, Vector3 sun, float radius, float drop)
    {
        var o = point + new Vector3(0, drop, 0);   // from the sheet's centre, which is below the eye
        var c = o.LengthSquared() - radius * radius;
        if (c >= 0f) return null;                  // outside the dome: the sky here is open, cloudless haze
        var b = o.Dot(sun);
        return point + sun * (-b + Mathf.Sqrt(b * b - c));   // the far crossing: the sheet above, not the one under
    }

    /// <summary>
    /// How much of the sheet over a crossing the sky actually shows: below a few degrees it fades its own clouds
    /// into the horizon colour (the same 0 to 0.12 its own mix uses), and the crossing of a point near the dome's
    /// rim runs down into that fade — which is what ends a shade rather than cutting it off at a circle.
    /// </summary>
    public static float SheetShows(Vector3 hit)
    {
        var e = hit.Y / Mathf.Max(hit.Length(), 1f);
        var t = Mathf.Clamp(e / 0.12f, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static void Apply() => ObjectLight.Set("i76_cloud_shadow",
        _mode1997 || _sceneOff || !_enabled ? 0.0f : _strength);

    /// <summary>A scene that lights itself is up: the 3D garage lights its own car with the mission's globals.</summary>
    public static void Off()
    {
        _sceneOff = true;
        // through the rendering server and not ObjectLight: what that remembers is put back over a live mission,
        // and the garage's 0 would go with it
        RenderingServer.GlobalShaderParameterSet("i76_cloud_shadow", 0.0f);
    }

    /// <summary>...and has closed, so the mission's shade is due back as the menu and the look have it.</summary>
    public static void Resume()
    {
        _sceneOff = false;
        Apply();
    }

    private static float Param(ShaderMaterial m, string name, float fallback) =>
        m.GetShaderParameter(name).VariantType == Variant.Type.Float ? m.GetShaderParameter(name).AsSingle() : fallback;

    private static float Env(string name, float fallback) =>
        float.TryParse(System.Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? Mathf.Clamp(v, 0.0f, 1.0f) : fallback;
}
