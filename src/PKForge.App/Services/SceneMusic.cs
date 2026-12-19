using PKForge.Domain;

namespace PKForge.App.Services;

/// <summary>
/// The evolution music under the evolution and trade scenes: the player's own music fades out where it is, the
/// evolution theme (<c>Resources/Sounds/evolution-music.m4a</c>) fades in and loops; as the new Pokémon shows it
/// stops and the chime and fanfare play (<see cref="TradeSounds"/>); when the scene ends the player's music fades
/// back in from its place. Follows the Evolution sound setting (<see cref="GameSound.Evolution"/>).
/// </summary>
public sealed class SceneMusic
{
    private const string Asset = "evolution-music.m4a";
    private const int FadeSteps = 12, FadeStepMs = 40;
    private const float Gain = 0.64f;
    /// <summary>From the chime to the fanfare.</summary>
    private static readonly TimeSpan FanfareAfter = TimeSpan.FromSeconds(0.55);

    private readonly CancellationTokenSource _ended = new();
    private AudioVoice? _voice;

    private static MusicPlayer? Music =>
        IPlatformApplication.Current?.Services.GetService<IMusicPlayer>() as MusicPlayer;

    private SceneMusic() { }

    /// <summary>Sets the player's music aside and starts the evolution theme; null when the Evolution sound is off.</summary>
    public static SceneMusic? Begin()
    {
        if (!GameSound.Evolution.IsOn) return null;
        var music = new SceneMusic();
        Music?.SetAside(true);
        _ = music.StartAsync();
        return music;
    }

    /// <summary>The new Pokémon shows <paramref name="after"/> from now: the theme stops then, for the chime and fanfare.</summary>
    public void RevealAfter(TimeSpan after) => _ = Task.Run(async () =>
    {
        try
        {
            if (after > TimeSpan.Zero) await Task.Delay(after, _ended.Token);
            MainThread.BeginInvokeOnMainThread(() => { if (!_ended.IsCancellationRequested) _ = FadeOutAsync(fast: true); });
            TradeSound.PlayEffect(TradeCue.Chime);
            await Task.Delay(FanfareAfter, _ended.Token);
            TradeSound.PlayEffect(TradeCue.Fanfare);
        }
        catch (OperationCanceledException)
        {
            // The scene ended first.
        }
    });

    /// <summary>The scene ended: the theme fades out (if it still plays) and the player's music comes back.</summary>
    public void End()
    {
        if (_ended.IsCancellationRequested) return;
        _ended.Cancel();
        _ = FadeOutAsync(fast: false);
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
            voice.Failed += message => AppLog.Warn("sound", $"The evolution music stopped: {message}");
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
            AppLog.Warn("sound", $"The evolution music could not play: {error.Message}");
        }
    }

    private async Task FadeOutAsync(bool fast)
    {
        if (_voice is not { } voice) return;
        _voice = null;
        var steps = fast ? FadeSteps / 2 : FadeSteps;
        for (var step = steps - 1; step >= 0; step--)
        {
            voice.SetVolume(Gain * step / steps);
            await Task.Delay(FadeStepMs);
        }
        voice.Stop();
        voice.Release();
    }

    /// <summary>A player cannot read the app package's compressed assets: the theme plays from a copy in the cache.</summary>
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
