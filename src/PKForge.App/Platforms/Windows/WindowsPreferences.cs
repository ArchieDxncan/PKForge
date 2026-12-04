using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using PKForge.App.Services;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// The app's settings on Windows, in place of MAUI's own. MAUI's unpackaged store rewrites the
/// whole preferences.dat on the calling thread at every Set, with no lock: the UI thread waits on
/// the disk, and two Sets at once (the park's set-up on a pool thread while the UI saves the park's
/// care) collide on the file, and the loser's IOException takes the app down. A write cut short
/// also leaves half a file, which MAUI reads back as no settings at all.
///
/// This store keeps the same file and format (so nothing is lost moving to it), answers from memory,
/// and writes on one background thread a moment after the last change, to a temporary file that
/// then replaces the old one whole. Nothing a Set does can throw for the disk.
/// </summary>
internal sealed class WindowsPreferences : IPreferences
{
    private static readonly string FilePath =
        Path.GetFullPath(Path.Combine(FileSystem.AppDataDirectory, "..", "Settings", "preferences.dat"));
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(400);

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _values = new();
    private readonly object _writeGate = new();
    private int _version;
    private int _written;
    private int _queued;

    private static WindowsPreferences? _installed;

    private WindowsPreferences()
    {
        Load();
        _values.GetOrAdd(string.Empty, _ => new());
    }

    /// <summary>Makes this the store behind <see cref="Preferences.Default"/>; call first thing at startup.</summary>
    public static void Install()
    {
        try
        {
            if (AppInfo.PackagingModel != AppPackagingModel.Unpackaged) return;
            var field = typeof(Preferences).GetField("defaultImplementation", BindingFlags.Static | BindingFlags.NonPublic);
            if (field is null)
            {
                AppLog.Warn("settings", "MAUI's settings store could not be replaced; its own is used");
                return;
            }
            var store = new WindowsPreferences();
            field.SetValue(null, store);
            _installed = store;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => store.Flush();
            App.Suspended += store.Flush;
        }
        catch (Exception error)
        {
            AppLog.Error("settings", "MAUI's settings store could not be replaced; its own is used", error);
        }
    }

    /// <summary>Writes any change not yet on disk, now (the app is closing or going to the background).</summary>
    public static void FlushNow() => _installed?.Flush();

    public bool ContainsKey(string key, string? sharedName = null) =>
        _values.TryGetValue(Shared(sharedName), out var inner) && inner.ContainsKey(key);

    public void Remove(string key, string? sharedName = null)
    {
        if (_values.TryGetValue(Shared(sharedName), out var inner) && inner.TryRemove(key, out _)) Changed();
    }

    public void Clear(string? sharedName = null)
    {
        if (_values.TryGetValue(Shared(sharedName), out var inner) && !inner.IsEmpty)
        {
            inner.Clear();
            Changed();
        }
    }

    public void Set<T>(string key, T value, string? sharedName = null)
    {
        var inner = _values.GetOrAdd(Shared(sharedName), _ => new());
        // Written as MAUI writes them, so the file reads the same either way.
        if (value is null) inner.TryRemove(key, out _);
        else if (typeof(T).IsEnum) inner[key] = Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        else if (value is DateTime dt) inner[key] = dt.ToBinary().ToString(CultureInfo.InvariantCulture);
        else if (value is DateTimeOffset dto) inner[key] = dto.ToString("O", CultureInfo.InvariantCulture);
        else inner[key] = string.Format(CultureInfo.InvariantCulture, "{0}", value);
        Changed();
    }

    public T Get<T>(string key, T defaultValue, string? sharedName = null)
    {
        if (!_values.TryGetValue(Shared(sharedName), out var inner) || !inner.TryGetValue(key, out var text) || text is null)
            return defaultValue;
        try
        {
            if (typeof(T).IsEnum)
                return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                    ? (T)Enum.ToObject(typeof(T), number) : defaultValue;
            if (typeof(T) == typeof(DateTime))
            {
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var binary)) return (T)(object)DateTime.FromBinary(binary);
                return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? (T)(object)parsed : defaultValue;
            }
            if (typeof(T) == typeof(DateTimeOffset))
                return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset) ? (T)(object)offset : defaultValue;
            var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            return (T)Convert.ChangeType(text, target, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
            return defaultValue;
        }
    }

    private static string Shared(string? sharedName) => string.IsNullOrEmpty(sharedName) ? string.Empty : sharedName;

    // A change: one write is queued, a moment later, for however many changes come before it.
    private void Changed()
    {
        Interlocked.Increment(ref _version);
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(Settle).ConfigureAwait(false);
            Interlocked.Exchange(ref _queued, 0);
            Flush();
        });
    }

    private void Flush()
    {
        lock (_writeGate)
        {
            var version = Volatile.Read(ref _version);
            if (version == _written) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var snapshot = _values.ToDictionary(p => p.Key, p => new Dictionary<string, string>(p.Value));
                var partial = FilePath + ".tmp";
                using (var stream = File.Create(partial))
                    JsonSerializer.Serialize(stream, snapshot);
                File.Move(partial, FilePath, overwrite: true);
                _written = version;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Tried again with the next change, or when the app closes.
                AppLog.Warn("settings", $"Settings could not be saved yet: {error.Message}");
            }
        }
    }

    private void Load()
    {
        try
        {
            var source = File.Exists(FilePath) ? FilePath : File.Exists(FilePath + ".tmp") ? FilePath + ".tmp" : null;
            if (source is null) return;
            using var stream = File.OpenRead(source);
            var read = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(stream);
            if (read is null) return;
            foreach (var (shared, values) in read)
                if (values is not null) _values[shared] = new ConcurrentDictionary<string, string>(values);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error("settings", "The settings file could not be read; starting from defaults", error);
        }
    }
}
