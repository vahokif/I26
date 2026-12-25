using I76.Game.Sim;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Tests;

public class DeathBlastsTests
{
    [Fact]
    public void ADeathDrawsOneMoreFireballAndNoMore()
    {
        var b = new DeathBlasts();
        b.Start(100, new V3(10, 0, 10));
        int drawn = 0;
        // the wreck travels: each blast tells where it is
        for (int k = 1; k <= 25; k++) if (b.Drawn(100 + 0.4 * k, new V3(10 + 4 * k, 2, 10))) drawn++;
        Assert.Equal(DeathBlasts.Fireballs, drawn);
    }

    [Fact]
    public void ABlastFarFromAnyDeathIsDrawn()
    {
        var b = new DeathBlasts();
        b.Start(100, new V3(0, 0, 0));
        Assert.True(b.Drawn(101, new V3(500, 0, 0)));
        Assert.True(b.Drawn(130, new V3(1, 0, 0)));
    }

    [Fact]
    public void ABlastOnADeadCarIsThatCarsHoweverFarItsWreckHasGot()
    {
        // measured in play: a car died at z 50238 and its blasts 4 s later stood 230 units off; matched by place alone they were
        // all drawn (13 fireballs and dust bursts in 3.5 s)
        var b = new DeathBlasts();
        var car = new object();
        b.Start(100, new V3(1780, 100, 50238), car);
        Assert.True(b.Drawn(100.8, new V3(1784, 102, 50223), car));
        for (int k = 0; k < 20; k++) Assert.False(b.Drawn(104 + 0.3 * k, new V3(1813, 100, 50007 + k % 3), car));
        // another car's blast is its own
        Assert.True(b.Drawn(104, new V3(1813, 100, 50007), new object()));
    }

    [Fact]
    public void ADeadCarWhoseExplosionWasNotSeenStillDrawsOnlyItsFew()
    {
        var b = new DeathBlasts();
        var car = new object();
        int drawn = 0;
        for (int k = 0; k < 25; k++) if (b.Drawn(50 + 0.4 * k, new V3(5 * k, 0, 0), car)) drawn++;
        Assert.Equal(DeathBlasts.Fireballs, drawn);
        // a death known by its place takes the car's name with its first blast
        var c = new DeathBlasts();
        c.Start(10, new V3(0, 0, 0));
        Assert.True(c.Drawn(10.5, new V3(3, 0, 0), car));
        Assert.False(c.Drawn(11, new V3(400, 0, 0), car));
    }
}
