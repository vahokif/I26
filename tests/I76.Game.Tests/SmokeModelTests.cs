using I76.Game.Sim;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Tests;

/// <summary>
/// The rebuilt smoke's rules (I76_SMOKE_MODEL=a and later; SmokeModel, SmokeRules, SmokeGauss, SmokeField), without the engine: smoke
/// is conserved (a parcel's optical depth times its area is its smoke, whatever its age; the field's smoke is what was emitted, through
/// every merge); a parcel climbs to its level-off height and no further, then spreads sideways and hardly upward; the gaussian blob's
/// optical depth in closed form is the numeric integral of its density; a merge keeps the mass, the centre and the spread; the model
/// shader carries the same numbers. Unset, the model is the legacy one.
/// </summary>
[Collection("SmokeTune")]
public class SmokeModelTests
{
    [Fact]
    public void TheRunsHookReadsItsNumbers()
    {
        Assert.Equal(0.3f, SmokeTune.Read("a=0.3, b = 2;c=x")["a"]);
        Assert.Equal(2f, SmokeTune.Read("a=0.3, b = 2;c=x")["b"]);
        Assert.False(SmokeTune.Read("a=0.3, b = 2;c=x").ContainsKey("c"));
    }

    [Fact]
    public void AParcelKeepsItsSmokeAsItGrows()
    {
        using var _reach = new SmokeUnreached();   // the rules themselves, with no reach (smoke_reach 200: smoke kept as it spreads)
        // one parcel alone, three minutes: its smoke is the same, so its optical depth times its side-on area is constant
        var f = new SmokeField();
        f.Emit(SmokeRules.Wreck, new V3(0, 1, 0), default, mass: 3000f);   // a fire's worth in one, so it is never too faint to keep
        float mass = (float)f.Mass, first = 0f, last = 0f;
        for (int i = 0; i < 180 * 30; i++)
        {
            f.Step(1f / 30f);
            var p = Only(f);
            float tau = SmokeRules.PeakTau(p.Mass, p.Sh, p.Sv);
            Assert.InRange(tau * MathF.PI * p.Sh * p.Sv / mass, 0.9999f, 1.0001f);
            if (i == 30) first = tau;
            last = tau;
        }
        Assert.InRange((float)f.Mass / mass, 0.9999f, 1.0001f);
        Assert.True(last < first * 0.05f, "it thins only by growing");
        // nothing fades by age: a parcel of the same size is as deep whatever its age
        Assert.Equal(SmokeRules.PeakTau(2f, 3f, 1f), SmokeRules.PeakTau(2f, 3f, 1f));
        Assert.Equal(2f * SmokeRules.PeakTau(1f, 3f, 1f), SmokeRules.PeakTau(2f, 3f, 1f), 5);
        Assert.Equal(SmokeRules.PeakTau(1f, 3f, 1f) / 4f, SmokeRules.PeakTau(1f, 6f, 2f), 5);
    }

    [Fact]
    public void TheFieldsSmokeIsWhatWasEmittedThroughEveryMerge()
    {
        using var _reach = new SmokeUnreached();   // the rules themselves, with no reach (smoke_reach 200: smoke kept as it spreads)
        // a wreck's column for a minute and a half: thousands of parcels merge into tens, and the smoke in the air is all that was emitted
        var f = new SmokeField();
        var rng = new Random(3);
        double emitted = 0;
        for (int i = 0; i < 90 * 30; i++)
        {
            if (i % 2 == 0)
            {
                f.Emit(SmokeRules.Wreck, new V3((float)rng.NextDouble() - 0.5f, 1f, (float)rng.NextDouble() - 0.5f), default);
                emitted += SmokeRules.Wreck.Mass;
            }
            f.Step(1f / 30f);
        }
        Assert.True(f.Merged > 800, $"merged {f.Merged}");
        Assert.True(f.Live < 400, $"live {f.Live}");
        Assert.Equal(emitted, f.Mass + f.MassGone, 2);
        Assert.True(f.MassGone < emitted * 0.03, $"gone {f.MassGone} of {emitted}");
    }

    [Fact]
    public void AParcelLevelsOffAndSpreadsSideways()
    {
        using var _reach = new SmokeUnreached();   // the rules themselves, with no reach (smoke_reach 200: smoke kept as it spreads)
        float left = 20f, climbed = 0f;
        for (int i = 0; i < 60 * 30; i++) climbed += SmokeRules.Rise(ref left, 20f / 3f, 1f / 30f);
        Assert.InRange(climbed, 19.9f, 20f);   // to its height, never past it
        Assert.True(SmokeRules.Rise(ref left, 20f / 3f, 1f / 30f) < 1e-3f);

        var f = new SmokeField();
        f.Emit(SmokeRules.Wreck, new V3(0, 1, 0), default, mass: 3000f);
        float top = 0f;
        SmokeParcel at40 = default;
        for (int i = 0; i < 180 * 30; i++)
        {
            f.Step(1f / 30f);
            top = MathF.Max(top, (float)Only(f).Y);
            if (i == 60 * 30) at40 = Only(f);
        }
        var end = Only(f);
        // it has stopped climbing by 60 s (its height is one and a half times the first), under the source's height (its own is a share of it)
        Assert.InRange(top, 1f + 0.95f * SmokeField.RiseLow * SmokeRules.Wreck.Rise, 1f + SmokeField.RiseHigh * SmokeRules.Wreck.Rise);
        Assert.True(end.Y - at40.Y < 0.2, $"still climbing: {at40.Y} to {end.Y}");
        // then it spreads sideways for minutes and hardly upward: a flat layer
        Assert.True(end.Sh - at40.Sh > 4f, $"sideways {at40.Sh} to {end.Sh}");
        Assert.True(end.Sv - at40.Sv < 0.15f * (end.Sh - at40.Sh), $"upward {at40.Sv} to {end.Sv}");
        Assert.True(end.Sh > 2f * end.Sv, $"{end.Sh} wide, {end.Sv} deep");
        // still plainly there after three minutes: far wider, and well above the floor when a fire's worth has merged
        Assert.True(SmokeRules.PeakTau(600f, end.Sh, end.Sv) > 5f * SmokeRules.Floor);
        // a gun's puff and a trail hardly rise
        Assert.True(SmokeRules.Gun(0.25f, 2f, 0.2f).Rise < 1f);
        Assert.True(SmokeRules.Trail.Rise < 2f);
        Assert.True(SmokeRules.Wreck.Rise >= 10f);
    }

    [Fact]
    public void TheSpreadLawIsAPowerOfTime()
    {
        Assert.InRange(SmokeRules.SpreadP, 1f, 1.5f);
        float s = SmokeRules.Spread(1f, 180f, SmokeRules.SpreadK, SmokeRules.SpreadP);
        Assert.Equal(1f + SmokeRules.SpreadK * MathF.Pow(180f, SmokeRules.SpreadP), s, 4);
        // the rate is the law's slope
        float h = 0.01f;
        Assert.Equal((SmokeRules.Spread(0f, 60f + h, 0.1f, 1.25f) - SmokeRules.Spread(0f, 60f - h, 0.1f, 1.25f)) / (2 * h), SmokeRules.SpreadRate(60f, 0.1f, 1.25f), 2);
        // upward: all of it while climbing or young, the flat share once levelled and old
        Assert.Equal(1f, SmokeRules.UpShare(10f, 20f, 100f), 4);
        Assert.Equal(SmokeRules.Flat, SmokeRules.UpShare(0f, 20f, 500f), 3);
        Assert.True(SmokeRules.UpShare(0f, 1f, 1f) > 0.8f);
    }

    [Theory]
    [InlineData(3f, 3f)]      // round
    [InlineData(12f, 2f)]     // a pancake
    [InlineData(40f, 5f)]
    public void TheBlobsOpticalDepthIsItsDensityIntegrated(float sh, float sv)
    {
        const float mass = 50f;
        var rng = new Random(11);
        for (int k = 0; k < 40; k++)
        {
            // an eye inside or outside the blob, a sight line any way, the whole line or a piece of it (the scene in the blob)
            var eye = new V3((float)(rng.NextDouble() - 0.5) * 4f * sh, (float)(rng.NextDouble() - 0.5) * 4f * sv, (float)(rng.NextDouble() - 0.5) * 4f * sh);
            var dir = V3.Normalize(new V3((float)rng.NextDouble() - 0.5f, ((float)rng.NextDouble() - 0.5f) * 0.6f, (float)rng.NextDouble() - 0.5f));
            float t0 = 0.3f, t1 = k % 2 == 0 ? 1e4f : (float)rng.NextDouble() * 3f * sh;
            double sum = 0;
            int n = 20000;
            float end = MathF.Min(t1, 12f * sh + eye.Length());
            for (int i = 0; i < n; i++)
            {
                float t = t0 + (end - t0) * (i + 0.5f) / n;
                sum += SmokeGauss.Density(mass, sh, sv, eye + dir * t) * (end - t0) / n;
            }
            float tau = SmokeGauss.Tau(mass, sh, sv, eye, dir, t0, t1);
            Assert.True(MathF.Abs(tau - (float)sum) < 0.002f + 0.01f * (float)sum, $"closed {tau} numeric {sum} (eye {eye}, dir {dir}, to {t1})");
        }
    }

    [Fact]
    public void ARoundBlobIsTheKnownFormula()
    {
        // a whole line passing the centre at d: M / (pi s2) exp(-d2 / s2)
        const float m = 7f, s = 2.5f;
        foreach (float d in new[] { 0f, 1f, 2.5f, 5f })
        {
            float tau = SmokeGauss.Whole(m, s, s, new V3(d, 0, -100f), new V3(0, 0, 1));
            Assert.Equal(m / (MathF.PI * s * s) * MathF.Exp(-d * d / (s * s)), tau, 4);
        }
        // through the centre level it is the edge-on depth, from above the top-down one: a pancake is deeper edge-on
        Assert.Equal(SmokeRules.PeakTau(m, 10f, 2f), SmokeGauss.Whole(m, 10f, 2f, new V3(0, 0, -200f), new V3(0, 0, 1)), 4);
        Assert.Equal(SmokeRules.TopTau(m, 10f), SmokeGauss.Whole(m, 10f, 2f, new V3(0, 200f, 0), new V3(0, -1, 0)), 4);
        Assert.Equal(5f, SmokeRules.PeakTau(m, 10f, 2f) / SmokeRules.TopTau(m, 10f), 3);
        // the density over all space is the smoke
        double sum = 0;
        for (float x = -30f; x < 30f; x += 0.5f) for (float y = -8f; y < 8f; y += 0.25f) for (float z = -30f; z < 30f; z += 0.5f)
            sum += SmokeGauss.Density(m, 6f, 1.5f, new V3(x + 0.25f, y + 0.125f, z + 0.25f)) * 0.5 * 0.25 * 0.5;
        Assert.Equal(m, (float)sum, 2);
        foreach (float x in new[] { -2f, -0.5f, 0f, 0.3f, 1f, 3f })
            Assert.True(MathF.Abs(SmokeGauss.Erf(x) - Erf(x)) < 4e-4f);
    }

    [Fact]
    public void AMergeKeepsTheSmokeTheCentreAndTheSpread()
    {
        var a = new SmokeParcel { Live = true, X = 0, Y = 10, Z = 0, Sh = 6f, Sv = 2f, Mass = 30f, Age = 100f, Albedo = 0.3f, AlbedoAged = 0.4f, Left = 0f, Rise = 20f, Tint = V3.One, TintAged = V3.One };
        var b = new SmokeParcel { Live = true, X = 4, Y = 12, Z = -3, Sh = 3f, Sv = 1f, Mass = 10f, Age = 20f, Albedo = 0.5f, AlbedoAged = 0.6f, Left = 2f, Rise = 10f, Tint = V3.One, TintAged = V3.One };
        var m = SmokeRules.Merge(a, b);
        Assert.Equal(40f, m.Mass, 5);
        Assert.Equal(1.0, m.X, 5); Assert.Equal(10.5, m.Y, 5); Assert.Equal(-0.75, m.Z, 5);
        // the pair's second moments about the new centre: a gaussian exp(-r2/s2) has s2/2 a level axis
        double H(in SmokeParcel p) => p.Mass * (p.Sh * p.Sh + (p.X - m.X) * (p.X - m.X) + (p.Z - m.Z) * (p.Z - m.Z));
        double V(in SmokeParcel p) => p.Mass * (p.Sv * p.Sv / 2 + (p.Y - m.Y) * (p.Y - m.Y));
        Assert.Equal((H(a) + H(b)) / 40.0, m.Sh * m.Sh, 3);
        Assert.Equal((V(a) + V(b)) / 40.0, m.Sv * m.Sv / 2, 3);
        Assert.Equal(0.35f, m.Albedo, 5);
        Assert.Equal(100f, m.Age, 3);   // the heavier, older one stays old
        Assert.True(m.Live);
        // either order
        var n = SmokeRules.Merge(b, a);
        Assert.Equal(m.Sh, n.Sh, 4); Assert.Equal(m.Sv, n.Sv, 4); Assert.Equal(m.X, n.X, 5); Assert.Equal(m.Mass, n.Mass, 5);
        // nearness: the same parcels further apart are further in the measure, and thin sheets one above the other still count as near
        var far = b; far.X = 40;
        Assert.True(SmokeRules.Nearness(a, far) > SmokeRules.Nearness(a, b));
        var over = a; over.Y = 11; over.Sv = 0.2f;
        var under = a; under.Sv = 0.2f;
        Assert.True(SmokeRules.Nearness(under, over) < SmokeRules.MergeNear);
    }

    [Fact]
    public void TheSourcesAreAsTheTableHasThem()
    {
        // white propellant and gun smoke scatter, soot absorbs; a wreck's is the heaviest
        Assert.True(SmokeRules.Trail.Albedo >= 0.9f);
        Assert.True(SmokeRules.Gun(0.5f, 3.6f, 0.45f).Albedo >= 0.8f);
        Assert.InRange(SmokeRules.Wreck.Albedo, 0.03f, 0.4f);
        Assert.True(SmokeRules.Wreck.AlbedoAged > SmokeRules.Wreck.Albedo);
        Assert.Equal(0.97f, SmokeRules.AlbedoOf(0f), 5);
        Assert.Equal(0.2f, SmokeRules.AlbedoOf(1f), 5);
        Assert.Equal(SmokeRules.Wreck.Albedo, SmokeRules.Aged(SmokeRules.Wreck.Albedo, SmokeRules.Wreck.AlbedoAged, 0f), 5);
        Assert.Equal(SmokeRules.Wreck.AlbedoAged, SmokeRules.Aged(SmokeRules.Wreck.Albedo, SmokeRules.Wreck.AlbedoAged, 1000f), 4);
        // the young detail ends, the old form takes over after it with no step
        Assert.Equal(1f, SmokeRules.Detail(0f, 6f)); Assert.Equal(0f, SmokeRules.Detail(6f, 6f));
        Assert.Equal(0f, SmokeRules.Old(7f, 7f)); Assert.Equal(1f, SmokeRules.Old(7f + SmokeRules.HandSeconds, 7f));
        Assert.InRange(SmokeRules.Old(7f + SmokeRules.HandSeconds / 2, 7f), 0.4f, 0.6f);
    }

    [Fact]
    public void TheShaderCarriesTheRule()
    {
        string layer = File.ReadAllText(Path.Combine(Repo(), "game", "Scripts", "Sim", "SmokeLayerModel.cs"));
        string F(float f) => f.ToString("0.0#####", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"const float K = {F(SmokeField.Reach)};        // SmokeField.Reach", layer);
        Assert.Contains($"const float INSIDE = {F(SmokeField.Inside)};   // SmokeField.Inside", layer);
        Assert.Contains("return sign(x) * sqrt(1.0 - exp(-x2 * (1.27324 + 0.147 * x2) / (1.0 + 0.147 * x2)));", layer);
        Assert.Contains("rho0 = mass / (5.5683279 * sh * sh * sv)", layer);
        Assert.Contains("* 1.7724539 / sa * (1.0 - smoothstep(0.7 * K * K, K * K, r2));", layer);
        Assert.Contains($"o1 = vec4(dist * tau * {F(SmokeSum.DistScale)}, near,", layer);
        Assert.Contains($"smoothstep({F(SmokeSum.NearFrom)}, {F(SmokeSum.NearTo)}, dz)", layer);
        Assert.Contains("o0 = vec4(col * tau, tau);", layer);
        Assert.Equal(20, SmokeField.Floats);
        Assert.Contains("vec4 a = p.d[i * 5], b = p.d[i * 5 + 1], c = p.d[i * 5 + 2], t = p.d[i * 5 + 3], st = p.d[i * 5 + 4];", layer);
    }

    private static SmokeParcel Only(SmokeField f)
    {
        foreach (var p in f.Parcels) if (p.Live) return p;
        throw new InvalidOperationException("no parcel");
    }

    // Abramowitz and Stegun 7.1.26 (1.5e-7), to hold the shader's shorter form against
    private static float Erf(float x)
    {
        double t = 1 / (1 + 0.3275911 * Math.Abs(x));
        double y = 1 - ((((1.061405429 * t - 1.453152027) * t + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
        return (float)(x >= 0 ? y : -y);
    }

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "I76.sln"))) d = d.Parent;
        return d!.FullName;
    }
}
