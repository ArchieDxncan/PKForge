namespace PKForge.Domain;

/// <summary>Every moment the app makes a sound for.</summary>
public enum SoundCue
{
    /// <summary>The cursor moves in a box or a menu.</summary>
    CursorMove,
    /// <summary>A menu choice is confirmed (A).</summary>
    Confirm,
    /// <summary>Back out of something (B), the summary closing included.</summary>
    Back,
    /// <summary>Text moves on: a message or question answered with A, or its next page.</summary>
    TextNext,
    /// <summary>The storage screen's cursor mode changes (LT/RT).</summary>
    ModeChange,
    /// <summary>A menu or question opens.</summary>
    MenuOpen,
    /// <summary>Another box, or Box Spaces.</summary>
    BoxChange,
    /// <summary>A Pokémon (or a group) is picked up.</summary>
    PickUp,
    /// <summary>What is held is put down, moved or swapped.</summary>
    PutDown,
    /// <summary>The storage screen opens (the games' PC turning on).</summary>
    StorageEnter,
    /// <summary>The storage screen closes.</summary>
    StorageLeave,
    /// <summary>A save is written by a transfer (kept for moments other than putting a Pokémon down,
    /// which always sounds the same wherever it lands).</summary>
    Transfer,
    /// <summary>A Pokémon grows: an update from HOME, an evolution.</summary>
    LevelUp,
    /// <summary>A Pokémon is released.</summary>
    Release,
    /// <summary>Something cannot be done.</summary>
    Error,
}

/// <summary>
/// The sound pack's files: which file names each <see cref="SoundCue"/> answers to, in order of
/// preference. A plain name (<c>confirm.wav</c>) always wins, so a pack can override one sound;
/// after it come the Pokémon DS games' own names, which the sounds were chosen from. A cue whose
/// files are all missing is silent.
/// </summary>
public static class SoundCues
{
    private static readonly Dictionary<SoundCue, string[]> Files = new()
    {
        [SoundCue.CursorMove] = ["SEQ_SE_SELECT1"],
        [SoundCue.Confirm] = ["SEQ_SE_SELECT1"],
        [SoundCue.Back] = ["SEQ_SE_SYS_91"],
        [SoundCue.TextNext] = ["SEQ_SE_MESSAGE"],
        [SoundCue.ModeChange] = ["SEQ_SE_SYS_91"],
        [SoundCue.MenuOpen] = ["SEQ_SE_OPEN1"],
        [SoundCue.BoxChange] = ["SEQ_SE_SELECT1"],
        [SoundCue.PickUp] = ["SEQ_SE_DECIDE5"],
        [SoundCue.PutDown] = ["SEQ_SE_DECIDE4"],
        [SoundCue.StorageEnter] = ["SEQ_SE_PC_LOGIN"],
        [SoundCue.StorageLeave] = ["SEQ_SE_PC_LOGOFF"],
        [SoundCue.Transfer] = ["SEQ_SE_SAVE"],
        [SoundCue.LevelUp] = ["SEQ_SE_LVUP"],
        [SoundCue.Release] = ["SEQ_SE_PC_LOGOFF"],
        // Until the pack has an error beep, the short message blip stands in.
        [SoundCue.Error] = ["SEQ_SE_BEEP", "SEQ_SE_MESSAGE"],
    };

    /// <summary>The cue's own file name: the lowercase, dash-separated cue (<c>cursor-move</c>).</summary>
    public static string PlainName(SoundCue cue) =>
        string.Concat(cue.ToString().Select((c, i) => char.IsUpper(c) && i > 0 ? "-" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    /// <summary>The file names (without extension) <paramref name="cue"/> answers to, best first.</summary>
    public static IReadOnlyList<string> NamesFor(SoundCue cue) => [PlainName(cue), .. Files[cue]];

    /// <summary>True when a file of this name (extension ignored) is a sound some cue uses.</summary>
    public static bool IsKnown(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        return Enum.GetValues<SoundCue>().Any(cue => NamesFor(cue).Contains(name, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Readies a sound for instant play: a 16-bit PCM WAV loses the silence before it starts and is
/// resampled to 48 kHz (the Pokémon DS rips are 65,456 Hz, which not every device mixes without
/// a delay). Anything else is kept exactly as it was.
/// </summary>
public static class WavClip
{
    public const int TargetRate = 48_000;

    /// <summary>The prepared WAV, or <paramref name="wav"/> itself when it is not 16-bit PCM.</summary>
    public static byte[] Prepare(byte[] wav)
    {
        if (!TryRead(wav, out var channels, out var rate, out var samples)) return wav;
        var frames = samples.Length / channels;
        if (frames == 0) return wav;

        // The first frame louder than 3% of the peak: the sound starts there.
        var peak = 1;
        foreach (var s in samples) peak = Math.Max(peak, Math.Abs((int)s));
        var threshold = peak * 3 / 100;
        var first = 0;
        while (first < frames - 1 && Enumerable.Range(0, channels).All(c => Math.Abs((int)samples[first * channels + c]) <= threshold))
            first++;

        // Linear resampling from the first audible frame.
        var length = frames - first;
        var outFrames = rate == TargetRate ? length : (int)((long)length * TargetRate / rate);
        var output = new short[outFrames * channels];
        for (var i = 0; i < outFrames; i++)
        {
            var at = rate == TargetRate ? i : (double)i * rate / TargetRate;
            var j = (int)at;
            var t = at - j;
            for (var c = 0; c < channels; c++)
            {
                var a = samples[(first + Math.Min(j, length - 1)) * channels + c];
                var b = samples[(first + Math.Min(j + 1, length - 1)) * channels + c];
                output[i * channels + c] = (short)Math.Round(a + (b - a) * t);
            }
        }
        return Write(channels, TargetRate, output);
    }

    /// <summary>Reads a 16-bit PCM WAV's channels, sample rate and interleaved samples.</summary>
    public static bool TryRead(byte[] wav, out int channels, out int rate, out short[] samples)
    {
        channels = rate = 0;
        samples = [];
        if (wav.Length < 44 || !wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(8, 4).SequenceEqual("WAVE"u8)) return false;
        var bits = 0;
        var format = 0;
        var at = 12;
        while (at + 8 <= wav.Length)
        {
            var id = wav.AsSpan(at, 4);
            var size = BitConverter.ToInt32(wav, at + 4);
            var body = at + 8;
            if (size < 0 || body + size > wav.Length) size = wav.Length - body;
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                format = BitConverter.ToUInt16(wav, body);
                channels = BitConverter.ToUInt16(wav, body + 2);
                rate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToUInt16(wav, body + 14);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (format != 1 || bits != 16 || channels is < 1 or > 2 || rate <= 0) return false;
                samples = new short[size / 2];
                Buffer.BlockCopy(wav, body, samples, 0, samples.Length * 2);
                return true;
            }
            at = body + size + (size & 1);
        }
        return false;
    }

    /// <summary>A 16-bit PCM WAV of interleaved samples.</summary>
    public static byte[] Write(int channels, int rate, short[] samples)
    {
        var data = samples.Length * 2;
        var bytes = new byte[44 + data];
        void Text(int at, string text) { for (var i = 0; i < 4; i++) bytes[at + i] = (byte)text[i]; }
        Text(0, "RIFF");
        BitConverter.GetBytes(36 + data).CopyTo(bytes, 4);
        Text(8, "WAVE");
        Text(12, "fmt ");
        BitConverter.GetBytes(16).CopyTo(bytes, 16);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 20);
        BitConverter.GetBytes((short)channels).CopyTo(bytes, 22);
        BitConverter.GetBytes(rate).CopyTo(bytes, 24);
        BitConverter.GetBytes(rate * channels * 2).CopyTo(bytes, 28);
        BitConverter.GetBytes((short)(channels * 2)).CopyTo(bytes, 32);
        BitConverter.GetBytes((short)16).CopyTo(bytes, 34);
        Text(36, "data");
        BitConverter.GetBytes(data).CopyTo(bytes, 40);
        Buffer.BlockCopy(samples, 0, bytes, 44, data);
        return bytes;
    }
}
