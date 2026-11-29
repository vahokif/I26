using Godot;
using I76.Game.World;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The volumetric clouds' shade (docs/cloud-shadows.md): a point follows the sun up to the layer the sky draws and
/// reads the same cover at the same place, with the same wind, as the sky (CloudShadow.LayerShade mirrors the
/// shader; CoverUv is the placement both use). A cloud here is a disc of cover in the layer, placed where the sky
/// reads it for a point in the layer's middle, so "under the cloud" is checked against the sky's own placement.
/// Game frame throughout; the sun is the unit direction toward it.
/// </summary>
public class CloudShadowLayerTests
{
    private static readonly CloudShadow.Layer L = new(Floor: 1700f);
    private const float Ground = 200f;
    private static readonly Vector3 Eye = new(0f, Ground + 2f, 0f);
    private static readonly Vector3 Sun45 = new Vector3(1f, 1f, 0f).Normalized();
    private static readonly Vector2 Wind = new(-129f, -129f);
    private static Vector2 WindDir => CloudShadow.WindDir(Wind);
    private const float Strength = 0.5f;

    /// <summary>The cloud's middle, in the world, at the time the test starts.</summary>
    private static readonly Vector3 Cloud = new(3000f, 1700f + 225f, 1000f);

    /// <summary>A disc of thick cloud 400 m across where the sky reads the cloud's middle with no drift: in uv.</summary>
    private static System.Func<Vector2, float, float> Disc(float radius = 200f)
    {
        var centre = CloudShadow.CoverUv(new Vector2(Cloud.X, Cloud.Z), 0.5f, L, Vector2.Zero, WindDir, Vector2.Zero);
        return (uv, _) => ((uv - centre) * L.Tile).Length() < radius ? 1f : 0f;
    }

    /// <summary>Where the sun's way through a point of the layer comes down on the ground.</summary>
    private static Vector3 Below(Vector3 inLayer, Vector3 sun) => inLayer - sun * ((inLayer.Y - Ground) / sun.Y);

    private static float Shade(Vector3 at, Vector3 sun, System.Func<Vector2, float, float> cover, Vector2 drift = default, float strength = Strength, float soft = 20f) =>
        CloudShadow.LayerShade(at, Eye, sun, L, drift, WindDir, cover, strength, soft);

    /// <summary>
    /// The shade is down the sun from the cloud, not straight below it, and it is dark only there: a kilometre to
    /// either side across the sun's way, and straight under the cloud with the sun 45° up, the ground is in the sun.
    /// </summary>
    [Fact]
    public void TheShadeIsUnderTheCloudDownTheSun()
    {
        var cover = Disc();
        var under = Below(Cloud, Sun45);
        Assert.True(Shade(under, Sun45, cover) < 1f - 0.8f * Strength, "no shade down the sun from the cloud");
        Assert.Equal(1f, Shade(under + new Vector3(0f, 0f, 1000f), Sun45, cover), 4);
        Assert.Equal(1f, Shade(under - new Vector3(0f, 0f, 1000f), Sun45, cover), 4);
        Assert.Equal(1f, Shade(new Vector3(Cloud.X, Ground, Cloud.Z), Sun45, cover), 4);   // 1.7 km up the sun from there is clear sky
    }

    /// <summary>A lower sun throws the same cloud's shade further off, along its own way, and it is still there.</summary>
    [Theory]
    [InlineData(0.9f)]
    [InlineData(0.6f)]
    [InlineData(0.4f)]
    public void TheShadeFollowsTheSun(float up)
    {
        var sun = new Vector3(MathF.Sqrt(1f - up * up), up, 0f);
        var cover = Disc(600f);   // wide enough for a low sun's whole way through the layer to cross it
        var under = Below(Cloud, sun);
        Assert.True(Shade(under, sun, cover) < 1f - 0.8f * Strength, $"no shade under the cloud with the sun {up} up");
        Assert.Equal(1f, Shade(under + new Vector3(2000f, 0f, 0f), sun, cover), 4);
    }

    /// <summary>
    /// The wind carries the cloud and its shade together: after ten seconds the sky reads the disc at the cloud's
    /// middle moved by the drift, and the shade has moved by the same, leaving the ground it was on in the sun.
    /// </summary>
    [Fact]
    public void TheWindMovesTheShadeWithTheCloud()
    {
        var cover = Disc();
        var drift = CloudShadow.Drift(Wind, 10.0);
        Assert.Equal(-1290f, drift.X, 2);
        var moved = Cloud + new Vector3(drift.X, 0f, drift.Y);
        // the sky reads the moved cloud's middle where it read the cloud before the wind
        Assert.Equal(CloudShadow.CoverUv(new Vector2(Cloud.X, Cloud.Z), 0.5f, L, Vector2.Zero, WindDir, Vector2.Zero),
            CloudShadow.CoverUv(new Vector2(moved.X, moved.Z), 0.5f, L, drift, WindDir, Vector2.Zero));
        Assert.True(Shade(Below(moved, Sun45), Sun45, cover, drift) < 1f - 0.8f * Strength, "the shade stayed behind its cloud");
        Assert.Equal(1f, Shade(Below(Cloud, Sun45), Sun45, cover, drift), 4);
    }

    /// <summary>No shade where the way up the sun never meets the layer, where the sun is low, or past the sky's reach.</summary>
    [Fact]
    public void NoShadeWhereTheWayMissesOrTheSunIsLow()
    {
        System.Func<Vector2, float, float> overcast = (_, _) => 1f;
        Assert.True(Shade(new Vector3(0f, Ground, 0f), Sun45, overcast) < 1f);   // (the overcast does shade the ground)
        // above the layer's middle: nothing over it to cast
        Assert.Equal(1f, Shade(new Vector3(0f, L.Floor + L.Depth + 100f, 0f), Sun45, overcast));
        // the sun on or under the horizon, and low enough that the shade has faded
        Assert.Equal(1f, Shade(new Vector3(0f, Ground, 0f), new Vector3(1f, 0f, 0f), overcast));
        Assert.Equal(1f, Shade(new Vector3(0f, Ground, 0f), new Vector3(0.998f, -0.06f, 0f).Normalized(), overcast));
        Assert.Equal(1f, Shade(new Vector3(0f, Ground, 0f), new Vector3(0.997f, 0.07f, 0f).Normalized(), overcast));
        // the cloud past the 60 km the sky draws to
        Assert.Equal(1f, Shade(new Vector3(70000f, Ground, 0f), Sun45, overcast));
        // and fading with the haze before that, as the sky fades its far clouds: exp(-(d/13 km)^2)
        float near = 1f - Shade(new Vector3(0f, Ground, 0f), Sun45, overcast);
        float far = 1f - Shade(new Vector3(0f, Ground, 13000f), Sun45, overcast);
        Assert.InRange(far / near, 0.3f, 0.45f);
    }

    /// <summary>
    /// A veil barely registers: what the ground loses goes with the cloud's optical depth, so a thin wisp the sky
    /// draws at a fifth of the way to a whole cloud takes a few per cent of what the thickest does.
    /// </summary>
    [Fact]
    public void AVeilBarelyRegisters()
    {
        var at = new Vector3(0f, Ground, 0f);
        float Loss(float v) => 1f - Shade(at, Vector3.Up, (_, _) => v, strength: 1f);
        Assert.InRange(Loss(1f), 0.97f, 1f);   // the thickest cloud straight up: the whole strength (less the haze 1.7 km off)
        Assert.True(Loss(0.15f) < 0.05f, $"a wisp took {Loss(0.15f)}");
        Assert.True(Loss(0.3f) < 0.15f, $"a veil took {Loss(0.3f)}");
        Assert.True(Loss(0.3f) < Loss(0.5f) && Loss(0.5f) < Loss(0.7f));   // (and from 0.75 up the sky draws it whole)
    }

    /// <summary>Whatever the cover, the shade is within 1 - strength and 1; strength 0 is no shade at all.</summary>
    [Fact]
    public void TheShadeKeepsToItsStrength()
    {
        var rng = new System.Random(7);
        for (int i = 0; i < 200; i++)
        {
            float v = (float)rng.NextDouble();
            var at = new Vector3((float)rng.NextDouble() * 20000f - 10000f, Ground + (float)rng.NextDouble() * 800f, (float)rng.NextDouble() * 20000f - 10000f);
            float up = 0.1f + 0.9f * (float)rng.NextDouble();
            var sun = new Vector3(MathF.Sqrt(1f - up * up), up, 0f);
            float s = Shade(at, sun, (_, _) => v);
            Assert.InRange(s, 1f - Strength - 1e-5f, 1f);
            Assert.Equal(1f, Shade(at, sun, (_, _) => v, strength: 0f));
        }
    }

    [Theory]
    [InlineData(null, CloudShadow.DefaultStrength)]
    [InlineData("0", 0f)]
    [InlineData("0.2", 0.2f)]
    [InlineData("3", 1f)]
    [InlineData("-1", 0f)]
    [InlineData("dark", CloudShadow.DefaultStrength)]
    public void TheStrengthIsHeldToZeroToOne(string? env, float strength) => Assert.Equal(strength, CloudShadow.StrengthFrom(env));

    [Theory]
    [InlineData(null, CloudShadow.DefaultSoft)]
    [InlineData("400", 400f)]
    [InlineData("1", 20f)]
    [InlineData("100000", 2000f)]
    [InlineData("NaN", CloudShadow.DefaultSoft)]
    public void TheSoftnessIsHeldToItsRange(string? env, float soft) => Assert.Equal(soft, CloudShadow.SoftFrom(env));

    /// <summary>
    /// The edge of a cloud's shade spreads over a few hundred metres of ground at the default softness and over a
    /// few tens with it turned right down. The cover's mip level is emulated as a box of its texel's width (what a
    /// mip level averages); the edge runs along the sun's way, so the sun's slant through the layer adds nothing, but the
    /// layer's shear does: the three looks up the sun are 130 m apart downwind, which is a soft edge however sharp the mip.
    /// </summary>
    [Fact]
    public void TheEdgeSpreadsAsTheSoftnessSays()
    {
        int size = 1024;
        float texel = L.Tile / size;
        // cloud where the layer's z (in uv) is past the edge's, read as a mip level averages it: a box 2^lod texels wide
        var edgeUv = CloudShadow.CoverUv(new Vector2(0f, 1000f), 0.5f, L, Vector2.Zero, WindDir, Vector2.Zero).Y;
        float Cover(Vector2 uv, float lod)
        {
            float w = MathF.Pow(2f, lod) * texel;
            return Math.Clamp(((uv.Y - edgeUv) * L.Tile + w / 2f) / w, 0f, 1f);
        }
        float Width(float soft)
        {
            // the ground under the edge's middle, and the shade's 5% to 95% across it
            float full = 1f - CloudShadow.LayerShade(Below(new Vector3(0f, Cloud.Y, 1000f + 2000f), Sun45) , Eye, Sun45, L, Vector2.Zero, WindDir, Cover, 1f, soft, size);
            float? lo = null, hi = null;
            for (float z = -1000f; z <= 1000f; z += 2f)
            {
                var at = Below(new Vector3(0f, Cloud.Y, 1000f + z), Sun45);
                float loss = (1f - CloudShadow.LayerShade(at, Eye, Sun45, L, Vector2.Zero, WindDir, Cover, 1f, soft, size)) / full;
                if (lo is null && loss > 0.05f) lo = z;
                if (hi is null && loss > 0.95f) hi = z;
            }
            return hi!.Value - lo!.Value;
        }
        Assert.InRange(Width(CloudShadow.DefaultSoft), 0f, 120f);   // the default is the finest: a band, the looks' shear
        Assert.InRange(Width(250f), 150f, 400f);
        Assert.InRange(Width(CloudShadow.SoftRange.Max), Width(250f) * 2f, 4000f);
    }

    /// <summary>
    /// A smooth cloud about 1.2 km across where the sky reads the cloud's middle, read at a mip level as the cover is: a
    /// Gaussian of 300 m, widened by the level's box (variance w²/12) and lower by as much, as a blur leaves it.
    /// </summary>
    private static System.Func<Vector2, float, float> Puff()
    {
        var centre = CloudShadow.CoverUv(new Vector2(Cloud.X, Cloud.Z), 0.5f, L, Vector2.Zero, WindDir, Vector2.Zero);
        return (uv, lod) =>
        {
            float box = MathF.Pow(2f, lod) * L.Tile / 1024f;
            float s2 = 300f * 300f + box * box / 12f;
            return 300f * 300f / s2 * MathF.Exp(-((uv - centre) * L.Tile).LengthSquared() / (2f * s2));
        };
    }

    private static System.Func<Vector2, float?> Map(System.Func<Vector2, float, float> cover, Vector3 sun, Vector2 eyeInCloud)
    {
        int size = CloudShadowMap.Size;
        var centre = CloudShadow.MapCentre(eyeInCloud, size, CloudShadowMap.Width);
        var texels = new System.Collections.Generic.Dictionary<(int, int), float>();
        float Texel(int i, int j)
        {
            if (!texels.TryGetValue((i, j), out float v))
                texels[(i, j)] = v = CloudShadow.Block(CloudShadow.MapTexelAt(i, j, size, centre, CloudShadowMap.Width), sun, L, WindDir, cover, CloudShadow.DefaultSoft);
            return v;
        }
        return w => CloudShadow.MapSample(Texel, size, centre, CloudShadowMap.Width, w);
    }

    /// <summary>
    /// The cloud-shadow map gives what the direct read gives: a texel holds the block down the sun's way through its middle,
    /// and the shaders' bilinear read between texels 35 m apart is within a hundredth of the shade of the direct read
    /// anywhere under a cloud, with the wind moved on and the eye off the map's middle.
    /// </summary>
    [Theory]
    [InlineData(0.0, 0.9f)]
    [InlineData(10.0, 0.7071f)]
    [InlineData(25.0, 0.4f)]
    public void TheMapReadsAsTheDirectRead(double time, float up)
    {
        var sun = new Vector3(MathF.Sqrt(1f - up * up), up, 0f);
        var cover = Puff();
        var drift = CloudShadow.Drift(Wind, time);
        var map = Map(cover, sun, new Vector2(Eye.X, Eye.Z) - drift + new Vector2(1234f, -567f));
        var under = Below(Cloud + new Vector3(drift.X, 0f, drift.Y), sun);
        var rng = new System.Random(3);
        float worst = 0f, deepest = 1f;
        for (int n = 0; n < 400; n++)
        {
            var at = under + new Vector3((float)rng.NextDouble() * 3000f - 1500f, (float)rng.NextDouble() * 300f, (float)rng.NextDouble() * 3000f - 1500f);
            float direct = CloudShadow.LayerShade(at, Eye, sun, L, drift, WindDir, cover, Strength, CloudShadow.DefaultSoft);
            float mapped = CloudShadow.LayerShade(at, Eye, sun, L, drift, WindDir, cover, Strength, CloudShadow.DefaultSoft, map: map);
            worst = MathF.Max(worst, MathF.Abs(direct - mapped));
            deepest = MathF.Min(deepest, direct);
        }
        Assert.True(deepest < 1f - 0.5f * Strength, "the cloud cast no shade to compare");
        // the map's 35 m texels round the default's sharp edge a little: at most 2 % of the sun
        Assert.InRange(worst, 0f, 0.02f);
    }

    /// <summary>
    /// A map drawn again around a moved eye has its middle snapped to whole texels, so its texels fall where the last one's
    /// did and the shade read from it does not move; past its edge there is nothing to read (the haze has taken it).
    /// </summary>
    [Fact]
    public void ARedrawnMapDoesNotMoveTheShade()
    {
        var cover = Puff();
        var a = Map(cover, Sun45, new Vector2(Eye.X, Eye.Z));
        var b = Map(cover, Sun45, new Vector2(Eye.X + 3333.3f, Eye.Z - 1777.7f));
        var rng = new System.Random(5);
        for (int n = 0; n < 200; n++)
        {
            var w = new Vector2(Cloud.X, Cloud.Z) + new Vector2((float)rng.NextDouble() * 2000f - 1000f, (float)rng.NextDouble() * 2000f - 1000f);
            Assert.InRange(MathF.Abs(a(w)!.Value - b(w)!.Value), 0f, 1e-4f);   // (float rounding of where in a texel)
        }
        Assert.Null(a(new Vector2(Eye.X + CloudShadowMap.Width * 0.51f, Eye.Z)));
        Assert.True(CloudShadowMap.Width / 2f - CloudShadowMap.Slack >= 30000f);   // what is left of the map past its slack still reaches 30 km
    }
}
