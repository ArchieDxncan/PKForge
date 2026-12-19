using PKForge.Domain;

namespace PKForge.App.Services;

/// <summary>
/// The trade's music, while the trade scene plays: the player's own music fades out where it is, the trade music
/// (<c>Resources/Sounds/trade-music.m4a</c>) fades in and loops, a chime rings as what came over shows in colour,
/// and when the scene ends the trade music fades out as the player's music fades back in from its place.
/// </summary>
public sealed class TradeMusic
{
    private const string Asset = "trade-music.m4a";
    private const int FadeSteps = 12, FadeStepMs = 40;
    private const float Gain = 0.64f;

    private readonly CancellationTokenSource _ended = new();
    private AudioVoice? _voice;

    private static MusicPlayer? Music =>
        IPlatformApplication.Current?.Services.GetService<IMusicPlayer>() as MusicPlayer;

    private TradeMusic() { }

    /// <summary>Sets the player's music aside and starts the trade music.</summary>
    public static TradeMusic Begin()
    {
        var music = new TradeMusic();
        Music?.SetAside(true);
        _ = music.StartAsync();
        return music;
    }

    /// <summary>What came over shows <paramref name="after"/> from now: the chime rings then, over the music.</summary>
    public void RevealAfter(TimeSpan after) => _ = Task.Run(async () =>
    {
        try
        {
            if (after > TimeSpan.Zero) await Task.Delay(after, _ended.Token);
            TradeSound.PlayEffect(TradeCue.Chime);
        }
        catch (OperationCanceledException)
        {
            // The scene ended first.
        }
    });

    /// <summary>The scene ended: the trade music fades out and the player's music comes back.</summary>
    public void End()
    {
        if (_ended.IsCancellationRequested) return;
        _ended.Cancel();
        _ = FadeOutAsync();
        Music?.SetAside(false);
    }

    private async Task StartAsync()
    {
        try
        {
            var path = await Task.Run(CopyAsync);
            if (_ended.IsCancellationRequested) return;
            var voice = AudioVoice.Open(path, music: false);
            voice.SetVolume(0);
            // It loops for as long as the scene needs it.
            voice.Completed += () =>
            {
                if (_voice != voice) return;
                voice.SeekTo(0);
                voice.Start();
            };
            voice.Failed += message => AppLog.Warn("sound", $"The trade music stopped: {message}");
            _voice = voice;
            voice.Start();
            for (var step = 1; step <= FadeSteps && _voice == voice; step++)
            {
                await Task.Delay(FadeStepMs);
                if (_voice == voice) voice.SetVolume(Gain * step / FadeSteps);
            }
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
        _voice = null;
        for (var step = FadeSteps - 1; step >= 0; step--)
        {
            voice.SetVolume(Gain * step / FadeSteps);
            await Task.Delay(FadeStepMs);
        }
        voice.Stop();
        voice.Release();
    }

    /// <summary>A player cannot read the app package's compressed assets: the music plays from a copy in the cache.</summary>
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
