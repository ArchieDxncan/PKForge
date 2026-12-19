using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

public sealed class TradeSoundsTests
{
    [Fact]
    public void Every_trade_sound_is_a_short_wav_that_is_heard()
    {
        foreach (var cue in TradeSounds.Made)
        {
            var wav = TradeSounds.Wav(cue);
            Assert.True(WavClip.TryRead(wav, out var channels, out var rate, out var samples), cue.ToString());
            Assert.Equal(1, channels);
            Assert.Equal(WavClip.TargetRate, rate);
            Assert.InRange(samples.Length / (double)rate, 0.02, 3.0);
            Assert.True(samples.Max(s => Math.Abs((int)s)) > 2000, $"{cue} is too quiet");
            // It starts and ends silent, so it never clicks.
            Assert.InRange(Math.Abs((int)samples[0]), 0, 50);
            Assert.InRange(Math.Abs((int)samples[^1]), 0, 50);
        }
        Assert.DoesNotContain(TradeCue.SentCry, TradeSounds.Made);
        Assert.Equal("trade-pass", TradeSounds.FileName(TradeCue.Pass));
    }
}
