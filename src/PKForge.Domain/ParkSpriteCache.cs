namespace PKForge.Domain;

/// <summary>
/// What the Poképark's sprite sheets may do, without the sheets: when one may be loaded again after
/// a failure, which loaded ones to let go when there are too many, and which never to let go.
/// <list type="bullet">
/// <item>A failed load is tried again soon, then less often (20 s, 1 min, then every 5 min): a
/// network blip must not leave a Pokémon a still picture for long.</item>
/// <item>When there are more than <see cref="Capacity"/> sheets, the least recently drawn go first,
/// never a pinned one (the park's residents while it is open, the widget's).</item>
/// </list>
/// Not thread-safe: its owner calls it under its own lock. Times are in milliseconds, from any clock.
/// </summary>
public sealed class ParkSpriteCache(int capacity)
{
    private static readonly long[] RetryDelays = [20_000, 60_000, 300_000];

    private readonly Dictionary<string, long> _lastUse = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Failures, long RetryAt)> _failed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _pins = new(StringComparer.Ordinal);

    public int Capacity { get; } = capacity;

    /// <summary>True when a load of <paramref name="key"/> may start now: never tried, or its last
    /// failure's wait is over.</summary>
    public bool MayLoad(string key, long now) => !_failed.TryGetValue(key, out var failed) || now >= failed.RetryAt;

    /// <summary>A load finished: with a sheet, or not (<paramref name="ok"/> false).</summary>
    public void Finished(string key, bool ok, long now)
    {
        if (ok)
        {
            _failed.Remove(key);
            _lastUse[key] = now;
            return;
        }
        var failures = _failed.TryGetValue(key, out var before) ? before.Failures + 1 : 1;
        _failed[key] = (failures, now + RetryDelays[Math.Min(failures, RetryDelays.Length) - 1]);
    }

    /// <summary>The sheet was drawn (or asked for).</summary>
    public void Touch(string key, long now) => _lastUse[key] = now;

    /// <summary>Keeps these sheets whatever happens, for <paramref name="owner"/>, until it unpins
    /// (a new pin from the same owner replaces its old one).</summary>
    public void Pin(string owner, IEnumerable<string> keys) => _pins[owner] = new(keys, StringComparer.Ordinal);

    public void Unpin(string owner) => _pins.Remove(owner);

    public bool IsPinned(string key) => _pins.Values.Any(keys => keys.Contains(key));

    /// <summary>The loaded sheets to let go so that no more than <see cref="Capacity"/> stay: the least
    /// recently used first, never a pinned one (so pins alone may keep more than the capacity).</summary>
    public IReadOnlyList<string> Evict(IEnumerable<string> loaded)
    {
        var all = loaded.ToList();
        var excess = all.Count - Capacity;
        if (excess <= 0) return [];
        var pinned = _pins.Values.SelectMany(k => k).ToHashSet(StringComparer.Ordinal);
        var gone = all.Where(k => !pinned.Contains(k)).OrderBy(k => _lastUse.GetValueOrDefault(k)).Take(excess).ToList();
        foreach (var key in gone) _lastUse.Remove(key);
        return gone;
    }
}
