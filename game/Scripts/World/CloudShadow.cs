using Godot;

namespace I76.Game.World;

/// <summary>
/// The shadow of the mission sky's own clouds (docs/cloud-shadows.md). A shader follows a point of the world up
/// the sun to the clouds the sky draws and takes the sun out of it as far as the cloud there stops it, so a shadow
/// arrives under the cloud hanging over it and the two drift together. With Volumetric clouds that is the sky's
/// layer, fixed in the world: the same cover, the same wind on the same clock (<see cref="SetLayer"/>,
/// <see cref="SetDrift"/>), so every player sees a shade under the same cloud. With Flat clouds it is the flat
/// sky's dome over the eye, out to the dome's own edge. Nothing is drawn and no light is cast: that is what lets it
/// cover the whole extended terrain without a shadow cascade, at one texture fetch (the volumetric layer's shade is worked
/// out around the eye into <see cref="CloudShadowMap"/>). Only the modern look asks
/// for it — the 1997 look lights the world from the mission's own ramp and has no sun to lose (docs/deviations.md).
/// The strength, the softness, the sky's fill and the look are decided here; the shaders only multiply by the result.
/// </summary>
public static class CloudShadow
{
    /// <summary>
    /// How much of the sun the thickest cloud takes by day (straight up, as the sky draws it; what a thinner one
    /// takes goes with its optical depth, so a veil takes a few per cent of this). What is left is the sky's fill, which the shaders give back, so this is the depth of the shade and not of
    /// black. Low on purpose: under a layer 1.5 km up most of the ground's light is the bright sky around the cloud,
    /// and a real cloud's shade on a desert is a soft dimming rather than a dark stain. I76_CLOUD_SHADOW overrides it
    /// (0 turns the feature off).
    /// </summary>
    public const float DefaultStrength = 0.5f;
    public static readonly float DayStrength = StrengthFrom(System.Environment.GetEnvironmentVariable("I76_CLOUD_SHADOW"));

    /// <summary>
    /// Metres of ground a shade's edge spreads over: the cover is read at a mip level this coarse. The finest the range
    /// allows, as the owner chose it: the map's 35 m texels and the three looks' shear soften it enough, and a coarser
    /// level washed the shade out into a broad dimming. I76_CLOUD_SOFT overrides it, within <see cref="SoftRange"/>.
    /// </summary>
    public const float DefaultSoft = 20f;
    public static readonly (float Min, float Max) SoftRange = (20f, 2000f);
    public static readonly float Soft = SoftFrom(System.Environment.GetEnvironmentVariable("I76_CLOUD_SOFT"));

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

    private static float _strength;       // the mission's, before the look turns it off
    private static bool _mode1997;
    private static bool _enabled = true;  // Graphic Detail's Cloud Shadows
    private static bool _sceneOff;        // a scene that lights itself is up: the garage, with its own noon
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
        ObjectLight.Set("i76_cloud_soft", Soft);
        _sceneOff = false;    // a mission's own sky: whatever scene was up before this is gone
        // a new sky starts flat; Main's ApplyClouds hands over the volumetric layer when it swaps the shader in
        if (!sky.Shader.ResourcePath.Contains("volumetric")) SetLayer(null);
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
        CloudShadowMap.Invalidate();   // the map's texels are the shade down this sun's way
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
    /// The volumetric layer, off the sky's own material (sky_volumetric.gdshaderinc), or null when the sky is flat:
    /// the cover map, the noise that pushes it about, the floor, depth, repeat and shear, the wind's way, the haze.
    /// The shade reads the cover through the same placement as the sky (cloud_layer.gdshaderinc), so these are the
    /// only numbers it needs, and none of them is written twice.
    /// </summary>
    public static void SetLayer(ShaderMaterial? vol)
    {
        if (vol is null || vol.GetShaderParameter("cover_map").As<Texture2D>() is not { } cover
            || vol.GetShaderParameter("shape_noise_far").As<Texture3D>() is not { } noise)
        {
            ObjectLight.Set("i76_cloud_volumetric", false);
            return;
        }
        // textures through the rendering server, as the flat sheet: ObjectLight would put a freed one back later
        RenderingServer.GlobalShaderParameterSet("i76_cloud_cover_map", cover);
        RenderingServer.GlobalShaderParameterSet("i76_cloud_push", noise);
        ObjectLight.Set("i76_cloud_layer", new Vector4(Param(vol, "cloud_floor", 1500f), Param(vol, "cloud_depth", 450f),
            Param(vol, "cover_tile", 5000f), Param(vol, "shear", 200f)));
        ObjectLight.Set("i76_cloud_noise", new Vector4(Param(vol, "warp", 200f), Param(vol, "push_scale", 7200f),
            Param(vol, "stretch", 1.5f), Param(vol, "slant_thin", 0.7f)));
        ObjectLight.Set("i76_cloud_reach", new Vector4(Param(vol, "haze_distance", 13000f), Param(vol, "max_distance", 60000f),
            Param(vol, "planet_radius", 6371000f), 0f));
        _wind = vol.GetShaderParameter("wind").VariantType == Variant.Type.Vector2 ? vol.GetShaderParameter("wind").AsVector2() : new Vector2(-129f, -129f);
        ObjectLight.Set("i76_cloud_volumetric", true);
        CloudShadowMap.Invalidate();
    }

    private static Vector2 _wind;

    /// <summary>
    /// Each frame with the volumetric layer: the wind's drift on the sky's own clock (its cloud_time, the mission's
    /// sim seconds) and the eye in game coordinates, as the sky's game_eye has them. Not held by ObjectLight: the next
    /// frame sets them again.
    /// </summary>
    public static void SetDrift(double cloudTime, System.Numerics.Vector3 gameEye)
    {
        var d = Drift(_wind, cloudTime);
        RenderingServer.GlobalShaderParameterSet("i76_cloud_drift", new Vector4(d.X, d.Y, WindDir(_wind).X, WindDir(_wind).Y));
        RenderingServer.GlobalShaderParameterSet("i76_cloud_eye", new Vector3(gameEye.X, gameEye.Y, gameEye.Z));
    }

    /// <summary>The eye's place in the cloud's own frame (game x, z less the wind's drift), where the cloud-shadow map is laid.</summary>
    public static Vector2 InCloud(System.Numerics.Vector3 gameEye, double cloudTime) => new Vector2(gameEye.X, gameEye.Z) - Drift(_wind, cloudTime);

    /// <summary>How far the wind has carried the layer by <paramref name="cloudTime"/> (game x, z metres): the sky's wind x cloud_time.</summary>
    public static Vector2 Drift(Vector2 wind, double cloudTime) => new((float)(wind.X * cloudTime), (float)(wind.Y * cloudTime));

    /// <summary>The wind's way, as the sky's wind_dir().</summary>
    public static Vector2 WindDir(Vector2 wind) => wind.LengthSquared() > 1e-6f ? wind.Normalized() : new Vector2(-0.70710678f, -0.70710678f);

    /// <summary>I76_CLOUD_SHADOW, or the default: 0 to 1, a value past either end held at it.</summary>
    public static float StrengthFrom(string? env) => Parse(env) is { } v ? Mathf.Clamp(v, 0f, 1f) : DefaultStrength;

    /// <summary>I76_CLOUD_SOFT, or the default: metres, held within <see cref="SoftRange"/>.</summary>
    public static float SoftFrom(string? env) => Parse(env) is { } v ? Mathf.Clamp(v, SoftRange.Min, SoftRange.Max) : DefaultSoft;

    private static float? Parse(string? s) =>
        float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : null;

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

    /// <summary>The volumetric layer's numbers the shade reads (sky_volumetric's uniforms; game frame, metres).</summary>
    public readonly record struct Layer(float Floor, float Depth = 450f, float Tile = 5000f, float Shear = 200f,
        float Stretch = 1.5f, float SlantThin = 0.7f, float Haze = 13000f, float MaxDistance = 60000f, float Planet = 6371000f);

    /// <summary>
    /// Where the layer reads its cover for a point at game x, z <paramref name="xz"/>, <paramref name="hf"/> of the way up,
    /// with the wind's <paramref name="drift"/> and the coarse noise's <paramref name="push"/>: in repeats of the cover.
    /// The sky's cover_at_uv and the shade both place it this way (cloud_layer.gdshaderinc).
    /// </summary>
    public static Vector2 CoverUv(Vector2 xz, float hf, Layer l, Vector2 drift, Vector2 windDir, Vector2 push) =>
        (xz - drift + windDir * (l.Shear * hf) + push) / l.Tile;

    /// <summary>
    /// How much of the shade the layer casts down the sun's way through <paramref name="w"/>, a point of the layer's middle
    /// in the cloud's own frame (game x, z less the wind's drift): 0 in the open to 1 under the thickest cloud. The shader's
    /// i76_cloud_block, which the cloud-shadow map holds a texel of. <paramref name="cover"/> is the cover map read at a
    /// uv and a mip level (the flat sky's density there, 0..1); the coarse noise's push is taken as <paramref name="push"/>.
    /// </summary>
    public static float Block(Vector2 w, Vector3 sun, Layer l, Vector2 windDir, Func<Vector2, float, float> cover, float soft,
        int coverSize = 1024, Vector2 push = default)
    {
        float up = Math.Clamp(sun.Y, 0.02f, 1f);
        float lod = CoverLod(soft, l.Tile, coverSize);
        float od = 0f;
        for (int j = 0; j < 3; j++)
        {
            float hf = (j + 0.5f) / 3f;
            var wj = w + new Vector2(sun.X, sun.Z) * ((hf - 0.5f) * l.Depth / up);
            float c = SmoothStep(0.03f, 0.75f, cover(CoverUv(wj, hf, l, Vector2.Zero, windDir, push), lod));
            od -= MathF.Log(1f - 0.92f * c);
        }
        float tau = od / 3f * MathF.Pow(up, l.SlantThin - 1f);
        return MathF.Min(tau / ThickestDepth, 1f);
    }

    /// <summary>
    /// Where a point's way up the sun meets the layer's middle (game frame, as the shader solves it: the straight way and one
    /// Newton step for the floor's curve), and how far that is from the eye; null where the way never climbs to it.
    /// </summary>
    public static (Vector3 At, float Distance)? Crossing(Vector3 point, Vector3 eye, Vector3 sun, Layer l)
    {
        var p = point - eye;
        float h0 = eye.Y + p.Y - l.Floor - 0.5f * l.Depth + (p.X * p.X + p.Z * p.Z) / (2f * l.Planet);
        float gy = sun.Y + (p.X * sun.X + p.Z * sun.Z) / l.Planet;
        float k = (sun.X * sun.X + sun.Z * sun.Z) / (2f * l.Planet);
        if (h0 >= 0f || gy <= 0f) return null;
        float t = -h0 / gy;
        t -= k * t * t / (gy + 2f * k * t);
        var mid = p + sun * t;
        return (eye + mid, mid.Length());
    }

    /// <summary>
    /// How much of the sun reaches a point (game frame; the eye too) under the volumetric layer: the shaders'
    /// i76_cloud_shade with i76_cloud_layer_shade, as a number a test can hold. The block at the crossing is
    /// <see cref="Block"/> read directly, or, given <paramref name="map"/>, looked up in a cloud-shadow map (null past its
    /// edge). 1 where the way up the sun misses the layer, the sun is low, or the cloud is past the sky's reach;
    /// 1 - strength under the thickest cloud (the shade goes with the optical depth up the sun, so a veil barely registers).
    /// </summary>
    public static float LayerShade(Vector3 point, Vector3 eye, Vector3 sun, Layer l, Vector2 drift, Vector2 windDir,
        Func<Vector2, float, float> cover, float strength, float soft, int coverSize = 1024, Vector2 push = default,
        Func<Vector2, float?>? map = null)
    {
        if (strength <= 0f) return 1f;
        strength *= SmoothStep(0.08f, 0.3f, sun.Y);
        if (strength <= 0f) return 1f;
        if (Crossing(point, eye, sun, l) is not var (at, dist)) return 1f;
        if (dist >= l.MaxDistance) return 1f;
        float x = dist / l.Haze;
        strength *= MathF.Exp(-x * x);
        if (strength < 0.002f) return 1f;
        var w = new Vector2(at.X, at.Z) - drift;
        float? block = map is null ? Block(w, sun, l, windDir, cover, soft, coverSize, push) : map(w);
        return block is { } b ? 1f - strength * b : 1f;
    }

    /// <summary>
    /// A cloud-shadow map's bilinear read at <paramref name="w"/> (the cloud's frame), as the GPU filters it: texel (i, j)
    /// holds <paramref name="texel"/>(i, j), its middle at <see cref="MapTexelAt"/>; null past the map's edge.
    /// </summary>
    public static float? MapSample(Func<int, int, float> texel, int size, Vector2 centre, float width, Vector2 w)
    {
        var uv = (w - centre) / width + new Vector2(0.5f, 0.5f);
        if (uv.X < 0f || uv.Y < 0f || uv.X > 1f || uv.Y > 1f) return null;
        float fx = uv.X * size - 0.5f, fy = uv.Y * size - 0.5f;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float ax = fx - x0, ay = fy - y0;
        float T(int i, int j) => texel(Math.Clamp(i, 0, size - 1), Math.Clamp(j, 0, size - 1));
        return (T(x0, y0) * (1 - ax) + T(x0 + 1, y0) * ax) * (1 - ay) + (T(x0, y0 + 1) * (1 - ax) + T(x0 + 1, y0 + 1) * ax) * ay;
    }

    /// <summary>The middle of a map's texel (i, j) in the cloud's frame: what cloud_shadow_map.gdshader works the block out at.</summary>
    public static Vector2 MapTexelAt(int i, int j, int size, Vector2 centre, float width) =>
        centre + (new Vector2((i + 0.5f) / size, (j + 0.5f) / size) - new Vector2(0.5f, 0.5f)) * width;

    /// <summary>A map's middle for the eye's place in the cloud's frame: snapped to whole texels, so a redrawn map's texels fall where the last one's did.</summary>
    public static Vector2 MapCentre(Vector2 eyeInCloud, int size, float width)
    {
        float texel = width / size;
        return new Vector2(MathF.Round(eyeInCloud.X / texel) * texel, MathF.Round(eyeInCloud.Y / texel) * texel);
    }

    /// <summary>The optical depth of the thickest cloud straight up: the sky lets 8% through it (-ln 0.08).</summary>
    public const float ThickestDepth = 2.5257f;

    /// <summary>The cover's mip level for a softness: a texel of that level spans <paramref name="soft"/> metres.</summary>
    public static float CoverLod(float soft, float tile, int coverSize) => MathF.Log2(MathF.Max(soft / (tile / coverSize), 1f));

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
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
