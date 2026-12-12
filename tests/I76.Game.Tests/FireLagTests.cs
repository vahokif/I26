using Godot;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

public class FireLagTests
{
    [Fact]
    public void ACarOnItsSteadyWayLeavesNothingBehindBeyondTheLean()
    {
        var v = new Vector3(20, 0, 5);
        var now = new Vector3(100, 2, 50);
        var d = FireLag.Behind(now - v * 0.7f, now, v, 0.7f, 3f);
        Assert.True(d.Length() < 1e-4f);
    }

    [Fact]
    public void ACarJoltedUpLeavesItsFlamesWhereTheyWere()
    {
        // standing still, then thrown 1.2 m up in the last 0.35 s: the gas that left then is 1.2 m below the car now
        var d = FireLag.Behind(new Vector3(0, 0, 0), new Vector3(0, 1.2f, 0), Vector3.Zero, 0.35f, 3f);
        Assert.Equal(-1.2f, d.Y, 3);
    }

    [Fact]
    public void TheLagHasAMost()
    {
        var d = FireLag.Behind(new Vector3(0, 0, 0), new Vector3(40, 0, 0), Vector3.Zero, 1.2f, 3f);
        Assert.Equal(3f, d.Length(), 3);
    }
}
