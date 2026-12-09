using System.Numerics;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// A drawn car's jump (DrawnJump): at a melee's tick 0 the player's car goes from the build's place to its spawn point (M01: 523 m,
/// measured with I76_SMOKE_AUDIT), and the car, the camera behind it and its damage smoke were drawn sliding across the ground
/// between over the first tick, the smoke strung along the way from the map's origin. A car's real moves are no jump.
/// </summary>
public class DrawnJumpTests
{
    private static readonly Vector3 BuildPlace = new(2240f, 1.7f, 50240f), Spawn = new(2482.5f, 100f, 49787.5f);

    [Fact]
    public void TheSpawnAtTickZeroIsAJump()
    {
        Assert.True(DrawnJump.InTick(Spawn - BuildPlace));
        Assert.True(DrawnJump.InTick(new Vector3(0, 0, 21f)));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(60)]
    public void AFastCarIsNoJumpAtAnyRate(int hz)
    {
        // 100 m/s (360 km/h, faster than any car's top speed), falling as well
        float tick = hz == 20 ? 102f / 2048f : 1f / hz;
        Assert.False(DrawnJump.InTick(new Vector3(100f, -40f, 0f) * tick));
    }

    [Fact]
    public void AJumpLaysNoTrail()
    {
        // the measured frame: the smoke was strung over 350 m from the map's origin to the sliding car
        var (from, driven) = DrawnJump.Trail(BuildPlace, new Vector3(2402.3f, 67.5f, 49937.2f));
        Assert.Equal(new Vector3(2402.3f, 67.5f, 49937.2f), from);
        Assert.Equal(0f, driven);
    }

    [Fact]
    public void AFrameOfDrivingIsATrail()
    {
        // 80 m/s over the longest frame the views take (a quarter second)
        var was = new Vector3(100f, 10f, 100f);
        var (from, driven) = DrawnJump.Trail(was, was + new Vector3(20f, 0f, 0f));
        Assert.Equal(was, from);
        Assert.Equal(20f, driven, 3);
    }
}
