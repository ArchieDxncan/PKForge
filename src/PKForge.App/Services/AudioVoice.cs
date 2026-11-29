namespace PKForge.App.Services;

/// <summary>
/// One playing sound on the platform's media player: the background music's track, or the
/// Bad Apple egg's song. Positions are in milliseconds, volume is 0..1. Events are raised on
/// the UI thread. <see cref="Release"/> lets the platform player go; nothing works after it.
/// </summary>
public abstract class AudioVoice
{
    public abstract bool IsPlaying { get; }
    public abstract int CurrentPosition { get; }
    public abstract void Start();
    public abstract void Pause();
    public abstract void Stop();
    public abstract void SeekTo(int milliseconds);
    public abstract void SetVolume(float volume);
    public abstract void Release();

    /// <summary>The track played to its end.</summary>
    public event Action? Completed;

    /// <summary>The track could not be played after all (a voice that opens it in the background).</summary>
    public event Action<string>? Failed;

    protected void RaiseCompleted() => Completed?.Invoke();
    protected void RaiseFailed(string message) => Failed?.Invoke(message);

    /// <summary>
    /// A voice for a document id (a SAF URI on Android, a file path on Windows) or a local
    /// file path, ready to start. <paramref name="music"/>: played as music (Android's media
    /// stream); otherwise as the app's own sound. Throws when the platform refuses the file.
    /// </summary>
    public static AudioVoice Open(string source, bool music)
    {
#if ANDROID
        return new Platforms.Android.AndroidAudioVoice(source, music);
#elif WINDOWS
        return new Platforms.Windows.WindowsAudioVoice(source);
#else
        throw new PlatformNotSupportedException("This platform plays no audio.");
#endif
    }
}
