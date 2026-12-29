using I76.Game.Ui;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The modern look's drawn gunsight ring in the light where it stands (<see cref="RingLight"/>, reticle_lit.gdshader): its level from the
/// probe's two sun readings and the sky's fill, held to the numbers the probe gave on M01 (I76_RING_LIGHT_LOG, the Piranha parked):
/// the open desert at noon (sun 0.8442 per unit albedo, sky 0.2657), the same under a full flat overcast (cloud shadow 0.5: 0.4221),
/// a mesa's shadow at noon (0 of 0.7017, the car on a slope) and at 17:00 (0 of 0.2769), and a night (23:00).
/// </summary>
public class RingLightTests
{
    private const float Sky = 0.2657f;

    private static string Repo(params string[] path)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine([dir, .. path]))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!, .. path]));
    }

    [Fact]
    public void InTheSunTheRingIsItsPalettesColour()
    {
        Assert.Equal(1f, RingLight.Level(0.8442f, 0.8442f, Sky, night: false), 4);
        // the shadow map's edge filtering a hair under the open sun (0.8413 of 0.8442) is still the palette's colour, near enough
        Assert.True(RingLight.Level(0.8413f, 0.8442f, Sky, night: false) > 0.997f);
    }

    [Fact]
    public void AShadowLeavesTheSkysShare()
    {
        // a mesa's shadow: the sky's light alone, as a share of the sun's and the sky's in the open
        Assert.Equal(0.2657f / (0.7017f + 0.2657f), RingLight.Level(0f, 0.7017f, Sky, night: false), 4);   // noon: 0.275
        Assert.Equal(0.2657f / (0.2769f + 0.2657f), RingLight.Level(0f, 0.2769f, Sky, night: false), 4);   // 17:00, a low sun: 0.490
        // a cloud overhead takes half the sun (the cloud shadow's strength): 0.620
        Assert.Equal((0.4221f + 0.2657f) / (0.8442f + 0.2657f), RingLight.Level(0.4221f, 0.8442f, Sky, night: false), 4);
    }

    [Fact]
    public void ByNightTheRingKeepsTheFloor()
    {
        // whatever the probe reads under the moon, and whatever the night's sky fill says (11, set for the shade's depth, not a light level)
        Assert.Equal(RingLight.Floor, RingLight.Level(0.0366f, 0.0379f, 11.0719f, night: true));
        Assert.Equal(RingLight.Floor, RingLight.Level(0f, 0.0379f, 11.0719f, night: true));
    }

    [Fact]
    public void NeverUnderTheFloorNorOverOne()
    {
        Assert.Equal(RingLight.Floor, RingLight.Level(0f, 1f, 0f, night: false));      // no sky fill, the sun shadowed: the floor, not black
        Assert.Equal(RingLight.Floor, RingLight.Level(0f, 0f, 0f, night: false));      // no light at all
        Assert.Equal(RingLight.Floor, RingLight.Level(-1f, -1f, -1f, night: false));   // nonsense in: the floor
        Assert.Equal(1f, RingLight.Level(2f, 1f, Sky, night: false));                  // more sun at the ring than in the open (filtering): 1
        Assert.True(RingLight.Floor is > 0f and < 0.5f);
    }

    [Fact]
    public void TheLevelRisesWithTheSunAtTheRing()
    {
        float last = 0f;
        for (int i = 0; i <= 20; i++)
        {
            float k = RingLight.Level(0.8442f * i / 20f, 0.8442f, Sky, night: false);
            Assert.True(k >= last, $"{k} after {last} at {i}");
            last = k;
        }
        Assert.Equal(1f, last, 4);
    }

    /// <summary>The shaders carry RingLight's numbers: the ring's floor and the probe's scale, written once in each.</summary>
    [Fact]
    public void TheShadersCarryTheSameNumbers()
    {
        var ring = Repo("game", "Shaders", "reticle_lit.gdshader");
        var probe = Repo("game", "Shaders", "ring_light_probe.gdshader");
        string scale = $"const float PROBE_SCALE = {RingLight.ProbeScale.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)};";
        Assert.Contains(scale, ring);
        Assert.Contains(scale, probe);
        Assert.Contains($"uniform float light_floor = {RingLight.Floor.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture)};", ring);
        // by night the floor, by day the share held to the floor and 1
        Assert.Contains("if (i76_night) return light_floor;", ring);
        Assert.Contains("return clamp(share, light_floor, 1.0);", ring);
    }
}
