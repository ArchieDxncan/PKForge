using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

public sealed class SoundCuesTests
{
    [Fact]
    public void EachCueAnswersToItsPlainNameFirstThenTheGamesSound()
    {
        Assert.Equal("cursor-move", SoundCues.PlainName(SoundCue.CursorMove));
        Assert.Equal(["cursor-move", "SEQ_SE_SELECT1"], SoundCues.NamesFor(SoundCue.CursorMove));
        Assert.Equal(["mode-change", "SEQ_SE_SYS_91"], SoundCues.NamesFor(SoundCue.ModeChange));
        Assert.Equal(["back", "SEQ_SE_SYS_91"], SoundCues.NamesFor(SoundCue.Back));
        Assert.Equal(["text-next", "SEQ_SE_MESSAGE"], SoundCues.NamesFor(SoundCue.TextNext));
        Assert.Equal(["box-change", "SEQ_SE_SELECT1"], SoundCues.NamesFor(SoundCue.BoxChange));
        Assert.Equal(["error", "SEQ_SE_BEEP", "SEQ_SE_MESSAGE"], SoundCues.NamesFor(SoundCue.Error));
        Assert.True(SoundCues.IsKnown("SEQ_SE_SAVE.wav"));
        Assert.True(SoundCues.IsKnown("seq_se_lvup.WAV"));
        Assert.True(SoundCues.IsKnown("pick-up.wav"));
        Assert.False(SoundCues.IsKnown("SEQ_SE_SOMETHING_ELSE.wav"));
    }

    [Fact]
    public void APreparedClipLosesItsLeadingSilenceAndIsResampledTo48kHz()
    {
        // 65,456 Hz stereo: 0.1 s of silence, then 0.2 s of a square wave.
        const int rate = 65_456;
        var silent = rate / 10;
        var loud = rate / 5;
        var samples = new short[(silent + loud) * 2];
        for (var i = 0; i < loud; i++)
        {
            var v = (short)((i / 50 % 2 == 0) ? 12_000 : -12_000);
            samples[(silent + i) * 2] = v;
            samples[(silent + i) * 2 + 1] = v;
        }
        var prepared = WavClip.Prepare(WavClip.Write(2, rate, samples));

        Assert.True(WavClip.TryRead(prepared, out var channels, out var outRate, out var outSamples));
        Assert.Equal((2, WavClip.TargetRate), (channels, outRate));
        var frames = outSamples.Length / 2;
        Assert.InRange(frames, WavClip.TargetRate / 5 - 2, WavClip.TargetRate / 5 + 2); // only the sound, at 48 kHz
        Assert.Equal(12_000, Math.Abs((int)outSamples[0])); // it starts at once
    }

    [Fact]
    public void AnythingButA16BitPcmWavIsKeptAsItWas()
    {
        var notWav = new byte[] { 1, 2, 3, 4, 5 };
        Assert.Same(notWav, WavClip.Prepare(notWav));
    }
}
