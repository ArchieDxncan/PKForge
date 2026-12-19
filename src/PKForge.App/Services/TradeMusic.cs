namespace PKForge.App.Services;

/// <summary>
/// The trade's music, while the trade scene plays: the player's own music fades out (keeping its place), the trade
/// music fades in and loops, and when the scene ends it fades out as the player's music fades back in. The track is
/// the app's own <c>Resources/Sounds/trade-music.m4a</c>; until it is there, the trade only sets the music aside.
/// </summary>
public sealed class TradeMusic
{
    /// <summary>The track in the app package.</summary>
    public const string Asset = "trade-music.m4a";

    private const int FadeSteps = 12, FadeStepMs = 50;
    private const float Gain = 0.7f;

    private AudioVoice? _voice;
    private bool _ended;

    private static MusicPlayer? Music =>
        IPlatformApplication.Current?.Services.GetService<Domain.IMusicPlayer>() as MusicPlayer;

    /// <summary>Sets the player's music aside and starts the trade music, fading it in.</summary>
    public static TradeMusic Begin()
    {
        var music = new TradeMusic();
        Music?.SetAside(true);
        _ = music.StartAsync();
        return music;
    }

    /// <summary>Fades the trade music out and brings the player's music back.</summary>
    public void End()
    {
        if (_ended) return;
        _ended = true;
        Music?.SetAside(false);
        _ = FadeOutAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            var path = await Task.Run(CopyAsync);
            if (_ended) return;
            var voice = AudioVoice.Open(path, music: true);
            voice.SetVolume(0);
            // Loops for as long as the scene holds.
            voice.Completed += () =>
            {
                if (_voice != voice) return;
                voice.SeekTo(0);
                voice.Start();
            };
            voice.Failed += message => AppLog.Warn("sound", $"The trade music stopped: {message}");
            _voice = voice;
            voice.Start();
            for (var step = 1; step <= FadeSteps && !_ended; step++)
            {
                await Task.Delay(FadeStepMs);
                if (!_ended) voice.SetVolume(Gain * step / FadeSteps);
            }
        }
        catch (FileNotFoundException)
        {
            // No trade music yet: the scene plays with its sounds alone.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException
#if ANDROID
            or Java.Lang.Exception
#endif
            )
        {
            AppLog.Warn("sound", $"The trade music could not play: {error.Message}");
        }
    }

    private async Task FadeOutAsync()
    {
        if (_voice is not { } voice) return;
        for (var step = FadeSteps - 1; step >= 0; step--)
        {
            voice.SetVolume(Gain * step / FadeSteps);
            await Task.Delay(FadeStepMs);
        }
        _voice = null;
        voice.Stop();
        voice.Release();
    }

    /// <summary>A player cannot read the app package's compressed assets: the track plays from a copy in the cache.</summary>
    private static async Task<string> CopyAsync()
    {
        var path = Path.Combine(FileSystem.CacheDirectory, Asset);
        if (File.Exists(path)) return path;
        await using var asset = await FileSystem.OpenAppPackageFileAsync("sounds/" + Asset);
        var partial = path + ".part";
        await using (var file = File.Create(partial)) await asset.CopyToAsync(file);
        File.Move(partial, path, overwrite: true);
        return path;
    }
}
