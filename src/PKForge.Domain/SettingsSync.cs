using System.Text.Json;

namespace PKForge.Domain;

/// <summary>One synced setting: its value (null once it was removed), its type and when it last changed.</summary>
/// <param name="ChangedMs">Unix milliseconds of the change; 0 for a value a device had before it first synced,
/// so any value already in the cloud wins over it.</param>
public sealed record SyncedSetting(string Type, string? Value, long ChangedMs);

/// <summary>A setting to write on this device (or, with Value null, to remove).</summary>
public sealed record SettingChange(string Key, string Type, string? Value);

/// <summary>
/// Settings kept in step between devices through the cloud: which ones travel, and how two devices'
/// settings merge. Key by key, the newer change wins, so two devices changing different settings never
/// fight. A device's own settings from before its first sync count as oldest: a new device takes the
/// cloud's settings rather than pushing its defaults over them.
/// </summary>
public static class SettingsSync
{
    public const string FolderPath = "Settings/settings.json";

    /// <summary>Settings of this device beyond <see cref="DataTransfer.IsDeviceBound"/>: its screen, its own
    /// first-run and notice state, its Switch and HOME dump, caches, and per-save marks (save ids differ
    /// between devices).</summary>
    private static readonly HashSet<string> DeviceKeys = new(StringComparer.Ordinal)
    {
        "ui_scale", "windows.fullscreen", "second_screen_off", "setup_complete", "backup_copies_noticed",
        "update_skipped_version", "home.dump.tree", "home.dump.name", "home.switch.host", "home.notice.seen",
        "pkforge.pokepark.weather.reading.v1", "pkforge.pokepark.offline-journal.v1",
    };

    private static readonly string[] DevicePrefixes = ["google-drive.", "pkforge.protection.", "romhack_flagged_"];

    public static bool IsSynced(string key) =>
        !DataTransfer.IsDeviceBound(key) && !DeviceKeys.Contains(key)
        && !DevicePrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>
    /// The ledger after looking at this device's settings now: a new or changed value is stamped
    /// <paramref name="nowMs"/>, a removed one becomes a removal at <paramref name="nowMs"/>. Without a
    /// ledger (this device never synced), everything here is stamped 0. Values compare as text: the
    /// type read back can differ from the one written (Windows keeps text).
    /// </summary>
    public static Dictionary<string, SyncedSetting> Stamp(IReadOnlyDictionary<string, SyncedSetting>? ledger, IReadOnlyList<PreferenceValue> current, long nowMs)
    {
        var stamped = new Dictionary<string, SyncedSetting>(ledger ?? new Dictionary<string, SyncedSetting>(), StringComparer.Ordinal);
        var here = current.Where(v => IsSynced(v.Key)).GroupBy(v => v.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var stamp = ledger is null ? 0 : nowMs;
        foreach (var (key, value) in here)
        {
            if (stamped.TryGetValue(key, out var known) && known.Value == value.Value) continue;
            stamped[key] = new SyncedSetting(known?.Value is not null && known.Type != value.Type ? known.Type : value.Type, value.Value, stamp);
        }
        foreach (var (key, known) in stamped.ToList())
            if (known.Value is not null && !here.ContainsKey(key)) stamped[key] = known with { Value = null, ChangedMs = stamp };
        foreach (var key in stamped.Keys.Where(k => !IsSynced(k)).ToList()) stamped.Remove(key);
        return stamped;
    }

    /// <summary>Key by key, the newer change; on a tie, <paramref name="theirs"/> (the cloud's).</summary>
    public static Dictionary<string, SyncedSetting> Merge(IReadOnlyDictionary<string, SyncedSetting> mine, IReadOnlyDictionary<string, SyncedSetting> theirs)
    {
        var merged = new Dictionary<string, SyncedSetting>(mine, StringComparer.Ordinal);
        foreach (var (key, setting) in theirs)
        {
            if (!IsSynced(key)) continue;
            if (!merged.TryGetValue(key, out var own) || setting.ChangedMs >= own.ChangedMs) merged[key] = setting;
        }
        return merged;
    }

    /// <summary>What to write here so this device's settings match <paramref name="merged"/>: a value to set,
    /// or a key to remove (Value null).</summary>
    public static IReadOnlyList<SettingChange> Changes(IReadOnlyDictionary<string, SyncedSetting> merged, IReadOnlyList<PreferenceValue> current)
    {
        var here = current.GroupBy(v => v.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        var changes = new List<SettingChange>();
        foreach (var (key, setting) in merged.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!IsSynced(key)) continue;
            var has = here.TryGetValue(key, out var value);
            if (setting.Value is null) { if (has) changes.Add(new SettingChange(key, setting.Type, null)); }
            else if (!has || value != setting.Value) changes.Add(new SettingChange(key, setting.Type, setting.Value));
        }
        return changes;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The cloud file: settings by key, in key order so the same settings are the same bytes.</summary>
    public static byte[] Serialize(IReadOnlyDictionary<string, SyncedSetting> settings) =>
        JsonSerializer.SerializeToUtf8Bytes(new SortedDictionary<string, SyncedSetting>(settings.ToDictionary(), StringComparer.Ordinal), Indented);

    /// <summary>A settings file, or null when the bytes are not one.</summary>
    public static Dictionary<string, SyncedSetting>? Parse(byte[] bytes)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, SyncedSetting>>(bytes);
            if (parsed is null || parsed.Values.Any(s => s is null || string.IsNullOrEmpty(s.Type))) return null;
            return new Dictionary<string, SyncedSetting>(parsed, StringComparer.Ordinal);
        }
        catch (JsonException) { return null; }
    }
}
