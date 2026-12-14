namespace I76.Game.Sim;

/// <summary>
/// How the smoke layer (SmokeLayer.cs, smoke_layer.gdshader) adds overlapping puffs: their optical depth adds. Each puff's opacity at a
/// pixel is taken as a depth (<see cref="Tau"/>), the layer sums the depths and the colours weighted by them, and the composite lays
/// <see cref="Opacity"/> of the sum over the scene: what shows through is the product of what each puff lets through, so many thin
/// puffs build toward opaque and a dense column at its source is all but black, with no cap. The colour is the depth-weighted mix of the
/// puffs' (white gun smoke in black soot greys it in proportion), darkened as the depth builds (<see cref="Shade"/>: inside thick smoke
/// little light gets through); being a sum it needs no order, so no sorting seam shows. Smoke within a few metres of the eye
/// (<see cref="NearShare"/>: the driver's own smoke and the guns' at the hood, a car passed through its trail) adds no more than
/// <see cref="NearCap"/> of depth however much there is (<see cref="Effective"/>), so it never blinds the view. The puffs' own shapes,
/// lives and fades are unchanged: a lone puff is drawn as before. The modern look's only; the 1997 look draws the original's sprites.
/// No engine: the tests check the rule and that the shaders carry its numbers.
/// </summary>
public static class SmokeSum
{
    /// <summary>The most opaque one puff's pixel is taken as (its depth is finite).</summary>
    public const float MaxPuffAlpha = 0.995f;

    /// <summary>A puff pixel's optical depth from its opacity.</summary>
    public static float Tau(float alpha) => -MathF.Log(1f - Math.Clamp(alpha, 0f, MaxPuffAlpha));

    /// <summary>The opacity of a summed depth.</summary>
    public static float Opacity(float tau) => 1f - MathF.Exp(-MathF.Max(tau, 0f));

    /// <summary>Metres from the eye: nearer than <see cref="NearFrom"/> a puff's depth counts wholly as near smoke, from there to <see cref="NearTo"/> less and less.</summary>
    public const float NearFrom = 3f, NearTo = 8f;

    /// <summary>The share of a puff's depth at <paramref name="dist"/> m from the eye that is near smoke.</summary>
    public static float NearShare(float dist)
    {
        float t = Math.Clamp((dist - NearFrom) / (NearTo - NearFrom), 0f, 1f);
        return 1f - t * t * (3f - 2f * t);
    }

    /// <summary>The most depth smoke by the eye adds (0.7: half the view through it).</summary>
    public const float NearCap = 0.7f;

    /// <summary>The depth drawn of a pixel's summed depth <paramref name="tau"/>, of which <paramref name="near"/> is near smoke: that part eased to at most <see cref="NearCap"/>.</summary>
    public static float Effective(float tau, float near)
    {
        near = Math.Clamp(near, 0f, MathF.Max(tau, 0f));
        return tau - near + NearCap * (1f - MathF.Exp(-near / NearCap));
    }

    /// <summary>Thick smoke's darkening: the colour times this at depth <paramref name="tau"/> (1 up to one puff's depth of <see cref="ShadeFrom"/>, so a lone puff is drawn as before; 0.6 at a depth of 5).</summary>
    public static float Shade(float tau)
    {
        float k = ShadeK * MathF.Max(tau - ShadeFrom, 0f);
        float inside = k < 1e-4f ? 1f : (1f - MathF.Exp(-k)) / k;
        return 1f - ShadeW + ShadeW * inside;
    }
    public const float ShadeK = 0.5f, ShadeW = 0.7f, ShadeFrom = 1f;

    /// <summary>
    /// A pixel's colour and opacity from its puffs (each its colour and opacity there), as the layer adds them and the composite lays them
    /// down, all far from the eye.
    /// </summary>
    public static (System.Numerics.Vector3 Colour, float Opacity) Composite(ReadOnlySpan<(System.Numerics.Vector3 Colour, float Alpha)> puffs)
    {
        var sum = System.Numerics.Vector3.Zero;
        float tau = 0f;
        foreach (var (c, a) in puffs) { float t = Tau(a); sum += c * t; tau += t; }
        if (tau <= 0f) return (System.Numerics.Vector3.Zero, 0f);
        return (sum / tau * Shade(tau), Opacity(tau));
    }

    /// <summary>The distance target holds each puff's distance times its depth at this scale (half floats: a deep haze far off stays in range).</summary>
    public const float DistScale = 1f / 64f;
}
