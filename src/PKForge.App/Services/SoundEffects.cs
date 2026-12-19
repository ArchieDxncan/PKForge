using PKForge.Domain;

namespace PKForge.App.Services;

/// <summary>Plays short sounds at once, several at a time, from files already prepared.</summary>
public interface ISfxPlayer
{
    /// <summary>Loads a sound ahead of its first play.</summary>
    void Preload(string path);

    /// <summary>Plays a sound (0–1 volume); a sound already playing starts again.</summary>
    void Play(string path, float volume);

    /// <summary>Forgets every loaded sound (the pack changed).</summary>
    void Unload();
}

/// <summary>
/// The app's sound effects (<see cref="SoundCue"/>). The sounds are the player's own sound pack,
/// imported once into the app's data (never shipped with the app): <see cref="SoundCues"/> says
/// which file each moment plays, and a moment with no file stays silent. On by default once a
/// pack is in; Settings › Look and feel › Sound effects turns them off, sets the volume, imports.
/// </summary>
public static class SoundEffects
{
    private const string OnKey = "sfx.on";
    private const string VolumeKey = "sfx.volume";

    private static ISfxPlayer? _player;
    private static Dictionary<SoundCue, string?>? _paths;
    private static readonly Dictionary<SoundCue, long> LastPlayed = [];

    /// <summary>The folder the imported pack lives in.</summary>
    public static string Folder => Path.Combine(FileSystem.AppDataDirectory, "sfx");

    public static bool On
    {
        get => Preferences.Default.Get(OnKey, true);
        set => Preferences.Default.Set(OnKey, value);
    }

    /// <summary>0–100.</summary>
    public static int Volume
    {
        get => Math.Clamp(Preferences.Default.Get(VolumeKey, 70), 0, 100);
        set => Preferences.Default.Set(VolumeKey, Math.Clamp(value, 0, 100));
    }

    /// <summary>How many of the pack's sounds are in.</summary>
    public static int Count => Directory.Exists(Folder) ? Directory.EnumerateFiles(Folder, "*.wav").Count() : 0;

    private static ISfxPlayer? Player => _player ??=
#if WINDOWS
        new Platforms.Windows.WindowsSfxPlayer();
#elif ANDROID
        new Platforms.Android.AndroidSfxPlayer();
#else
        null;
#endif

    /// <summary>Plays a prepared WAV at <paramref name="path"/> (the trade scene's own sounds), when sound effects are on.</summary>
    public static void PlayFile(string path)
    {
        if (!On || Volume == 0) return;
        try { Player?.Play(path, Volume / 100f); }
        catch (Exception error)
        {
            // A sound must never break what it accompanies.
            AppLog.Warn("sfx", $"{Path.GetFileName(path)} did not play: {error.Message}");
        }
    }

    /// <summary>Plays <paramref name="cue"/>'s sound, when sound effects are on and the pack has one.
    /// The same sound asked for again within a few milliseconds (one press seen twice) plays once.</summary>
    public static void Play(SoundCue cue)
    {
        if (!On || Volume == 0) return;
        try
        {
            if (PathOf(cue) is not { } path || Player is not { } player) return;
            var now = Environment.TickCount64;
            if (LastPlayed.TryGetValue(cue, out var last) && now - last < 35) return;
            LastPlayed[cue] = now;
            player.Play(path, Volume / 100f);
        }
        catch (Exception error)
        {
            // A sound must never break what it accompanies.
            AppLog.Warn("sfx", $"{cue} did not play: {error.Message}");
        }
    }

    /// <summary>Loads every sound of the pack, so the first press is as quick as the rest.</summary>
    public static void Warm()
    {
        try
        {
            if (Player is not { } player) return;
            foreach (var path in Enum.GetValues<SoundCue>().Select(PathOf).OfType<string>().Distinct())
                player.Preload(path);
        }
        catch (Exception error)
        {
            AppLog.Warn("sfx", $"The sound pack did not load: {error.Message}");
        }
    }

    private static string? PathOf(SoundCue cue)
    {
        _paths ??= [];
        if (_paths.TryGetValue(cue, out var known)) return known;
        string? found = null;
        if (Directory.Exists(Folder))
        {
            var files = Directory.EnumerateFiles(Folder, "*.wav")
                .ToDictionary(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase);
            found = SoundCues.NamesFor(cue).Select(name => files.GetValueOrDefault(name)).FirstOrDefault(f => f is not null);
        }
        _paths[cue] = found;
        return found;
    }

    /// <summary>
    /// Copies the pack's sounds among <paramref name="documents"/> into the app (each prepared to
    /// play at once); files no moment uses are skipped. Returns how many came in.
    /// </summary>
    public static async Task<int> ImportAsync(IReadOnlyList<PickedDocument> documents, ISaveFileAccess access)
    {
        Directory.CreateDirectory(Folder);
        var imported = 0;
        foreach (var document in documents)
        {
            var name = Path.GetFileName(document.DisplayName);
            if (!name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || !SoundCues.IsKnown(name)) continue;
            var bytes = await access.ReadAsync(document.DocumentId).ConfigureAwait(false);
            var prepared = await Task.Run(() => WavClip.Prepare(bytes.ToArray())).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(Folder, name), prepared).ConfigureAwait(false);
            imported++;
        }
        Reload();
        return imported;
    }

    /// <summary>Removes the imported pack: every moment goes silent.</summary>
    public static void Clear()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        Reload();
    }

    private static void Reload()
    {
        _paths = null;
        LastPlayed.Clear();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Player?.Unload();
            Warm();
        });
    }
}
