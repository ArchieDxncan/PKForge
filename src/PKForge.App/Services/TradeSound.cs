using PKForge.Domain;

namespace PKForge.App.Services;

/// <summary>
/// The trade scene's sounds (<see cref="TradeCue"/>): the two Pokémon's own cries, and effects made by
/// <see cref="TradeSounds"/> (a sound pack's <c>trade-*.wav</c> plays instead when it has one). They follow the
/// Sound effects setting and volume, and the cries the Cries setting.
/// </summary>
public static class TradeSound
{
    private static readonly Dictionary<TradeCue, string> Paths = [];

    /// <summary>Makes the effects' files ahead of the scene, so the first one plays at once.</summary>
    public static Task WarmAsync() => Task.Run(() =>
    {
        foreach (var cue in TradeSounds.Made) _ = PathOf(cue);
    });

    /// <summary>Plays <paramref name="cue"/>: a cry for <paramref name="sent"/> or <paramref name="got"/>, else its effect.</summary>
    public static void Play(TradeCue cue, BankEntryInfo sent, BankEntryInfo got)
    {
        try
        {
            if (cue is TradeCue.SentCry or TradeCue.GotCry)
            {
                var mon = cue == TradeCue.SentCry ? sent : got;
                IPlatformApplication.Current?.Services.GetService<CryService>()?.Play(mon.Species, mon.Form, 0);
                return;
            }
            if (PathOf(cue) is { } path) SoundEffects.PlayFile(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // A sound must never break the scene it goes with.
            AppLog.Warn("sound", $"The trade's {cue} sound did not play: {error.Message}");
        }
    }

    /// <summary>Plays one of the made effects (the chime and fanfare, from <see cref="SceneMusic"/>), on the main thread.</summary>
    public static void PlayEffect(TradeCue cue) => MainThread.BeginInvokeOnMainThread(() =>
    {
        try
        {
            if (PathOf(cue) is { } path) SoundEffects.PlayFile(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("sound", $"The {cue} sound did not play: {error.Message}");
        }
    });

    private static string? PathOf(TradeCue cue)
    {
        lock (Paths)
        {
            if (Paths.TryGetValue(cue, out var known)) return known;
            var name = TradeSounds.FileName(cue) + ".wav";
            var pack = Path.Combine(SoundEffects.Folder, name);
            string path;
            if (File.Exists(pack)) path = pack;
            else
            {
                var folder = Path.Combine(FileSystem.CacheDirectory, "trade-sounds");
                Directory.CreateDirectory(folder);
                path = Path.Combine(folder, name);
                // Made afresh each run: a change to a sound is heard after an update.
                File.WriteAllBytes(path, TradeSounds.Wav(cue));
            }
            Paths[cue] = path;
            return path;
        }
    }
}
