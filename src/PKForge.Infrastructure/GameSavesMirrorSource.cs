using System.Text.Json;
using PKForge.Domain;

namespace PKForge.Infrastructure;

/// <summary>A save in this device's library that can go to the cloud.</summary>
public sealed record CloudSaveCandidate(string DocumentId, string GameLabel, string FileName, CloudShelfCard? Card = null);

/// <summary>
/// What the other PCs' Home shows of a save, so they draw its cartridge without reading the save:
/// its name, the game behind it (for the art), color, trainer and play time. Kept per PC in
/// <c>Saves/&lt;device&gt;/.shelf.json</c>, by each save's path below that folder.
/// </summary>
public sealed record CloudShelfCard(string GameLabel, string? Game = null, string? ArtLabel = null, string? ColorKey = null,
    string? ArtKey = null, int Generation = 0, string? TrainerName = null, string? PlayTime = null, DateTime? LastSavedInGame = null)
{
    public const string FileName = ".shelf.json";

    public static Dictionary<string, CloudShelfCard> Read(byte[] bytes)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, CloudShelfCard>>(bytes) ?? []; }
        catch (JsonException) { return []; }
    }
}

/// <summary>The device side of the saves sync: its saves, read and written back through the app's own safe path.</summary>
public interface ICloudSaveHost
{
    /// <summary>The saves in the library now (backup copies left out).</summary>
    IReadOnlyList<CloudSaveCandidate> Saves();

    ValueTask<byte[]> ReadAsync(string documentId, CancellationToken cancellationToken);

    /// <summary>Writes the cloud's newer copy into the game's save: a restore point first, then the write.
    /// Null when written, else why it was not (open in PKForge now, not a save), so it is tried again next sync.</summary>
    ValueTask<string?> WriteBackAsync(string documentId, byte[] bytes, CancellationToken cancellationToken);

    /// <summary>
    /// The folder's copy changed and so did this save, but they may still be the same save in all that matters
    /// (two PCs that pack one world a little differently). True when they are: the folder's copy is then
    /// remembered as this save's, with no conflict and nothing written.
    /// </summary>
    ValueTask<bool> TakeIfSameAsync(string documentId, byte[] theirs, CancellationToken cancellationToken) => ValueTask.FromResult(false);
}

/// <summary>
/// Which saves go to the cloud and where: every save in the library, unless the player turned it off,
/// each at a path given once and kept (<c>Saves/&lt;device&gt;/&lt;game&gt;/&lt;file&gt;</c>) so a renamed
/// game label never makes a second copy. Kept as JSON beside the data.
/// </summary>
public sealed class CloudSaveChoices(string path)
{
    private sealed record Stored(Dictionary<string, string> Paths, HashSet<string> Off);

    private readonly Lock _gate = new();

    public bool IsOn(string documentId)
    {
        lock (_gate) return !Load().Off.Contains(documentId);
    }

    public void SetOn(string documentId, bool on)
    {
        lock (_gate)
        {
            var stored = Load();
            if (on ? !stored.Off.Remove(documentId) : !stored.Off.Add(documentId)) return;
            Save(stored);
        }
    }

    /// <summary>The cloud path of each save turned on, below <paramref name="root"/>; a new save gets a
    /// free path once, and keeps it.</summary>
    public IReadOnlyDictionary<string, string> PathsFor(IReadOnlyList<CloudSaveCandidate> saves, string root)
    {
        lock (_gate)
        {
            var stored = Load();
            var taken = new HashSet<string>(stored.Paths.Values, StringComparer.OrdinalIgnoreCase);
            var changed = false;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var save in saves.OrderBy(s => s.DocumentId, StringComparer.Ordinal))
            {
                if (stored.Off.Contains(save.DocumentId)) continue;
                if (!stored.Paths.TryGetValue(save.DocumentId, out var relative))
                {
                    var game = PkFileExport.SafeFileName(save.GameLabel.Length > 0 ? save.GameLabel : "Save");
                    relative = PkFileExport.Unique($"{game}/{PkFileExport.SafeFileName(save.FileName.Length > 0 ? save.FileName : "save.sav")}", taken);
                    stored.Paths[save.DocumentId] = relative;
                    changed = true;
                }
                result[save.DocumentId] = root + relative;
            }
            if (changed) Save(stored);
            return result;
        }
    }

    private Stored Load()
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Stored>(File.ReadAllBytes(path)) is { } stored)
                return new Stored(new(stored.Paths ?? [], StringComparer.Ordinal), new(stored.Off ?? [], StringComparer.Ordinal));
        }
        catch (Exception error) when (error is IOException or JsonException) { }
        return new Stored(new(StringComparer.Ordinal), new(StringComparer.Ordinal));
    }

    private void Save(Stored stored)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(stored));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>
/// This device's game saves in the cloud, under <c>Saves/&lt;device&gt;/</c>. A save the game (or PKForge)
/// changed goes up. A newer cloud copy (edited on another PC) comes back into the game only when the
/// game's file is still the one both sides last agreed on, through <see cref="ICloudSaveHost.WriteBackAsync"/>
/// (a restore point first). Changed on both sides: nothing is overwritten, the cloud's copy is kept
/// beside it as a conflict copy. Saves never merge. A save deleted in the cloud is sent again; the
/// game's file is never deleted. A save turned off (or gone from the library) leaves its cloud copy as it is.
/// </summary>
public sealed class GameSavesMirrorSource : IMirrorSource
{
    private readonly ICloudSaveHost _host;
    private readonly string _prefix;
    private readonly Func<IReadOnlyList<CloudSaveCandidate>, IReadOnlyDictionary<string, string>> _paths;
    private readonly Func<string, byte[], CancellationToken, ValueTask<string?>>? _adopt;

    /// <summary>This device's saves in the cloud, under <c>Saves/&lt;device&gt;/</c>, each where <paramref name="choices"/> put it.</summary>
    public GameSavesMirrorSource(ICloudSaveHost host, CloudSaveChoices choices, string device)
        : this(host, DeviceRoot(device), saves => choices.PathsFor(saves, DeviceRoot(device))) { }

    /// <summary>
    /// Saves under <paramref name="prefix"/>, each at the path <paramref name="paths"/> gives it. A copy in the folder
    /// that is no save here goes to <paramref name="adopt"/> (its path and bytes), which may make it one: null
    /// when it did, else why not. Without it such a copy is left alone.
    /// </summary>
    public GameSavesMirrorSource(ICloudSaveHost host, string prefix, Func<IReadOnlyList<CloudSaveCandidate>, IReadOnlyDictionary<string, string>> paths,
        Func<string, byte[], CancellationToken, ValueTask<string?>>? adopt = null)
    {
        _host = host;
        _prefix = prefix;
        _paths = paths;
        _adopt = adopt;
    }

    /// <summary>Not "Games/": that is the custom game art's folder, and the first source whose folder a
    /// path is in takes it. Pinned restore points have their own folder (<see cref="PinnedSavesMirrorSource.Root"/>).</summary>
    public const string Root = "Saves/";

    private Dictionary<string, string> _byPath = new(MirrorPlan.PathComparer);
    private readonly SortedDictionary<string, CloudShelfCard> _cards = new(StringComparer.Ordinal);

    public string Prefix => _prefix;

    /// <summary>
    /// True for a path (below <see cref="Prefix"/>) whose save was taken off this PC's list: it is no longer
    /// reported, so the sync removes it from the folder. Without it such a copy stays there as it is.
    /// </summary>
    public Func<string, bool>? Removed { get; init; }

    /// <summary>
    /// A save whose copy was removed from the folder elsewhere: true when this PC let it go too (a copy it
    /// only kept for another PC). Without it, or false, the save goes up again at the next sync.
    /// </summary>
    public Func<string, CancellationToken, ValueTask<bool>>? Dropped { get; init; }

    public static string DeviceRoot(string device) => $"{Root}{PkFileExport.SafeFileName(device)}/";

    /// <summary>
    /// Each save at its own file name below <paramref name="prefix"/> ("Cobblemon/Saves/My world.cobblemon"), the
    /// same on every PC: one name is one world everywhere. A name with folders in it ("My world/&lt;uuid&gt;.cobblemon",
    /// a world's player) keeps them. Two saves of one name here: the first in <paramref name="saves"/> takes it,
    /// the next gets a free name.
    /// </summary>
    public static IReadOnlyDictionary<string, string> PathsByName(IReadOnlyList<CloudSaveCandidate> saves, string prefix)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var save in saves)
            result[save.DocumentId] = prefix + PkFileExport.Unique(string.Join('/', save.FileName.Split('/').Select(PkFileExport.SafeFileName)), taken);
        return result;
    }

    public async ValueTask<IReadOnlyList<LocalMirrorFile>> SnapshotAsync(IReadOnlyDictionary<string, MirrorRecord> records, CancellationToken cancellationToken)
    {
        var saves = _host.Saves();
        var paths = _paths(saves);
        var cards = saves.Where(s => s.Card is not null).ToDictionary(s => s.DocumentId, s => s.Card!, StringComparer.Ordinal);
        _cards.Clear();
        var byPath = new Dictionary<string, string>(MirrorPlan.PathComparer);
        var files = new List<LocalMirrorFile>();
        foreach (var (documentId, path) in paths)
        {
            byte[] bytes;
            try { bytes = await _host.ReadAsync(documentId, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { continue; } // gone or locked: next time
            if (bytes.Length == 0) continue;
            byPath[path] = documentId;
            if (cards.TryGetValue(documentId, out var card)) _cards[path[Prefix.Length..]] = card;
            var held = bytes;
            files.Add(new LocalMirrorFile(path, MirrorPlan.Hash(held), () => held));
        }
        // A save in the cloud that is not in the library now (turned off, its folder unlinked, the library
        // still loading) is reported as the copy last agreed on: its cloud copy stays as it is, never binned.
        foreach (var (path, record) in records)
            if (path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && !byPath.ContainsKey(path) && !files.Any(f => MirrorPlan.PathComparer.Equals(f.Path, path))
                && Removed?.Invoke(path[Prefix.Length..]) != true)
                files.Add(new LocalMirrorFile(path, record.Hash, () => throw new InvalidOperationException($"{path} is not in this PC's library.")));
        _byPath = byPath;
        return files;
    }

    public async ValueTask<MirrorApplied> ApplyAsync(IReadOnlyList<IncomingFile> pulled, IReadOnlyList<string> deleted, CancellationToken cancellationToken)
    {
        var leftAlone = new List<(string, string)>();
        foreach (var file in pulled)
        {
            if (!_byPath.TryGetValue(file.Path, out var documentId))
            {
                string? notTaken = "a copy of a save that is not in this PC's library (a conflict copy, or a save turned off)";
                if (_adopt is not null)
                {
                    try { notTaken = await _adopt(file.Path, file.Bytes, cancellationToken).ConfigureAwait(false); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { notTaken = $"it could not be kept here ({error.Message})"; }
                }
                if (notTaken is not null) leftAlone.Add((file.Path, notTaken));
                continue;
            }
            string? refused;
            try { refused = await _host.WriteBackAsync(documentId, file.Bytes, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { refused = $"the save could not be written ({error.Message})"; }
            if (refused is not null) leftAlone.Add((file.Path, refused));
        }
        // Deleted in the cloud: the game's save stays, and goes up again next sync, unless this PC lets it go too.
        if (Dropped is not null)
            foreach (var path in deleted)
                if (_byPath.TryGetValue(path, out var documentId)) await Dropped(documentId, cancellationToken).ConfigureAwait(false);
        return new MirrorApplied(leftAlone, 0);
    }

    /// <summary>Changed on both sides: no conflict when the host finds the two the same save.</summary>
    public async ValueTask<byte[]?> MergeConflictAsync(string path, byte[] theirs, CancellationToken cancellationToken) =>
        _byPath.TryGetValue(path, out var documentId) && await _host.TakeIfSameAsync(documentId, theirs, cancellationToken).ConfigureAwait(false)
            ? theirs
            : null;

    /// <summary>The shelf cards of this PC's saves, for the other PCs' Home.</summary>
    public IReadOnlyList<(string Path, byte[] Bytes)> Extras() =>
        _cards.Count == 0 ? [] : [(Prefix + CloudShelfCard.FileName, JsonSerializer.SerializeToUtf8Bytes(_cards))];
}

/// <summary>A save changed in the game and in the cloud at once: the game's copy kept the path, the cloud's
/// edit waits beside it (<see cref="CopyPath"/>) until the player picks one.</summary>
public sealed record GameSaveConflict(string DocumentId, string GameLabel, string Path, string CopyPath, DateTimeOffset CopyModified);

/// <summary>Finding and settling this PC's save conflicts. Saves never merge: one copy is kept.</summary>
public static class GameSaveConflicts
{
    private static readonly System.Text.RegularExpressions.Regex CopyName =
        new(@"^(?<stem>.+) \(conflict \d{4}-\d{2}-\d{2}( \d+)?\)(?<ext>\.[^./]*)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The conflict copies in the cloud of saves in this PC's library, oldest first.</summary>
    public static async Task<IReadOnlyList<GameSaveConflict>> FindAsync(IFolderTreeAccess drive, string treeId, ICloudSaveHost host,
        CloudSaveChoices choices, string device, CancellationToken cancellationToken = default)
    {
        var root = GameSavesMirrorSource.DeviceRoot(device);
        var saves = host.Saves().ToDictionary(s => s.DocumentId, StringComparer.Ordinal);
        var byPath = choices.PathsFor([.. saves.Values], root).ToDictionary(p => p.Value, p => p.Key, MirrorPlan.PathComparer);
        var found = new List<GameSaveConflict>();
        foreach (var entry in await drive.ListTreeAsync(treeId, cancellationToken).ConfigureAwait(false))
        {
            if (!entry.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var slash = entry.Path.LastIndexOf('/');
            var match = CopyName.Match(entry.Path[(slash + 1)..]);
            if (!match.Success) continue;
            var original = entry.Path[..(slash + 1)] + match.Groups["stem"].Value + match.Groups["ext"].Value;
            if (byPath.TryGetValue(original, out var documentId))
                found.Add(new GameSaveConflict(documentId, saves[documentId].GameLabel, original, entry.Path, entry.Modified));
        }
        return [.. found.OrderBy(c => c.CopyModified)];
    }

    /// <summary>Settles one: <paramref name="takeCloud"/> writes the cloud's edit into the game (a restore point
    /// first), else the game's copy stays. Either way the conflict copy goes to Drive's bin. Null when settled,
    /// else why the cloud's copy could not go into the game (nothing was changed).</summary>
    public static async Task<string?> SettleAsync(IFolderTreeAccess drive, string treeId, ICloudSaveHost host, GameSaveConflict conflict,
        bool takeCloud, CancellationToken cancellationToken = default)
    {
        if (takeCloud)
        {
            var theirs = await drive.ReadAsync(treeId, conflict.CopyPath, cancellationToken).ConfigureAwait(false);
            if (await host.WriteBackAsync(conflict.DocumentId, theirs, cancellationToken).ConfigureAwait(false) is { } refused) return refused;
            // The game now holds it: it goes to the save's own path at the next sync.
        }
        await drive.DeleteAsync(treeId, conflict.CopyPath, cancellationToken).ConfigureAwait(false);
        return null;
    }
}
