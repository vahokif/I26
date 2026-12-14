using I76.Game.Sim;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Tests;

/// <summary>
/// The burning car's rules without the engine (FireRules, FireSurface, FireStage): the zones' heat adds up to the car's; the
/// apparent wind is the wind less the car's motion, followed with a little drag; a temperature's colour; the hooks parse; the
/// chassis gives no hint of fire.
/// </summary>
[Collection("SmokeTune")]
public class FireModelTests
{
    [Fact]
    public void TheZonesHeatAddsUpToTheCars()
    {
        Assert.Equal(FireRules.CarPeakKw, FireRules.HeatKw(FireZone.All, 1f));
        Assert.Equal(500f, FireRules.HeatKw(FireZone.Engine, 1f));
        Assert.Equal(250f, FireRules.HeatKw(FireZone.Engine, 0.5f));
        // the light and the smoke's rise follow the heat: all of both at the peak, less for one zone
        Assert.Equal(1f, FireRules.Light(FireRules.CarPeakKw));
        Assert.Equal(0.25f, FireRules.Light(500f));
        Assert.Equal(1f, FireRules.Rise(FireRules.CarPeakKw), 4);
        Assert.InRange(FireRules.Rise(500f), 0.69f, 0.72f);
    }

    [Fact]
    public void TheApparentWindIsTheWindLessTheCarsMotion()
    {
        var wind = new V3(1.2f, 0f, 0f);
        // a parked car feels the wind; one driving with it at its speed feels none; one driving at 20 m/s feels 20 m/s from ahead
        Assert.Equal(wind, FireRules.Apparent(wind, V3.Zero));
        Assert.Equal(V3.Zero, FireRules.Apparent(wind, wind));
        Assert.Equal(new V3(0f, 0f, 20f), FireRules.Apparent(V3.Zero, new V3(0f, 0f, -20f)));
        // the drag: the felt wind follows a change over a quarter second, and gets there
        var felt = V3.Zero;
        felt = FireRules.Relax(felt, new V3(10f, 0f, 0f), FireRules.DragSeconds);
        Assert.Equal(6.32f, felt.X, 2);
        for (int i = 0; i < 200; i++) felt = FireRules.Relax(felt, new V3(10f, 0f, 0f), 1f / 60f);
        Assert.Equal(10f, felt.X, 2);
    }

    [Fact]
    public void ATemperaturesColourRunsBlackRedOrangeYellow()
    {
        Assert.Equal(V3.Zero, FireRules.Blackbody(0f));
        var red = FireRules.Blackbody(0.3f); var orange = FireRules.Blackbody(0.58f); var core = FireRules.Blackbody(1f);
        Assert.True(red.X > 5f * red.Y && red.Z < 0.02f);
        Assert.True(orange.X > orange.Y && orange.Y > orange.Z);
        Assert.True(core.X > 1f && core.Y > 1f && core.Z < core.Y, "over 1 in the core, never blue-white");
        for (float t = 0.02f; t <= 1f; t += 0.02f) Assert.True(FireRules.Blackbody(t).X >= FireRules.Blackbody(t - 0.02f).X);
    }

    [Fact]
    public void TheHooksParse()
    {
        var st = FireStage.Parse("0:wreck@3;2:ec;1:all:wreck@0.5;x;3@q");
        Assert.Equal([new FireStage(0, FireZone.All, true, 3f), new FireStage(2, FireZone.Engine | FireZone.Cabin, false, 2f), new FireStage(1, FireZone.All, true, 0.5f)], st);
        Assert.Empty(FireStage.Parse(null));
        Assert.Null(FireStage.Hold(null)); Assert.Equal(0.6f, FireStage.Hold("0.6")); Assert.Equal(1f, FireStage.Hold("7"));
        // the hull mask's two numbers: the level, and the bits with the half length in the fraction
        var (level, packed) = FireSurface.Mask(FireZone.Engine | FireZone.Under, 0.5f, 2.4f);
        Assert.Equal(0.5f, level);
        Assert.Equal(9, (int)MathF.Floor(packed));
        Assert.Equal(2.4f, (packed - 9f) * 8f, 3);
    }

    [Fact]
    public void TheChassisGivesNoHint()
    {
        Assert.Equal(0f, FireRules.Hint(SmokeSources.Kind.Chassis, 1f));
        Assert.Equal(1f, FireRules.Hint(SmokeSources.Kind.Oil, 1f));
    }
}
