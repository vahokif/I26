using I76.Formats.Input;
using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>Audio Control's Output and LFE Level (the bass shaker's rows): off unless the player chose, and where the rows sit.</summary>
public class LfeRowsTests
{
    [Fact]
    public void ANewPlayerHasNoShakerSignal()
    {
        var s = new ShellSettings();
        Assert.Equal(AudioOutput.Stereo, s.Output);
        Assert.Equal(0, s.LfeLevel);
        Assert.False(AudioOutputs.Tactile(s.LfeLevel));
        Assert.Equal(TactileSources.Defaults(), s.LfeSources);
        Assert.Equal("", s.TactileEq);
        Assert.Equal(AudioOutputs.DefaultCrossover, s.Crossover);
    }

    [Fact]
    public void TheRowsAreOutputTheMicrophoneTheLevelAndThePacksSwitch()
    {
        Assert.Equal([AudioControlRows.Output, AudioControlRows.Mic, AudioControlRows.Lfe], AudioControlRows.Labels(pack: false));
        Assert.Equal("Output", AudioControlRows.Output);
        Assert.Equal("LFE Level", AudioControlRows.Lfe);
        // the box under the sheet's rows: the level alone on HiFi Audio's line, or three lines closed up above Done's (438)
        Assert.Equal([400], AudioControlRows.BoxY(pack: false));
        Assert.Equal(3, AudioControlRows.BoxY(pack: true).Length);
        Assert.All(AudioControlRows.BoxY(pack: true), y => Assert.InRange(y, 385, 425));
    }

    [Fact]
    public void TheLevelStepsFromNoneToTwiceAndBack()
    {
        Assert.Equal(0, AudioOutputs.Levels[0]);
        Assert.Equal(200, AudioOutputs.Levels[^1]);
        Assert.Equal(AudioOutputs.Levels.Length, AudioOutputs.LevelNames.Length);
        Assert.Equal(100, AudioOutputs.ClampLevel(104));
        Assert.Equal(0, AudioOutputs.ClampLevel(-5));
    }
}
