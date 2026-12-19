namespace PKForge.Domain;

/// <summary>The moments of the trade scene that make a sound.</summary>
public enum TradeCue
{
    /// <summary>The Pokémon sent away cries as it stands on the stage.</summary>
    SentCry,
    /// <summary>It is called back into its ball, as light.</summary>
    Recall,
    /// <summary>A ball rocks.</summary>
    Rock,
    /// <summary>The ball shoots up out of the scene.</summary>
    Rise,
    /// <summary>The link cables open.</summary>
    Link,
    /// <summary>The two balls rush past each other on their cables.</summary>
    Pass,
    /// <summary>The ball that came over drops in from above.</summary>
    Fall,
    /// <summary>It lands, and bounces.</summary>
    Land,
    /// <summary>The ball opens in a burst of light.</summary>
    Open,
    /// <summary>What came over cries as it shows in colour.</summary>
    GotCry,
    /// <summary>A sparkle over it.</summary>
    Sparkle,
    /// <summary>The new Pokémon shows (evolved, or come over in a trade): a ringing chime as the music stops.</summary>
    Chime,
    /// <summary>The short fanfare after the chime, under the line that says what happened.</summary>
    Fanfare,
}

/// <summary>
/// The trade scene's sound effects, made here rather than ripped: short chiptune-like sweeps, clicks and chimes in
/// the spirit of the handheld games' trade, written as 16-bit mono WAVs at <see cref="WavClip.TargetRate"/>, ready
/// to play at once. A sound pack can replace any of them with a file named <see cref="FileName"/>.
/// </summary>
public static class TradeSounds
{
    private const int Rate = WavClip.TargetRate;

    /// <summary>The cues that are sounds made here (the two cries are the Pokémon's own).</summary>
    public static IReadOnlyList<TradeCue> Made { get; } =
        [.. Enum.GetValues<TradeCue>().Where(c => c is not TradeCue.SentCry and not TradeCue.GotCry)];

    /// <summary>The sound pack's name for a cue's file, without extension: <c>trade-pass</c>.</summary>
    public static string FileName(TradeCue cue) => "trade-" + cue.ToString().ToLowerInvariant();

    /// <summary>The cue's sound as a WAV file's bytes.</summary>
    public static byte[] Wav(TradeCue cue)
    {
        var samples = cue switch
        {
            // Down from high to low, wavering, as the Pokémon goes into its ball as light.
            TradeCue.Recall => Sweep(0.42, 1900, 260, Wave.Square, 0.30, tremolo: 22),
            // A small dry click with a touch of pitch.
            TradeCue.Rock => Mix(Noise(0.03, 0.35, decay: 90), Sweep(0.05, 1100, 900, Wave.Square, 0.18, decay: 60)),
            // Up and away, swelling.
            TradeCue.Rise => Sweep(0.5, 280, 2200, Wave.Square, 0.28, swell: true),
            // Two bright blips: the link is up.
            TradeCue.Link => Concat(Sweep(0.07, 1047, 1047, Wave.Square, 0.22), Silence(0.03), Sweep(0.1, 1568, 1568, Wave.Square, 0.22, decay: 18)),
            // A rush of air that rises and falls, its pitch dropping as the balls go past each other.
            TradeCue.Pass => Mix(Noise(0.8, 0.32, bell: true, smooth: 0.82), Sweep(0.8, 1500, 700, Wave.Triangle, 0.16, bell: true)),
            // Dropping in from above.
            TradeCue.Fall => Sweep(0.32, 1600, 500, Wave.Triangle, 0.22, decay: 4),
            // A soft thump with a click on top.
            TradeCue.Land => Mix(Sweep(0.14, 150, 55, Wave.Sine, 0.6, decay: 22), Noise(0.02, 0.25, decay: 140)),
            // A burst of light: a crack of noise and a quick rising arpeggio.
            TradeCue.Open => Mix(Noise(0.28, 0.4, decay: 14),
                Concat(Sweep(0.05, 1047, 1047, Wave.Square, 0.2), Sweep(0.05, 1319, 1319, Wave.Square, 0.2),
                    Sweep(0.05, 1568, 1568, Wave.Square, 0.2), Sweep(0.16, 2093, 2093, Wave.Square, 0.2, decay: 14))),
            // A high bell.
            TradeCue.Sparkle => Mix(Sweep(0.3, 2637, 2637, Wave.Sine, 0.22, decay: 13), Sweep(0.3, 3951, 3951, Wave.Sine, 0.12, decay: 18)),
            // Three bells ringing up, one after another, left to ring out.
            TradeCue.Chime => Mix(Bell(0, 1568, 0.3), Bell(0.09, 2093, 0.28), Bell(0.18, 2637, 0.26), Bell(0.27, 3136, 0.3, ring: 3.2)),
            TradeCue.Fanfare => Fanfare(),
            _ => throw new ArgumentOutOfRangeException(nameof(cue), cue, "A cry is the Pokémon's own."),
        };
        return WavClip.Write(1, Rate, Pcm(samples));
    }

    /// <summary>A bell: a sine and its octave, struck after <paramref name="delay"/> seconds and dying away.</summary>
    private static float[] Bell(double delay, double hz, double gain, double ring = 4.5) =>
        Concat(Silence(delay), Mix(Sweep(1.2, hz, hz, Wave.Sine, gain, decay: ring), Sweep(0.6, hz * 2, hz * 2, Wave.Sine, gain * 0.3, decay: ring * 2)));

    /// <summary>
    /// A short fanfare of its own (about two seconds): a rising call, an answer and a held last note with a little
    /// vibrato, a pulse-wave lead over a triangle bass, as a handheld would play it.
    /// </summary>
    private static float[] Fanfare()
    {
        const double beat = 0.13;
        // The lead: (note, beats); 0 is a rest.
        (double Hz, int Beats)[] lead =
        [
            (784, 1), (1047, 1), (1319, 1), (1568, 3), (0, 1),
            (1397, 1), (1319, 1), (1175, 1), (1319, 2), (1047, 1),
            (1175, 1), (1568, 1), (2093, 6),
        ];
        (double Hz, int Beats)[] bass =
        [
            (131, 3), (196, 3), (175, 3), (196, 3), (131, 2), (196, 2), (262, 6),
        ];
        return Mix(Line(lead, beat, Wave.Square, 0.16, vibratoLast: true), Line(bass, beat, Wave.Triangle, 0.3, vibratoLast: false));
    }

    private static float[] Line((double Hz, int Beats)[] notes, double beat, Wave wave, double gain, bool vibratoLast)
    {
        var parts = new List<float[]>();
        for (var i = 0; i < notes.Length; i++)
        {
            var (hz, beats) = notes[i];
            var seconds = beats * beat;
            if (hz <= 0) { parts.Add(Silence(seconds)); continue; }
            // Each note a touch short of its length, so they stay apart; the last one held and fading.
            var last = i == notes.Length - 1;
            var note = Sweep(seconds * (last ? 1 : 0.9), hz, hz, wave, gain, decay: last ? 1.6 : 2.5, tremolo: last && vibratoLast ? 6 : 0);
            parts.Add(note);
            if (!last) parts.Add(Silence(seconds * 0.1));
        }
        return Concat([.. parts]);
    }

    private enum Wave { Sine, Square, Triangle }

    /// <summary>A tone gliding from <paramref name="from"/> to <paramref name="to"/> Hz (exponentially), shaped by a
    /// decay (per second), a swell, a bell (up then down) or a tremolo (Hz), with a short fade at each end.</summary>
    private static float[] Sweep(double seconds, double from, double to, Wave wave, double gain, double decay = 0,
        bool swell = false, bool bell = false, double tremolo = 0)
    {
        var n = (int)(seconds * Rate);
        var output = new float[n];
        var phase = 0.0;
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)n;
            var hz = from * Math.Pow(to / from, t);
            phase += hz / Rate;
            var x = phase % 1.0;
            var v = wave switch
            {
                Wave.Square => x < 0.5 ? 1.0 : -1.0,
                Wave.Triangle => 4 * Math.Abs(x - 0.5) - 1,
                _ => Math.Sin(2 * Math.PI * x),
            };
            var envelope = Envelope(i, n, decay, swell, bell);
            if (tremolo > 0) envelope *= 0.65 + 0.35 * Math.Sin(2 * Math.PI * tremolo * i / Rate);
            output[i] = (float)(v * gain * envelope);
        }
        return output;
    }

    /// <summary>White noise (smoothed: darker), shaped as <see cref="Sweep"/> is. Seeded, so a sound is the same every time.</summary>
    private static float[] Noise(double seconds, double gain, double decay = 0, bool bell = false, double smooth = 0)
    {
        var n = (int)(seconds * Rate);
        var output = new float[n];
        var random = new Random(7);
        var last = 0.0;
        for (var i = 0; i < n; i++)
        {
            last = smooth * last + (1 - smooth) * (random.NextDouble() * 2 - 1);
            output[i] = (float)(last * gain * Envelope(i, n, decay, false, bell) * (smooth > 0 ? 1 / (1 - smooth) * 0.35 : 1));
        }
        return output;
    }

    private static double Envelope(int i, int n, double decay, bool swell, bool bell)
    {
        var t = i / (double)n;
        var e = decay > 0 ? Math.Exp(-decay * i / Rate) : 1.0;
        if (swell) e *= 0.3 + 0.7 * t;
        if (bell) e *= Math.Sin(Math.PI * t);
        // Five milliseconds in and out, so no sound starts or stops with a click.
        var edge = Rate * 0.005;
        return e * Math.Min(1, Math.Min(i / edge, (n - 1 - i) / edge));
    }

    private static float[] Silence(double seconds) => new float[(int)(seconds * Rate)];

    private static float[] Concat(params float[][] parts) => [.. parts.SelectMany(p => p)];

    private static float[] Mix(params float[][] parts)
    {
        var output = new float[parts.Max(p => p.Length)];
        foreach (var part in parts)
            for (var i = 0; i < part.Length; i++) output[i] += part[i];
        return output;
    }

    private static short[] Pcm(float[] samples) =>
        [.. samples.Select(v => (short)Math.Round(Math.Clamp(v, -1f, 1f) * short.MaxValue))];
}
