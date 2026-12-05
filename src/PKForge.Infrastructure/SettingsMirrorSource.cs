using PKForge.Domain;

namespace PKForge.Infrastructure;

/// <summary>This device's stored settings, every one with its type.</summary>
public interface ISettingsAccess
{
    IReadOnlyList<PreferenceValue> Read();

    /// <summary>Writes one setting (Value null: removes it).</summary>
    void Write(SettingChange change);
}

/// <summary>
/// The synced settings as one cloud file (<see cref="SettingsSync.FolderPath"/>), merged key by key,
/// never replaced whole. The ledger beside the data (<paramref name="ledgerPath"/>) remembers when each
/// setting here last changed; without one, this device has never synced and the cloud's settings win.
/// A deleted cloud file deletes nothing here: the next sync writes it again.
/// </summary>
public sealed class SettingsMirrorSource(ISettingsAccess settings, string ledgerPath, Func<DateTimeOffset>? clock = null) : IMirrorSource
{
    private readonly Lock _gate = new();

    public string Prefix => SettingsSync.FolderPath;

    public ValueTask<IReadOnlyList<LocalMirrorFile>> SnapshotAsync(IReadOnlyDictionary<string, MirrorRecord> records, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var ledger = Stamped();
            var bytes = SettingsSync.Serialize(ledger);
            return ValueTask.FromResult<IReadOnlyList<LocalMirrorFile>>([new LocalMirrorFile(Prefix, MirrorPlan.Hash(bytes), () => bytes)]);
        }
    }

    public ValueTask<MirrorApplied> ApplyAsync(IReadOnlyList<IncomingFile> pulled, IReadOnlyList<string> deleted, CancellationToken cancellationToken)
    {
        var leftAlone = new List<(string, string)>();
        foreach (var file in pulled)
            if (!MergeIn(file.Bytes, out _)) leftAlone.Add((file.Path, "not a settings file PKForge can read"));
        return ValueTask.FromResult(new MirrorApplied(leftAlone, 0));
    }

    public ValueTask<byte[]?> MergeConflictAsync(string path, byte[] theirs, CancellationToken cancellationToken) =>
        ValueTask.FromResult(MergeIn(theirs, out var merged) ? merged : null);

    /// <summary>Takes the cloud's newer settings in; the merged file, for the cloud.</summary>
    private bool MergeIn(byte[] bytes, out byte[] merged)
    {
        merged = [];
        if (SettingsSync.Parse(bytes) is not { } theirs) return false;
        lock (_gate)
        {
            var mine = Stamped();
            var result = SettingsSync.Merge(mine, theirs);
            foreach (var change in SettingsSync.Changes(result, settings.Read())) settings.Write(change);
            Save(result);
            merged = SettingsSync.Serialize(result);
            return true;
        }
    }

    /// <summary>The ledger with this device's settings now stamped in, saved.</summary>
    private Dictionary<string, SyncedSetting> Stamped()
    {
        var now = (clock?.Invoke() ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        var ledger = SettingsSync.Stamp(Load(), settings.Read(), now);
        Save(ledger);
        return ledger;
    }

    private Dictionary<string, SyncedSetting>? Load()
    {
        try { return File.Exists(ledgerPath) ? SettingsSync.Parse(File.ReadAllBytes(ledgerPath)) : null; }
        catch (IOException) { return null; }
    }

    private void Save(Dictionary<string, SyncedSetting> ledger)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ledgerPath)!);
        var temp = ledgerPath + ".tmp";
        File.WriteAllBytes(temp, SettingsSync.Serialize(ledger));
        File.Move(temp, ledgerPath, overwrite: true);
    }
}
