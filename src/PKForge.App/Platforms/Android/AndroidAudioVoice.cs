using Android.Media;
using PKForge.App.Services;

namespace PKForge.App.Platforms.Android;

/// <summary>An <see cref="AudioVoice"/> on Android's MediaPlayer, prepared synchronously.</summary>
public sealed class AndroidAudioVoice : AudioVoice
{
    private readonly MediaPlayer _player = new();

    public AndroidAudioVoice(string source, bool music)
    {
        try
        {
            if (music)
            {
                var attrs = new AudioAttributes.Builder()
                    .SetUsage(AudioUsageKind.Media)!
                    .SetContentType(AudioContentType.Music)!
                    .Build()!;
                _player.SetAudioAttributes(attrs);
            }
            if (source.StartsWith("content:", StringComparison.OrdinalIgnoreCase) || source.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                var context = global::Android.App.Application.Context ?? throw new InvalidOperationException("No app context.");
                _player.SetDataSource(context, global::Android.Net.Uri.Parse(source)!);
            }
            else
                _player.SetDataSource(source);
            _player.Prepare();
        }
        catch
        {
            _player.Release();
            throw;
        }
        _player.Completion += (_, _) => RaiseCompleted();
    }

    public override bool IsPlaying => _player.IsPlaying;
    public override int CurrentPosition => _player.CurrentPosition;
    public override void Start() => _player.Start();
    public override void Pause() => _player.Pause();
    public override void Stop() => _player.Stop();
    public override void SeekTo(int milliseconds) => _player.SeekTo(milliseconds);
    public override void SetVolume(float volume) => _player.SetVolume(volume, volume);
    public override void Release() => _player.Release();
}
