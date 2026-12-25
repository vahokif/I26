namespace I76.Game.Sim;

/// <summary>
/// The side-view mirrors' shares of the one mirror render (docs/deviations.md, Side-view mirrors). The pass is drawn once, wider
/// than the rear-view mirror's 45 degrees (the original's), and each glass shows a band of its columns. The bands follow the
/// projection, not a linear split of the picture: a perspective picture's column is tan of its angle, so the rear mirror's 45 of a
/// 90-degree render is the middle tan(22.5°)/tan(45°) = 41.4 % of the width, not half (42 of 90 would be tan(21°)/tan(45°),
/// 38.4 %). Columns are the mirror's own, the picture flipped left-right (0 at the driver's left), so the left mirror's band lies
/// to the left of the rear's and the three glasses read as one view behind.
/// </summary>
public static class MirrorBands
{
    /// <summary>
    /// Glass and Quads: whether the door mirrors' painted glass (MirrorGlass: the Piranha's two, the CC cars' left one) shows the view
    /// and whether a car without any gets the two added glasses. Off: neither (the original's); On: the glass where the car has it, the
    /// added glasses where it has none; Auto (the default): the glass where the car has it, nothing added.
    /// </summary>
    public static (bool Glass, bool Quads) Shown(SideMirrorMode mode, bool hasGlass) => mode switch
    {
        SideMirrorMode.Off => (false, false),
        SideMirrorMode.On => (hasGlass, !hasGlass),
        _ => (hasGlass, false),
    };

    /// <summary>Whether a side's mirror shows the view in a mode: Left the driver's (left) one alone, the right one left as the art paints it.</summary>
    public static bool SideShown(SideMirrorMode mode, bool left) => mode switch
    {
        SideMirrorMode.Off => false,
        SideMirrorMode.Left => left,
        _ => true,
    };

    /// <summary>The render's width across by default, degrees: the rear mirror's 45 and about 22 a side, a real car's.</summary>
    public const float DefaultFov = 90f;
    /// <summary>Where a side mirror sits by default: degrees from straight ahead, and the margin kept to the window's edge.</summary>
    public const float DefaultYaw = 45f, EdgeMargin = 10f, MinYaw = 15f;
    /// <summary>How far below the rear mirror's row the side mirrors hang by default, in the rear mirror's heights: clear of it on a wide window.</summary>
    public const float DefaultDrop = 1.25f;
    /// <summary>How far into the rear mirror's view a side mirror reaches by default, degrees: a real side mirror shows the rear's edge again.</summary>
    public const float DefaultOverlap = 6f, MaxOverlap = 20f;

    /// <summary>The render's field across for a wanted one: within the original's set-up's 45..135, and never under the rear mirror's own 45.</summary>
    public static float Fov(float wanted) => MathF.Max(MirrorCameraSettings.ClampFov(wanted), MirrorCameraSettings.FovDegrees);

    /// <summary>A mirror's share of the render's columns for its angle: tan of its half angle over tan of the render's.</summary>
    public static float Share(float fov, float degrees) => MathF.Tan(Rad(degrees / 2)) / MathF.Tan(Rad(Fov(fov) / 2));

    /// <summary>The rear mirror's share of the width: its own 45 degrees' columns.</summary>
    public static float RearShare(float fov) => Share(fov, MirrorCameraSettings.FovDegrees);

    /// <summary>
    /// The render's width in pixels that keeps the rear mirror's own pixels per degree (<paramref name="rearWidth"/> across 45 degrees),
    /// to a multiple of 8: the rear band stays as many pixels wide whatever the whole is, and its height stays the picture's.
    /// </summary>
    public static int Width(float fov, int rearWidth) => (int)MathF.Round(rearWidth / RearShare(fov) / 8f) * 8;

    /// <summary>The rear mirror's band of columns: the middle RearShare.</summary>
    public static (float From, float To) Rear(float fov)
    {
        float r = RearShare(fov) / 2;
        return (0.5f - r, 0.5f + r);
    }

    /// <summary>
    /// A side mirror's band: from <paramref name="overlap"/> degrees inside the rear band's edge (what the rear mirror shows there
    /// again, as a real side mirror does) outward by <paramref name="share"/> (0.1 to 1) of the columns left on that side (1: to the
    /// render's edge), the left mirror's to the left of the rear's.
    /// </summary>
    public static (float From, float To) Side(float fov, float share, float overlap, bool left)
    {
        var (from, to) = Rear(fov);
        float inner = Share(fov, MirrorCameraSettings.FovDegrees - 2 * Math.Clamp(overlap, 0f, MaxOverlap)) / 2;   // the half-share of the rear's view less the overlap each side
        float s = Math.Clamp(share, 0.1f, 1f) * from;   // what is left on a side is the rear band's own margin
        return left ? (from - s, 0.5f - inner) : (0.5f + inner, to + s);
    }

    /// <summary>
    /// A door mirror's glass band: from <paramref name="overlap"/> degrees inside the rear band's edge outward, as many columns as the
    /// glass is wide for the picture's height (<paramref name="aspect"/> its width over its height as the driver sees it,
    /// <paramref name="renderAspect"/> the render's), so the view is not stretched in the glass; within the render.
    /// </summary>
    public static (float From, float To) Glass(float fov, float overlap, float aspect, float renderAspect, bool left)
    {
        float inner = Share(fov, MirrorCameraSettings.FovDegrees - 2 * Math.Clamp(overlap, 0f, MaxOverlap)) / 2;
        float w = Math.Clamp(aspect / MathF.Max(renderAspect, 1e-3f), 0.01f, 0.5f - inner);
        return left ? (0.5f - inner - w, 0.5f - inner) : (0.5f + inner, 0.5f + inner + w);
    }

    /// <summary>The angles off the render's axis a band's edges see, radians (the cylindrical remap draws a glass's columns evenly in angle): a column's angle is atan of its offset from the middle times tan of the half field.</summary>
    public static (float From, float To) Angles((float From, float To) band, float fov)
    {
        float t = MathF.Tan(Rad(Fov(fov) / 2));
        return (MathF.Atan((band.From * 2 - 1) * t), MathF.Atan((band.To * 2 - 1) * t));
    }

    /// <summary>Where a side mirror sits: the wanted yaw from straight ahead, kept inside the window's view (the half field across less the margin), degrees.</summary>
    public static float Yaw(float wanted, float halfFovAcross) => MathF.Min(wanted, MathF.Max(halfFovAcross - EdgeMargin, MinYaw));

    /// <summary>The window's half field across, degrees, for a camera that keeps its height: atan of tan(half the vertical field) times the aspect.</summary>
    public static float HalfFovAcross(float verticalFov, float aspect) => Deg(MathF.Atan(MathF.Tan(Rad(verticalFov / 2)) * aspect));

    private static float Rad(float d) => d * MathF.PI / 180f;
    private static float Deg(float r) => r * 180f / MathF.PI;
}

/// <summary>[port] side_mirrors: off (the default, the original's), left (the driver's side alone), both (where the car has door mirrors) and on, set by hand (both, and two glasses added to a car without): MirrorBands.Shown, SideShown.</summary>
public enum SideMirrorMode { Off, On, Auto, Left }

/// <summary>
/// Graphic Detail's Side Mirrors row ([port] side_mirrors, the modern look's): Off (the default, unwritten: the cockpit as the
/// original draws it, the door mirrors' glass painted), Left (the driver's door mirror shows the view behind) and Both. The file's
/// words are off, left, both and on (set by hand: both, and two glasses added to a car without door mirrors).
/// </summary>
public static class SideMirrorRow
{
    public const string Label = "Side Mirrors";
    public static readonly string[] Names = ["Off", "Left", "Both"];
    private static readonly SideMirrorMode[] Modes = [SideMirrorMode.Off, SideMirrorMode.Left, SideMirrorMode.Auto];

    /// <summary>The key's word read: left, both (auto too), on; anything else (off, absent, a misspelling) off.</summary>
    public static SideMirrorMode Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "on" => SideMirrorMode.On,
        "left" => SideMirrorMode.Left,
        "both" or "auto" => SideMirrorMode.Auto,
        _ => SideMirrorMode.Off,
    };

    /// <summary>The key's word written; null for off, the default, which is not written.</summary>
    public static string? Word(SideMirrorMode m) => m switch
    {
        SideMirrorMode.On => "on",
        SideMirrorMode.Auto => "both",
        SideMirrorMode.Left => "left",
        _ => null,
    };

    /// <summary>The value shown: an on set by hand shows as Both and is kept until the row is changed.</summary>
    public static int Index(I76.Game.Shell.ShellSettings s) => s.SideMirrors switch { SideMirrorMode.Off => 0, SideMirrorMode.Left => 1, _ => 2 };
    public static void Put(I76.Game.Shell.ShellSettings s, int v) { if (Index(s) != v) s.SideMirrors = Modes[System.Math.Clamp(v, 0, 2)]; }
    public static void Step(I76.Game.Shell.ShellSettings s) => Put(s, (Index(s) + 1) % Names.Length);
}

/// <summary>
/// mirror_rate (MirrorTuning), Graphic Detail's Mirror Rate row (the modern look's mirrors, the rear one and the side mirrors' own cameras):
/// Alternate (the default, unwritten), the rear mirror every second frame as the original draws it and the side mirrors in turn on
/// those frames (each every fourth, a side alone in view every second); Half, every mirror every second frame (both sides on the same
/// frame); Full, every mirror every frame; Smooth 1/2, 1/3, 1/4, every mirror every second, third or fourth frame in turn, the
/// frames between re-projected (MirrorWarp). The 1997 look keeps the original's every second frame.
/// </summary>
public enum MirrorRate { Alternate, Half, Full, Smooth2, Smooth3, Smooth4 }

public static class MirrorRateRow
{
    public static readonly string[] Names = ["Alternate*", "Half", "Full*", "Smooth 1/2*", "Smooth 1/3*", "Smooth 1/4*"];

    public static MirrorRate Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "half" => MirrorRate.Half,
        "full" => MirrorRate.Full,
        "smooth2" => MirrorRate.Smooth2,
        "smooth3" => MirrorRate.Smooth3,
        "smooth4" => MirrorRate.Smooth4,
        _ => MirrorRate.Alternate,
    };

    /// <summary>The key's word; null for alternate, the default, which is not written.</summary>
    public static string? Word(MirrorRate r) => r switch { MirrorRate.Half => "half", MirrorRate.Full => "full", MirrorRate.Smooth2 => "smooth2", MirrorRate.Smooth3 => "smooth3", MirrorRate.Smooth4 => "smooth4", _ => null };

    /// <summary>
    /// Whether a mirror is drawn this frame: <paramref name="tick"/> the original's every second frame; a side mirror under Alternate
    /// on its turn, or on every tick when the other side is not drawn (<paramref name="otherSeen"/> false); every frame under Full.
    /// </summary>
    public static bool Draws(MirrorRate rate, bool tick, bool side = false, bool turn = true, bool otherSeen = true) => rate switch
    {
        MirrorRate.Full => true,
        MirrorRate.Half => tick,
        _ => tick && (!side || turn || !otherSeen),
    };
}

/// <summary>
/// Whether a mirror's glass is in the driver's view this frame (the modern look draws a mirror's picture only then: a glass out of
/// view, or hidden with the interior, gets no render). The test is the frustum's four sides, each through the eye: the glass is out
/// of view when its box's corners all lie outside one of them, or all behind the eye. A box across a side's corner can pass when the
/// glass is just out of view (a render too many, never one too few). Camera axes: x right, y up, the view down -z.
/// </summary>
public static class MirrorCull
{
    /// <summary>
    /// The view's half fields as tangents widened by <paramref name="marginDegrees"/> each side, from the camera's field
    /// (<paramref name="fovDegrees"/>, vertical when <paramref name="keepHeight"/>, else across) and the window's width over height.
    /// </summary>
    public static (float X, float Y) HalfTangents(float fovDegrees, bool keepHeight, float aspect, float marginDegrees)
    {
        float t = MathF.Tan(fovDegrees * MathF.PI / 360f);
        float tx = keepHeight ? t * aspect : t, ty = keepHeight ? t : t / MathF.Max(aspect, 1e-3f);
        float m = marginDegrees * MathF.PI / 180f;
        static float Widen(float tan, float by) => MathF.Tan(MathF.Min(MathF.Atan(tan) + by, 1.55f));
        return (Widen(tx, m), Widen(ty, m));
    }

    /// <summary>Whether any of a box's <paramref name="corners"/> (in the camera's frame) may be in a view of half tangents <paramref name="tanX"/>, <paramref name="tanY"/>.</summary>
    public static bool InView(ReadOnlySpan<System.Numerics.Vector3> corners, float tanX, float tanY)
    {
        if (corners.Length == 0) return false;
        bool right = true, left = true, top = true, bottom = true, behind = true;
        foreach (var p in corners)
        {
            float d = -p.Z;   // distance ahead
            if (p.X <= tanX * d) right = false;
            if (p.X >= -tanX * d) left = false;
            if (p.Y <= tanY * d) top = false;
            if (p.Y >= -tanY * d) bottom = false;
            if (d > 0) behind = false;
        }
        return !(right || left || top || bottom || behind);
    }

    /// <summary>The box's corners' angles off the view's axis, degrees (x right, y up; a corner behind the eye past 90 across): where a glass lies against the view's half fields, for the cull log.</summary>
    public static (float X0, float X1, float Y0, float Y1)? Angles(ReadOnlySpan<System.Numerics.Vector3> corners)
    {
        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
        bool any = false;
        foreach (var p in corners)
        {
            float d = -p.Z;
            float ax = MathF.Atan2(p.X, d) * 180f / MathF.PI, ay = MathF.Atan2(p.Y, MathF.Sqrt(d * d + p.X * p.X)) * 180f / MathF.PI;
            x0 = MathF.Min(x0, ax); x1 = MathF.Max(x1, ax); y0 = MathF.Min(y0, ay); y1 = MathF.Max(y1, ay);
            any = true;
        }
        return any ? (x0, x1, y0, y1) : null;
    }
}

/// <summary>side_mirror_render (MirrorTuning): shared, each side mirror a band of the rear mirror's one render; own (the default), a camera of its own at the door mirror looking back along the car's side (MirrorBands.OwnCamera).</summary>
public enum SideMirrorRender { Shared, Own }

/// <summary>
/// The side mirrors' own cameras (side_mirror_render=own, the default): one at each door mirror's
/// height and length, OutboardMetres outboard of the glass (the nearer the eye is to the flank's line, the more of the flank lies
/// inside the picture's inner edge: at 20 cm and more none of it does), looking back along the car's side turned YawDegrees outward and PitchDegrees down (negative: up), FovDegrees
/// across a 512x256 picture, the two drawn in turn on the rear mirror's ticks (each every fourth frame): the picture's inner edge looks FovDegrees / 2 - YawDegrees
/// inboard of straight back (InboardDegrees), so the car's flank is a sliver at that edge and the rest is the adjoining lane well
/// back, as a real door mirror shows; the flank is the car's own body, drawn for these cameras alone (CarNode.OwnBodyLayer).
/// I76_OWN_MIRROR=fov,yaw,outboard,pitch sets the four for a review sheet (docs/dev-hooks.md).
/// </summary>
public static class OwnCamera
{
    /// <summary>PitchDegrees: level (3 down until a playtest asked for the side mirrors about 5 degrees up; 5 up left the CC cars' and the Piranha's left glass mostly sky, the road a strip in a corner, so 3).</summary>
    public const float FovDegrees = 40f, OutboardMetres = 0.05f, YawDegrees = 15f, PitchDegrees = 0f;
    public const int Width = 512, Height = 256;
    /// <summary>How far inboard of straight back the picture's inner edge looks: where the flank shows.</summary>
    public const float InboardDegrees = FovDegrees / 2 - YawDegrees;

    /// <summary>The camera's forward in the car's frame (x right, y up, z back as the engine's frame has it): back, turned outward and down.</summary>
    public static System.Numerics.Vector3 Forward(bool left, float yawDegrees = YawDegrees, float pitchDegrees = PitchDegrees)
    {
        float d = (left ? -yawDegrees : yawDegrees) * MathF.PI / 180f, p = pitchDegrees * MathF.PI / 180f;
        return new(MathF.Sin(d) * MathF.Cos(p), -MathF.Sin(p), MathF.Cos(d) * MathF.Cos(p));
    }

    /// <summary>The camera's forward in the car's frame for a yaw outward and a pitch down (Forward), as a Godot vector (the car's back is +Z).</summary>
    public static Godot.Vector3 ForwardGodot(bool left, float yawDegrees, float pitchDegrees)
    {
        var f = Forward(left, yawDegrees, pitchDegrees);
        return new Godot.Vector3(f.X, f.Y, f.Z);
    }

    /// <summary>fov, yaw, outboard, pitch: the constants, or I76_OWN_MIRROR's four where it gives them (a review sheet's variants).</summary>
    public static (float Fov, float Yaw, float Outboard, float Pitch) Aim(string? hook)
    {
        var a = (Fov: FovDegrees, Yaw: YawDegrees, Outboard: OutboardMetres, Pitch: PitchDegrees);
        if (hook?.Split(',') is not { Length: 4 } s) return a;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var n = System.Globalization.NumberStyles.Float;
        return float.TryParse(s[0], n, c, out float f) && float.TryParse(s[1], n, c, out float y) && float.TryParse(s[2], n, c, out float o) && float.TryParse(s[3], n, c, out float p)
            ? (Math.Clamp(f, 10f, 90f), Math.Clamp(y, 0f, 45f), Math.Clamp(o, 0f, 1f), Math.Clamp(p, -20f, 20f)) : a;
    }
}

/// <summary>
/// Each side mirror's aim from the driver's eye, as a real door mirror is set (side_mirror_render=own, the modern look). The picture
/// looks back along the car's side with the car's own flank filling FlankShare of its width at the inner edge (the flank's line is the
/// body's widest side seen from the camera, back to its rear end), PitchDegrees down; the door mirror's glass is then turned, with its
/// housing and about its own middle, to the plane that reflects the eye's ray at the glass's middle into that direction (its normal
/// halves the angle between the eye's ray and the picture's axis). The original's art sets the Piranha's glasses square to the car,
/// turned 4 degrees outward and tilted 14.5 down: from the driver's seat the right one is seen 79 degrees off its face, a sliver, and
/// would reflect the view 85 degrees to the side; turned to the plane, the Piranha's left glass turns 29 degrees (seen 34 off its face
/// instead of 60) and its right 36 (45 instead of 79: it is twice as far away and more to the side), the CC cars' left 16 (32 instead
/// of 48). Game axes throughout: x right, y up, z forward.
/// </summary>
public static class MirrorAim
{
    /// <summary>
    /// How far inboard of the flank's line the picture's inner edge looks, as a share of its width: 0.105 (an eighth until a playtest
    /// asked for half as much of the car in the glass: at an eighth and 3 degrees down the Piranha's flank filled 4.6 % of its left
    /// glass and 5.1 % of its right, in their lower inner corner; 0.8 degrees further out and level, 2.1 and 2.4 %).
    /// </summary>
    public const float FlankShare = 0.105f;

    /// <summary>
    /// The picture's yaw outward from straight back for a camera at <paramref name="cam"/> beside a body <paramref name="halfWidth"/>
    /// to a side that ends at <paramref name="rearZ"/>: the inner edge FlankShare of the field inboard of the flank's line;
    /// <paramref name="inward"/> degrees more inboard on top.
    /// </summary>
    public static float YawDegrees(bool left, System.Numerics.Vector3 cam, float halfWidth, float rearZ, float fov, float inward = 0)
    {
        float s = left ? -1 : 1;
        float flank = MathF.Atan2(s * cam.X - halfWidth, MathF.Max(cam.Z - rearZ, 0.5f)) * 180f / MathF.PI;   // the flank's line, inboard of straight back
        return Math.Clamp(fov / 2 - (flank + FlankShare * fov) - inward, 0f, 45f);
    }

    /// <summary>The picture's axis: back, turned yaw outward and pitch down.</summary>
    public static System.Numerics.Vector3 Axis(bool left, float yawDegrees, float pitchDegrees)
    {
        var f = OwnCamera.Forward(left, yawDegrees, pitchDegrees);
        return new(f.X, f.Y, -f.Z);
    }

    /// <summary>The normal of the plane at <paramref name="centre"/> that reflects the eye's ray into <paramref name="axis"/> (facing away from the eye).</summary>
    public static System.Numerics.Vector3 Normal(System.Numerics.Vector3 eye, System.Numerics.Vector3 centre, System.Numerics.Vector3 axis) =>
        System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Normalize(centre - eye) - axis);

    /// <summary>What a plane of normal <paramref name="normal"/> at <paramref name="centre"/> reflects the eye's ray into.</summary>
    public static System.Numerics.Vector3 Reflect(System.Numerics.Vector3 eye, System.Numerics.Vector3 centre, System.Numerics.Vector3 normal)
    {
        var d = System.Numerics.Vector3.Normalize(centre - eye);
        return d - 2 * System.Numerics.Vector3.Dot(d, normal) * normal;
    }

    /// <summary>
    /// The turn of a door mirror's head about <paramref name="pivot"/> that brings its glass (middle <paramref name="centre"/>, normal
    /// <paramref name="artNormal"/> either way) to the plane reflecting the eye's ray into <paramref name="axis"/>: the shortest
    /// rotation between the two normals, solved twice so the plane is the one at the turned glass's middle.
    /// </summary>
    public static System.Numerics.Quaternion Turn(System.Numerics.Vector3 eye, System.Numerics.Vector3 centre, System.Numerics.Vector3 artNormal,
        System.Numerics.Vector3 pivot, System.Numerics.Vector3 axis)
    {
        var q = System.Numerics.Quaternion.Identity;
        for (int i = 0; i < 2; i++)
        {
            var at = pivot + System.Numerics.Vector3.Transform(centre - pivot, q);
            var want = Normal(eye, at, axis);
            var art = System.Numerics.Vector3.Dot(artNormal, want) < 0 ? -artNormal : artNormal;
            q = Between(System.Numerics.Vector3.Normalize(art), want);
        }
        return q;
    }

    /// <summary>
    /// side_mirror_head (MirrorTuning): "turned" turns each door mirror's head to face the driver; anything else,
    /// or none, leaves the heads where the original's art places them, as the 1997 look draws them, so the housing sits and reads the
    /// same in both looks and only the glass's picture differs (its aim, by this rule, is the same either way).
    /// </summary>
    public static bool HeadTurned(string? word) => string.Equals(word?.Trim(), "turned", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// side_mirror_tilt_right (MirrorTuning) / side_mirror_tilt_left: with the heads where the art places them, each door mirror's face turned
    /// that many degrees toward the driver (Tilt): the proud face (DoorFace) about its middle, standing out of the housing; the inset
    /// glass (side_mirror_face=inset) alone inside its housing, as an adjustable glass pivots in its shell. The Piranha's right glass is
    /// seen 79 degrees off its face from the seat, a sliver: DefaultTiltRight turns it toward the driver (30, the paint-over's look with
    /// the proud face; 15 for the inset glass, whose rounded outline the housing's edge cuts from 20); the left glasses (60 and 48
    /// degrees off) stay as the art sets them by default.
    /// </summary>
    public const int DefaultTiltRight = 30, DefaultTiltLeft = 0, MaxTilt = 45;

    /// <summary>The glass's tilt in degrees for a setting: none with the head turned (the whole head faces the driver then), else the setting within 0..MaxTilt.</summary>
    public static int GlassTilt(bool headTurned, int setting) => headTurned ? 0 : Math.Clamp(setting, 0, MaxTilt);

    /// <summary>I76_MIRROR_TILT=L,R: each glass's tilt in degrees in place of the settings (a review sheet), within 0..MaxTilt; null unset or unreadable.</summary>
    public static (int L, int R)? TiltOverride(string? hook)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return hook?.Split(',') is { Length: 2 } s && float.TryParse(s[0], System.Globalization.NumberStyles.Float, c, out float l) && float.TryParse(s[1], System.Globalization.NumberStyles.Float, c, out float r)
            ? ((int)Math.Clamp(MathF.Round(l), 0, MaxTilt), (int)Math.Clamp(MathF.Round(r), 0, MaxTilt)) : null;
    }

    /// <summary>The angle of a rotation, degrees (0 to 180).</summary>
    public static float AngleDegrees(System.Numerics.Quaternion q)
    {
        float w = Math.Clamp(MathF.Abs(System.Numerics.Quaternion.Normalize(q).W), 0f, 1f);
        return 2f * MathF.Acos(w) * 180f / MathF.PI;
    }

    /// <summary>
    /// The glass's tilt: <paramref name="degrees"/> about the axis of <paramref name="full"/> (Turn's, which would face the whole head
    /// to the driver), at most that turn's own angle; none for 0 or less.
    /// </summary>
    public static System.Numerics.Quaternion Tilt(System.Numerics.Quaternion full, float degrees)
    {
        full = System.Numerics.Quaternion.Normalize(full);
        if (full.W < 0) full = -full;
        float angle = AngleDegrees(full);
        if (degrees <= 0 || angle < 1e-3f) return System.Numerics.Quaternion.Identity;
        var axis = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(full.X, full.Y, full.Z));
        return System.Numerics.Quaternion.CreateFromAxisAngle(axis, MathF.Min(degrees, angle) * MathF.PI / 180f);
    }

    /// <summary>
    /// What the tilted glass turns about: the corner of the pane that the tilt about its middle would bring nearest the eye (toward it
    /// most along the eye's ray), so turned about that corner the rest of the glass swings back into its housing, never out of it.
    /// Seen from the seat that corner is the glass's outer end, the end of the housing (the Piranha's right: its outboard foot), and
    /// the glass widens from it over the housing's side, inside the housing's outline.
    /// </summary>
    public static System.Numerics.Vector3 TiltPivot(IReadOnlyList<System.Numerics.Vector3> corners, System.Numerics.Quaternion tilt, System.Numerics.Vector3 eye)
    {
        var mid = corners.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b) / Math.Max(1, corners.Count);
        var toEye = System.Numerics.Vector3.Normalize(eye - mid);
        return corners.MaxBy(p => System.Numerics.Vector3.Dot(System.Numerics.Vector3.Transform(p - mid, tilt) - (p - mid), toEye));
    }

    /// <summary>The pane's faces turned by <paramref name="tilt"/> about <paramref name="pivot"/>.</summary>
    public static List<System.Numerics.Vector3[]> Tilted(IEnumerable<System.Numerics.Vector3[]> faces, System.Numerics.Quaternion tilt, System.Numerics.Vector3 pivot) =>
        [.. faces.Select(f => f.Select(p => pivot + System.Numerics.Vector3.Transform(p - pivot, tilt)).ToArray())];

    /// <summary>How many degrees off its face a glass of normal <paramref name="normal"/> at <paramref name="centre"/> is seen from <paramref name="eye"/>.</summary>
    public static float OffFace(System.Numerics.Vector3 eye, System.Numerics.Vector3 centre, System.Numerics.Vector3 normal) =>
        MathF.Acos(Math.Clamp(MathF.Abs(System.Numerics.Vector3.Dot(System.Numerics.Vector3.Normalize(centre - eye), System.Numerics.Vector3.Normalize(normal))), 0f, 1f)) * 180f / MathF.PI;

    /// <summary>The shortest rotation taking unit <paramref name="a"/> to unit <paramref name="b"/>.</summary>
    public static System.Numerics.Quaternion Between(System.Numerics.Vector3 a, System.Numerics.Vector3 b)
    {
        var c = System.Numerics.Vector3.Cross(a, b);
        float w = 1 + System.Numerics.Vector3.Dot(a, b);
        return w < 1e-6f ? System.Numerics.Quaternion.Identity : System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion(c.X, c.Y, c.Z, w));
    }

    /// <summary>A rotation in game axes as the same rotation in Godot's (z mirrored): the axis's x and y components change sign.</summary>
    public static Godot.Quaternion ToGodot(System.Numerics.Quaternion q) => new(-q.X, -q.Y, q.Z, q.W);

    /// <summary>
    /// I76_MIRROR_AIM: "art" leaves the glasses as the original's art sets them and the pictures at the fixed OwnCamera.YawDegrees (the
    /// aim before this rule, for a review sheet); "L,R" turns each glass that many degrees further to the driver (its picture twice
    /// that further inboard). Unset: the rule, nothing further.
    /// </summary>
    public static (bool Art, float InwardL, float InwardR) Hook(string? hook)
    {
        if (hook == "art") return (true, 0, 0);
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return hook?.Split(',') is { Length: 2 } s && float.TryParse(s[0], System.Globalization.NumberStyles.Float, c, out float l) && float.TryParse(s[1], System.Globalization.NumberStyles.Float, c, out float r)
            ? (false, Math.Clamp(l, -15f, 15f), Math.Clamp(r, -15f, 15f)) : (false, 0, 0);
    }
}

