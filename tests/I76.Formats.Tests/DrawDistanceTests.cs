using I76.Formats.Imaging;
using I76.Formats.Mission;
using I76.Formats.Mission.Edit;
using Xunit;

namespace I76.Formats.Tests;

/// <summary>The Draw Distance setting (Graphic Detail): Far by default, the original's 600 m clip at Original.</summary>
public class DrawDistanceTests
{
    [Fact]
    public void AMissingOrUnknownValueIsFar()
    {
        Assert.Equal(DrawDistance.Far, DrawDistance.Parse(null));   // an old shell.cfg without the key
        Assert.Equal(DrawDistance.Far, DrawDistance.Parse(7));
        Assert.Equal(DrawDistance.Far, DrawDistance.Parse(-1));
    }

    [Theory]
    [InlineData(DrawDistance.Original)]
    [InlineData(DrawDistance.Far)]
    public void AChosenValueRoundTrips(int setting) => Assert.Equal(setting, DrawDistance.Parse(setting));

    [Fact]
    public void OriginalClipsAtTheEnginesSixHundred()
    {
        Assert.Equal(600f, DrawDistance.CameraFar(DrawDistance.Original));
        Assert.Equal(20000f, DrawDistance.CameraFar(DrawDistance.Far));
    }

    /// <summary>
    /// The 1997 look's far plane at Original is the map's own far clip, WRLD's Far Clip Dist (an int at +0x137; the original's world
    /// loader makes it the camera's far plane with Visibility Range on): 600 on every stock map, 300 to 800 in the community pack.
    /// The modern look keeps its 600 and its fade.
    /// </summary>
    [Fact]
    public void The1997LookClipsAtTheMapsFarClip()
    {
        Assert.Equal(600f, DrawDistance.MapClip(600));
        Assert.Equal(400f, DrawDistance.MapClip(400));        // the pack's btlgrot.cbt
        Assert.Equal(600f, DrawDistance.MapClip(null));       // no WRLD
        Assert.Equal(600f, DrawDistance.MapClip(0));
        Assert.Equal(DrawDistance.MinMapClip, DrawDistance.MapClip(20));
        Assert.Equal(DrawDistance.FarClip, DrawDistance.MapClip(1_000_000));
        Assert.Equal(400f, DrawDistance.CameraFar1997(DrawDistance.Original, 400));
        Assert.Equal(DrawDistance.FarClip, DrawDistance.CameraFar1997(DrawDistance.Far, 400));
        Assert.Equal(600f, DrawDistance.CameraFar(DrawDistance.Original));   // the modern look's, whatever the map's
    }

    /// <summary>A map's Far Clip Dist as the reader finds it: a new map's (the stock 600) and one set to 1500, a synthetic custom map.</summary>
    [Fact]
    public void AMapsFarClipIsReadFromItsWorld()
    {
        var p = MapProject.CreateBlank("farclip", "Far Clip");
        Assert.Equal(600, p.Mission.World!.Unk_0x137);
        BitConverter.TryWriteBytes(p.Mission.WorldPayload.AsSpan(0x137), 1500);
        var world = WorldSettings.Read(new MissionFile("farclip.cbt", p.Mission.Tree.ToBytes()))!;
        Assert.Equal(1500, world.Unk_0x137);
        Assert.Equal(1500f, DrawDistance.MapClip(world.Unk_0x137));
    }

    [Fact]
    public void TheModernFadeEndsInsideTheClip()
    {
        Assert.True(DrawDistance.ModernFog(DrawDistance.Original));
        Assert.False(DrawDistance.ModernFog(DrawDistance.Far));
        Assert.True(DrawDistance.FogBegin < DrawDistance.FogEnd && DrawDistance.FogEnd < DrawDistance.OriginalClip);
    }

    [Fact]
    public void ThePanelsAreDrawnOnlyAtOriginalAndOnlyWhenTheMissionHasThem()
    {
        Assert.True(DrawDistance.ModernPanels(DrawDistance.Original, true));
        Assert.False(DrawDistance.ModernPanels(DrawDistance.Original, false));   // n01: no panels, no white band
        Assert.False(DrawDistance.ModernPanels(DrawDistance.Far, true));
    }
}
