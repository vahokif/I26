using Xunit;

namespace I76.Net.Tests;

/// <summary>The co-op CB key: a tap asks for a poem and sends no voice, a hold talks from the threshold; nothing to talk with, a press asks.</summary>
public class CbKeyTests
{
    private static List<CbKey.Step> Run(CbKey k, bool canTalk, params (double T, bool Down)[] frames) => [.. frames.Select(f => k.Frame(f.Down, f.T, canTalk))];

    [Fact]
    public void ATapAsksForAPoemOnRelease_AndNeverTalks()
    {
        var s = Run(new CbKey(), true, (0, false), (1.00, true), (1.10, true), (1.20, false), (1.30, false));
        Assert.True(s[1].Pressed && s[1].Early && !s[1].Poem);
        Assert.True(s[2].Early);
        Assert.True(s[3].Poem);
        Assert.Equal(1, s.Count(x => x.Poem));
        Assert.DoesNotContain(s, x => x.Talk);
    }

    [Fact]
    public void AHoldTalksFromTheThreshold_AndAsksForNothing()
    {
        var s = Run(new CbKey(), true, (1.00, true), (1.20, true), (1.00 + CbKey.TapSeconds, true), (2.0, true), (2.1, false));
        Assert.True(s[0].Early && s[1].Early && !s[0].Talk && !s[1].Talk);
        Assert.True(s[2].Talk && s[3].Talk && !s[4].Talk);
        Assert.DoesNotContain(s, x => x.Poem);
    }

    [Fact]
    public void WithNothingToTalkWith_EveryPressAsksAtOnce_AndAHoldDoesNotTalk()
    {
        var k = new CbKey();
        var s = Run(k, false, (1.0, true), (1.1, true), (2.0, true), (2.1, false), (3.0, true), (3.05, false));
        Assert.True(s[0].Poem && !s[0].Pressed);
        Assert.Equal(2, s.Count(x => x.Poem));
        Assert.DoesNotContain(s, x => x.Talk || x.Early);
    }

    [Fact]
    public void ARecordedLineOverTheRadio_IsAtTheVoiceRate_WithTheSquelchAtBothEnds_AndBandLimited()
    {
        const int rate = 22050;
        var tone = new float[rate];                                         // 1 s of 100 Hz, below the radio's band
        for (int i = 0; i < tone.Length; i++) tone[i] = 0.5f * MathF.Sin(2 * MathF.PI * 100 * i / rate);
        var o = RadioVoice.Broadcast(tone, rate);
        double seconds = o.Length / (double)VoiceWire.SampleRate;
        Assert.InRange(seconds, 1.15, 1.3);                                 // the line, a 70 ms burst before and a 140 ms tail after
        int open = (int)(VoiceWire.SampleRate * 0.07);
        var body = o.AsSpan(open + 800, VoiceWire.SampleRate / 2);
        double rms = 0;
        foreach (float v in body) rms += v * v;
        rms = Math.Sqrt(rms / body.Length);
        Assert.True(rms < 0.1, $"100 Hz came through at {rms:0.000} rms");
    }
}
