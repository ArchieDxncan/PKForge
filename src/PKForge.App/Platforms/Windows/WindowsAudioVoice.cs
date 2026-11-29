using PKForge.App.Services;
using WinMediaPlayer = global::Windows.Media.Playback.MediaPlayer;
using WinMediaSource = global::Windows.Media.Core.MediaSource;
using WinPlaybackState = global::Windows.Media.Playback.MediaPlaybackState;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// An <see cref="AudioVoice"/> on the Windows media player. The file opens in the background,
/// so a seek asked for before it opened is applied once it has, and a file Windows cannot play
/// is reported through <see cref="AudioVoice.Failed"/>. Its events arrive off the UI thread
/// and are passed on on it.
/// </summary>
public sealed class WindowsAudioVoice : AudioVoice
{
    private readonly WinMediaPlayer _player;
    private bool _opened, _playing, _released;
    private int? _pendingSeek;

    public WindowsAudioVoice(string source)
    {
        var uri = Uri.TryCreate(source, UriKind.Absolute, out var parsed) && !parsed.IsFile
            ? parsed
            : new Uri(Path.GetFullPath(source));
        if (uri.IsFile && !File.Exists(uri.LocalPath))
            throw new FileNotFoundException("The track is not there any more.", uri.LocalPath);
        _player = new WinMediaPlayer
        {
            AutoPlay = false,
            AudioCategory = global::Windows.Media.Playback.MediaPlayerAudioCategory.Media,
        };
        // Game music, not a media app: no system media overlay or media keys.
        _player.CommandManager.IsEnabled = false;
        _player.MediaOpened += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_released) return;
            _opened = true;
            if (_pendingSeek is { } seek) _player.PlaybackSession.Position = TimeSpan.FromMilliseconds(seek);
            _pendingSeek = null;
        });
        _player.MediaEnded += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_released) return;
            _playing = false;
            RaiseCompleted();
        });
        _player.MediaFailed += (_, args) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_released) return;
            _playing = false;
            RaiseFailed(string.IsNullOrWhiteSpace(args.ErrorMessage) ? $"Windows could not play this track ({args.Error})." : args.ErrorMessage);
        });
        _player.Source = WinMediaSource.CreateFromUri(uri);
    }

    // Started and not yet paused, ended or failed: a track still opening counts as playing.
    public override bool IsPlaying => !_released && _playing
        && _player.PlaybackSession.PlaybackState is not WinPlaybackState.Paused and not WinPlaybackState.None;

    public override int CurrentPosition => _released ? 0
        : !_opened && _pendingSeek is { } seek ? seek
        : (int)_player.PlaybackSession.Position.TotalMilliseconds;

    public override void Start()
    {
        if (_released) return;
        _playing = true;
        _player.Play();
    }

    public override void Pause()
    {
        if (_released) return;
        _playing = false;
        _player.Pause();
    }

    public override void Stop()
    {
        if (_released) return;
        _playing = false;
        _player.Pause();
        if (_opened) _player.PlaybackSession.Position = TimeSpan.Zero;
    }

    public override void SeekTo(int milliseconds)
    {
        if (_released) return;
        if (_opened) _player.PlaybackSession.Position = TimeSpan.FromMilliseconds(milliseconds);
        else _pendingSeek = milliseconds;
    }

    public override void SetVolume(float volume)
    {
        if (!_released) _player.Volume = Math.Clamp(volume, 0, 1);
    }

    public override void Release()
    {
        if (_released) return;
        _released = true;
        _playing = false;
        _player.Pause();
        _player.Source = null;
        _player.Dispose();
    }
}
