using I76.Game.Sim;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Tests;

/// <summary>
/// The smoke layer adds overlapping puffs' optical depths (SmokeSum): what shows through is the product of what each puff lets through,
/// so many thin puffs build toward opaque with no cap; the colour is the depth-weighted mix, darker as the depth builds; the order does
/// not matter; the smoke by the eye adds at most the near cap. The shaders carry the same numbers.
/// </summary>
public class SmokeSumTests
{
    private static readonly V3 White = new(0.62f, 0.64f, 0.66f), Black = new(0.03f, 0.03f, 0.03f);

    [Fact]
    public void ALonePuffIsDrawnAsBefore()
    {
        foreach (float a in new[] { 0.05f, 0.3f, 0.6f })
        {
            var (c, o) = SmokeSum.Composite([(White, a)]);
            Assert.Equal(a, o, 4);
            Assert.Equal(White.X, c.X, 4);   // one puff's depth is under the darkening's start
        }
    }

    [Fact]
    public void WhatShowsThroughMultiplies()
    {
        var (_, o) = SmokeSum.Composite([(White, 0.4f), (Black, 0.5f)]);
        Assert.Equal(1f - 0.6f * 0.5f, o, 4);
        // the old layer capped a column's opacity at 0.65 (0.95 under Long, with a soft knee); three halves are already past it
        var (_, three) = SmokeSum.Composite([(Black, 0.5f), (Black, 0.5f), (Black, 0.5f)]);
        Assert.Equal(0.875f, three, 4);
    }

    [Fact]
    public void ManyThinPuffsBuildTowardOpaque()
    {
        var puffs = Enumerable.Repeat((Black, 0.1f), 50).ToArray();
        var (_, o) = SmokeSum.Composite(puffs);
        Assert.True(o > 0.99f, $"{o}");
        // and monotonically: each more puff lets less through
        float last = 0f;
        for (int n = 1; n <= 50; n++)
        {
            float on = SmokeSum.Composite(puffs.AsSpan(0, n)).Opacity;
            Assert.True(on > last);
            last = on;
        }
    }

    [Fact]
    public void TheOrderDoesNotMatter()
    {
        (V3, float)[] a = [(White, 0.3f), (Black, 0.7f), (new V3(0.4f, 0.3f, 0.2f), 0.2f)];
        (V3, float)[] b = [a[2], a[0], a[1]];
        var (ca, oa) = SmokeSum.Composite(a);
        var (cb, ob) = SmokeSum.Composite(b);
        Assert.Equal(oa, ob, 5);
        Assert.True((ca - cb).Length() < 1e-5f);
    }

    [Fact]
    public void TheColourIsTheDepthWeightedMixDarkenedByDepth()
    {
        // white gun smoke in black soot of the same depth: halfway grey, times the darkening at their summed depth
        var (c, _) = SmokeSum.Composite([(White, 0.5f), (Black, 0.5f)]);
        float tau = 2f * SmokeSum.Tau(0.5f);
        Assert.Equal((White.X + Black.X) / 2f * SmokeSum.Shade(tau), c.X, 4);
        // more soot, darker
        var (c2, _) = SmokeSum.Composite([(White, 0.5f), (Black, 0.9f)]);
        Assert.True(c2.X < c.X);
        // the darkening: none up to one puff's depth, then deeper is darker, never black of itself
        Assert.Equal(1f, SmokeSum.Shade(0f));
        Assert.Equal(1f, SmokeSum.Shade(SmokeSum.ShadeFrom));
        Assert.True(SmokeSum.Shade(3f) < 1f && SmokeSum.Shade(6f) < SmokeSum.Shade(3f));
        Assert.True(SmokeSum.Shade(50f) > 1f - SmokeSum.ShadeW - 1e-4f);
    }

    [Fact]
    public void SmokeByTheEyeNeverBlindsTheView()
    {
        // far smoke: as summed; near smoke: at most the near cap however deep
        Assert.Equal(8f, SmokeSum.Effective(8f, 0f), 5);
        Assert.True(SmokeSum.Opacity(SmokeSum.Effective(40f, 40f)) <= 1f - MathF.Exp(-SmokeSum.NearCap) + 1e-5f);
        Assert.True(SmokeSum.Opacity(SmokeSum.Effective(40f, 40f)) < 0.51f);
        // thin near smoke is drawn about as it is
        Assert.True(SmokeSum.Effective(0.1f, 0.1f) > 0.09f);
        // a far column behind the near veil still shows through it as its own depth
        Assert.Equal(6f + SmokeSum.Effective(3f, 3f), SmokeSum.Effective(9f, 3f), 4);
        Assert.Equal(1f, SmokeSum.NearShare(0f));
        Assert.Equal(1f, SmokeSum.NearShare(SmokeSum.NearFrom));
        Assert.Equal(0f, SmokeSum.NearShare(SmokeSum.NearTo));
        Assert.True(SmokeSum.NearShare(5f) is > 0f and < 1f);
    }

    [Fact]
    public void TheShadersCarryTheRule()
    {
        string inc = File.ReadAllText(Path.Combine(Repo(), "game", "Shaders", "smoke_cap.gdshaderinc"));
        string layer = File.ReadAllText(Path.Combine(Repo(), "game", "Scripts", "Sim", "SmokeLayer.cs"));
        string comp = File.ReadAllText(Path.Combine(Repo(), "game", "Shaders", "smoke_layer.gdshader"));
        string glare = File.ReadAllText(Path.Combine(Repo(), "game", "Shaders", "headlight_glare.gdshader"));
        string F(float f) => f.ToString("0.0#####", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"const float I76_SMOKE_NEAR_CAP = {F(SmokeSum.NearCap)};", inc);
        Assert.Contains($"float k = {F(SmokeSum.ShadeK)} * max(tau - {F(SmokeSum.ShadeFrom)}, 0.0); return 1.0 - {F(SmokeSum.ShadeW)} + {F(SmokeSum.ShadeW)} *", inc);
        Assert.Contains($"float tau = -log(1.0 - clamp(a, 0.0, {F(SmokeSum.MaxPuffAlpha)}));", layer);
        Assert.Contains($"float near = 1.0 - smoothstep({F(SmokeSum.NearFrom)}, {F(SmokeSum.NearTo)}, dist);", layer);
        Assert.Contains($"o1 = vec4(dist * tau * {F(SmokeSum.DistScale)}, tau * near, 0.0, tau);", layer);
        Assert.Contains("DstColorBlendFactor = RenderingDevice.BlendFactor.One,", layer);
        Assert.DoesNotContain("OneMinusSrcAlpha", layer);
        Assert.Contains("vec4 d = texture(layer_d, SCREEN_UV);", comp);
        Assert.Contains("i76_smoke_tau(s.a, d.g)", comp);
        Assert.Contains("i76_smoke_shade(t)", comp);
        Assert.Contains($"sm.r * {F(1f / SmokeSum.DistScale)} < -lamp_view.z * sm.a ? i76_smoke_alpha(sm.a, sm.g)", glare);
    }

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "I76.sln"))) d = d.Parent;
        return d!.FullName;
    }
}
