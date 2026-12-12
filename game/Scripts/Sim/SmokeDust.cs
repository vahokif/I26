using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// The dust a rocket's or shell's burst raises off the ground (the modern look's rebuilt smoke; [port] smoke_dust_rocket), and
/// the ground's colour for it and the impacts: nearly the ground's own colour, a little lighter (dust is the
/// ground's fines, dry). The ground's colour is the mission's ground texture's mean; on a paved surface (by its grip, as the skid
/// marks tell asphalt from dirt) a grey. The cloud lingers for a minute or two, by the blast's size. Rendering only.
/// </summary>
public static class SmokeDust
{
    /// <summary>A desert's ground when the mission's texture cannot be read.</summary>
    public static readonly V3 Fallback = new(0.5f, 0.32f, 0.2f);
    /// <summary>A paved surface's dust.</summary>
    public static readonly V3 Paved = new(0.36f, 0.36f, 0.37f);
    /// <summary>Dust is this much lighter than the ground it came off.</summary>
    public const float Lighter = 1.2f;
    /// <summary>A surface's grip from which it is paved (asphalt about 2.3) and under which it is open ground (The Crater's is 1.9; loose dirt about 1.5).</summary>
    public const float DirtGrip = 2.05f, PavedGrip = 2.25f;
    /// <summary>A burst within this of the ground's height is on the ground.</summary>
    public const float GroundReach = 2f;

    public static bool OnGround(float y, float groundHeight) => y - groundHeight < GroundReach;

    /// <summary>The mean colour of a texture's pixels (RGBA bytes), as 0..1; <see cref="Fallback"/> for none.</summary>
    public static V3 Mean(ReadOnlySpan<byte> rgba)
    {
        long r = 0, g = 0, b = 0, n = 0;
        for (int i = 0; i + 3 < rgba.Length; i += 4) { r += rgba[i]; g += rgba[i + 1]; b += rgba[i + 2]; n++; }
        return n == 0 ? Fallback : new V3(r / (255f * n), g / (255f * n), b / (255f * n));
    }

    /// <summary>The ground's colour under a point: the mission's <paramref name="ground"/> on dirt, <see cref="Paved"/> on a surface of a paved one's <paramref name="grip"/>.</summary>
    public static V3 GroundColour(V3 ground, float grip)
    {
        float t = Math.Clamp((grip - DirtGrip) / (PavedGrip - DirtGrip), 0f, 1f);
        return V3.Lerp(ground, Paved, t * t * (3f - 2f * t));
    }

    /// <summary>
    /// A colour as the smoke model takes one: its hue as a tint (its largest part 1) and the albedo whose thick-smoke brightness
    /// ((1 - r) / (1 + r), r = sqrt(1 - albedo)) is the colour's own brightness over <paramref name="light"/> (the light the model
    /// puts on smoke by day, about 1.25).
    /// </summary>
    public static (float Albedo, V3 Tint) Look(V3 colour, float light = 1.25f)
    {
        float top = MathF.Max(MathF.Max(colour.X, colour.Y), MathF.Max(colour.Z, 1e-3f));
        float v = Math.Clamp(top / light, 0.02f, 0.92f), r = (1f - v) / (1f + v);
        return (1f - r * r, colour / top);
    }

    /// <summary>The dust's colour for a ground colour: <see cref="Lighter"/>, no part over 1.</summary>
    public static V3 DustColour(V3 ground) => V3.Min(ground * Lighter, V3.One);

    /// <summary>The parcels a burst on the ground leaves.</summary>
    public const int RocketParcels = 6;

    /// <summary>
    /// A rocket's or shell's burst on the ground, for a blast of <paramref name="size"/>: <see cref="RocketParcels"/> parcels of the
    /// ground's dust, 2.5 m2 x size squared in all (a rocket's blast, size about 3, some 22 m2: as much as a second of a burning
    /// wreck), thrown up 3 to 4 m, lingering 0.35 of the smoke's life.
    /// </summary>
    public static SmokeSource Rocket(V3 ground, float size, float amount)
    {
        var (albedo, tint) = Look(DustColour(ground));
        return new(2.5f * size * size * amount / RocketParcels, 0.25f * size, 0.5f * size, 3.5f, 3f, albedo, albedo, 0f, tint, tint, 3f, 4f, Life: 0.35f);
    }
}
