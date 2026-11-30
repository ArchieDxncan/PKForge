using Android.Media;
using PKForge.App.Services;

namespace PKForge.App.Platforms.Android;

/// <summary>
/// Sound effects on Android's SoundPool: each sound decoded once into memory, played at once,
/// up to eight at a time. A sound asked for before it has loaded plays as soon as it has.
/// </summary>
public sealed class AndroidSfxPlayer : ISfxPlayer
{
    private readonly SoundPool _pool;
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<int> _loaded = [];
    private readonly Dictionary<int, float> _waiting = [];

    public AndroidSfxPlayer()
    {
        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Game)!
            .SetContentType(AudioContentType.Sonification)!
            .Build()!;
        _pool = new SoundPool.Builder().SetMaxStreams(8)!.SetAudioAttributes(attributes)!.Build()!;
        _pool.LoadComplete += (_, args) =>
        {
            if (args.Status != 0) return;
            lock (_loaded)
            {
                _loaded.Add(args.SampleId);
                if (!_waiting.Remove(args.SampleId, out var volume)) return;
                _pool.Play(args.SampleId, volume, volume, 1, 0, 1f);
            }
        };
    }

    public void Preload(string path) => IdOf(path);

    public void Play(string path, float volume)
    {
        var id = IdOf(path);
        lock (_loaded)
        {
            if (_loaded.Contains(id)) _pool.Play(id, volume, volume, 1, 0, 1f);
            else _waiting[id] = volume;
        }
    }

    public void Unload()
    {
        lock (_loaded)
        {
            foreach (var id in _ids.Values) _pool.Unload(id);
            _ids.Clear();
            _loaded.Clear();
            _waiting.Clear();
        }
    }

    private int IdOf(string path)
    {
        lock (_loaded)
        {
            if (!_ids.TryGetValue(path, out var id)) _ids[path] = id = _pool.Load(path, 1);
            return id;
        }
    }
}
