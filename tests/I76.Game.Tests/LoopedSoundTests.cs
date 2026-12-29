using I76.Game.Assets;
using Xunit;

namespace I76.Game.Tests;

/// <summary>A looped sound's samples as the engine plays them round (AudioBank.Looped).</summary>
public class LoopedSoundTests
{
    /// <summary>The frames the engine plays: on past LoopEnd by one, then back by the loop's length (AudioStreamPlaybackWAV::mix, forward loop).</summary>
    private static List<int> Played(int loopEnd, int count)
    {
        var r = new List<int>();
        for (int at = 0; r.Count < count;)
        {
            if (at >= loopEnd && at > loopEnd) at -= loopEnd;
            r.Add(at++);
        }
        return r;
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 5)]
    [InlineData(4, 7)]
    public void EveryRoundPlaysTheFilesFramesAndNothingElse(int frame, int frames)
    {
        var file = Enumerable.Range(0, frame * frames).Select(i => (byte)(i + 1)).ToArray();
        var d = AudioBank.Looped(file, frame);
        int n = 0;
        foreach (int at in Played(frames, frames * 4))
        {
            Assert.InRange(at, 0, d.Length / frame - 1);   // nothing from behind the data
            Assert.Equal(file[n++ % frames * frame], d[at * frame]);
        }
    }

    [Fact]
    public void APartFrameAtTheEndIsLeftOutAndNothingStaysNothing()
    {
        Assert.Equal([1, 2, 3, 4, 1, 2], AudioBank.Looped([1, 2, 3, 4, 5], 2));
        Assert.Empty(AudioBank.Looped([], 2));
    }
}
