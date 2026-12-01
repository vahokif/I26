using System.Numerics;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The modern look's tyre dust (TyreDust, TyreDustRate): how much dust a tyre raises from its ground speed, its slip and the
/// surface under it, and the dust's colour from the ground's palette.
/// </summary>
public class TyreDustRateTests
{
    private const int Dirt = 0, LightVeg = 1, Paved = 2, Packed = 3, Wash = 4, Rocky = 5;

    [Fact]
    public void DirtAndWashTheMostPavedNone()
    {
        Assert.Equal(1f, TyreDustRate.Loose(Dirt));
        Assert.InRange(TyreDustRate.Loose(Wash), 0.85f, 1f);
        Assert.Equal(0f, TyreDustRate.Loose(Paved));
        foreach (int id in new[] { LightVeg, Packed, Rocky })
            Assert.InRange(TyreDustRate.Loose(id), 0.2f, 0.8f);
        // rows 6 and 7 repeat 2 and 3
        Assert.Equal(TyreDustRate.Loose(Paved), TyreDustRate.Loose(6));
        Assert.Equal(TyreDustRate.Loose(Packed), TyreDustRate.Loose(7));
    }

    [Fact]
    public void NoneOnPavedOrInTheAir()
    {
        Assert.Equal(0f, TyreDustRate.Strength(30f, 1f, Paved, contact: true));
        Assert.Equal(0f, TyreDustRate.Strength(30f, 1f, Dirt, contact: false));
    }

    [Fact]
    public void NoneStandingStillSomeRollingMoreSlipping()
    {
        Assert.Equal(0f, TyreDustRate.Strength(0f, 0f, Dirt, true));
        Assert.Equal(0f, TyreDustRate.Strength(1.5f, 0f, Dirt, true));   // walking pace
        float cruise = TyreDustRate.Strength(25f, 0f, Dirt, true);
        float slow = TyreDustRate.Strength(8f, 0f, Dirt, true);
        float sliding = TyreDustRate.Strength(25f, 0.8f, Dirt, true);
        Assert.InRange(cruise, 0.3f, 0.6f);
        Assert.True(slow < cruise);
        Assert.True(sliding > cruise);
        Assert.True(TyreDustRate.Strength(25f, 0.8f, Packed, true) < sliding);
        // wheelspin from rest raises dust before the car moves
        Assert.True(TyreDustRate.Strength(0f, TyreDustRate.Slip(0f, 0f, 1f, rear: true, handbrake: false, sliding: false), Dirt, true) > 0.4f);
    }

    [Fact]
    public void SlipFromSidewaysSpinBrakingHandbrakeAndTheSlidingFlag()
    {
        Assert.Equal(0f, TyreDustRate.Slip(0f, 20f, 0f, rear: true, handbrake: false, sliding: false));
        Assert.True(TyreDustRate.Slip(6f, 20f, 0f, true, false, false) > 0.9f);   // sideways
        Assert.Equal(TyreDustRate.Slip(4f, 20f, 0f, true, false, false), TyreDustRate.Slip(-4f, 20f, 0f, true, false, false));
        // wheelspin: the driven (rear) tyres, at low speed only
        Assert.True(TyreDustRate.Slip(0f, 1f, 1f, true, false, false) > 0.5f);
        Assert.Equal(0f, TyreDustRate.Slip(0f, 1f, 1f, false, false, false));
        Assert.Equal(0f, TyreDustRate.Slip(0f, 20f, 1f, true, false, false));
        // braking while rolling forward, not a car reversing from rest
        Assert.True(TyreDustRate.Slip(0f, 15f, -1f, false, false, false) > 0.4f);
        Assert.Equal(0f, TyreDustRate.Slip(0f, -3f, -1f, false, false, false));
        // the handbrake on the rear tyres, while moving
        Assert.True(TyreDustRate.Slip(0f, 10f, 0f, true, true, false) > 0.8f);
        Assert.Equal(0f, TyreDustRate.Slip(0f, 10f, 0f, false, true, false));
        Assert.Equal(0f, TyreDustRate.Slip(0f, 0f, 0f, true, true, false));
        Assert.True(TyreDustRate.Slip(0f, 10f, 0f, false, false, true) >= 0.6f);
        Assert.InRange(TyreDustRate.Slip(30f, 0f, 1f, true, true, true), 0f, 1f);
    }

    [Fact]
    public void TheEmitterRatioIsCapped()
    {
        Assert.Equal(0f, TyreDustRate.Ratio(0f));
        Assert.True(TyreDustRate.Ratio(1f) is > 0f and < 1f);
        Assert.Equal(1f, TyreDustRate.Ratio(4f));
    }

    [Fact]
    public void ColourFollowsTheGround()
    {
        static Vector3[] Ramp(Vector3 dark, Vector3 light) => Enumerable.Range(0, 32).Select(i => Vector3.Lerp(dark, light, i / 31f)).ToArray();
        var tan = TyreDustRate.Colour(Ramp(new(0.35f, 0.27f, 0.18f), new(0.85f, 0.72f, 0.55f)));
        var dark = TyreDustRate.Colour(Ramp(new(0.08f, 0.06f, 0.05f), new(0.30f, 0.22f, 0.16f)));
        static float Lum(Vector3 c) => 0.299f * c.X + 0.587f * c.Y + 0.114f * c.Z;
        Assert.True(Lum(tan) > Lum(dark) + 0.2f);
        Assert.True(tan.X > tan.Z);   // keeps its hue: warm stays warm
        // lighter than the ground's mean (a cloud of fine dust), within 0..1
        var ground = Ramp(new(0.35f, 0.27f, 0.18f), new(0.85f, 0.72f, 0.55f));
        Assert.True(Lum(tan) > Lum(ground.Aggregate(Vector3.Zero, (a, b) => a + b) / ground.Length));
        var white = TyreDustRate.Colour(Ramp(Vector3.One, Vector3.One));
        Assert.True(white.X <= 1f && white.Y <= 1f && white.Z <= 1f);
        Assert.Equal(TyreDustRate.Colour([]), TyreDustRate.Colour(Array.Empty<Vector3>()));
    }

    /// <summary>A straight road along +z at x = 100, 10 m wide (left edge at x 95), 200 m long, of the kind given.</summary>
    private static RoadRibbons Road(uint kind) => new([(kind, Enumerable.Range(0, 11)
        .Select(i => (new Vector3(95f, 0f, i * 20f), new Vector3(105f, 0f, i * 20f))).ToList())]);

    [Fact]
    public void TheRibbonDecidesAndItsShoulderIsDirt()
    {
        var asphalt = Road(0);
        Assert.Equal((0, true), asphalt.At(100, 50));
        Assert.Equal((0, true), asphalt.At(104.5, 50));
        // the shoulder: off the ribbon, within reach of it
        Assert.Equal((-1, true), asphalt.At(108, 50));
        Assert.Equal((-1, true), asphalt.At(92, 50));
        Assert.Equal((-1, false), asphalt.At(130, 50));
        Assert.Equal((-1, false), asphalt.At(100, 260));
        Assert.Equal((1, true), Road(1).At(100, 50));
        Assert.Equal((2, true), Road(5).At(100, 50));   // kind % 3

        // on the ribbon: asphalt none whatever the id, a dirt road as packed dirt, planks a trace
        Assert.Equal(0f, TyreDustRate.Ground(0, 0, true));
        Assert.Equal(TyreDustRate.Loose(Packed), TyreDustRate.Ground(Paved, 1, true));
        Assert.InRange(TyreDustRate.Ground(Wash, 2, true), 0.01f, 0.3f);
        // the road ids' band past the ribbon is the shoulder: dirt
        Assert.Equal(TyreDustRate.Loose(Dirt), TyreDustRate.Ground(Paved, -1, true));
        Assert.Equal(TyreDustRate.Loose(Dirt), TyreDustRate.Ground(Packed, -1, true));
        // far from any road the id's own: a 4 there is a dry wash, a 2 a paved ground (M15's lot)
        Assert.Equal(TyreDustRate.Loose(Wash), TyreDustRate.Ground(Wash, -1, false));
        Assert.Equal(0f, TyreDustRate.Ground(Paved, -1, false));
        Assert.Equal(0f, TyreDustRate.Ground(6, -1, true));   // a lot by a road
        Assert.Equal(TyreDustRate.Loose(Rocky), TyreDustRate.Ground(Rocky, -1, true));
    }
}
