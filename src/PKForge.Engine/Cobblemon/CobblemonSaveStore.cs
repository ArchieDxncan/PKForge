using System.Text.Json;
using PKForge.Domain;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// One named Cobblemon entry on Home's Transporter list: a Cobblemon save (its party file, its PC
/// file, or both), a Legacy Transporter folder of .json files, or a world (<see cref="FolderId"/>)
/// whose players each open as a save.
/// </summary>
public sealed record CobblemonEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public CobblemonPackKind Kind { get; init; }
    public string? PartyPath { get; init; }
    public string? PcPath { get; init; }
    public string? FolderId { get; init; }

    /// <summary>
    /// A world with no Minecraft files on this PC (another PC's, come in through the PKForge folder): PKForge
    /// keeps it whole in this one file, and an edit goes back out the same way. For a whole world
    /// (<see cref="CobblemonPackKind.World"/>) it is a folder of such files, one <c>&lt;uuid&gt;.cobblemon</c>
    /// per player. Null for every other entry.
    /// </summary>
    public string? CopyPath { get; init; }

    /// <summary>The boxes to show; 0 for what the files hold (Cobblemon's 40 at least for a save).</summary>
    public int Boxes { get; init; }

    /// <summary>The document id PKForge opens it by.</summary>
    public string DocumentId => CobblemonSaveStore.Prefix + Id;
}

/// <summary>
/// The Transporter list, kept in one small json file in PKForge's own folder. Beside it, the names in
/// the PKForge folder of the entries taken off the list (or renamed), so the sync removes those files
/// there and never brings them back as copies.
/// </summary>
public sealed class CobblemonSaveStore(string path)
{
    private readonly string _removedPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path) + "-removed.json");
    private HashSet<string>? _removed;

    public const string Prefix = "cobblemon:";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _gate = new();
    private List<CobblemonEntry>? _entries;

    /// <summary>Between a world's id and a player's UUID in that player's document id.</summary>
    public const char PlayerSeparator = '/';

    public static bool IsEntry(string documentId) => documentId.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>The document id a world's player opens by.</summary>
    public static string PlayerDocumentId(CobblemonEntry world, string uuid) => world.DocumentId + PlayerSeparator + uuid;

    public IReadOnlyList<CobblemonEntry> All
    {
        get { lock (_gate) return [.. Load()]; }
    }

    /// <summary>Every entry that opens as a document: each world's players in place of the world.</summary>
    public IReadOnlyList<CobblemonEntry> Openable() =>
        [.. All.SelectMany(e => e.Kind == CobblemonPackKind.World ? PlayersOf(e) : [e])];

    /// <summary>A world's players, each as the entry they open by (see <see cref="Get"/>), in UUID order.</summary>
    public IReadOnlyList<CobblemonEntry> PlayersOf(CobblemonEntry world)
    {
        IEnumerable<string> uuids = world switch
        {
            { Kind: CobblemonPackKind.World, CopyPath: { } copies } => CopiedPlayers(copies),
            { Kind: CobblemonPackKind.World, FolderId: { } folder } => CobblemonWorld.Players(folder).Select(p => p.Uuid),
            _ => [],
        };
        return [.. uuids.Select(uuid => Get(world.Id + PlayerSeparator + uuid)).OfType<CobblemonEntry>()];
    }

    /// <summary>The file a copied world keeps one player in.</summary>
    public static string CopiedPlayerFile(string copies, string uuid) => Path.Combine(copies, uuid + ".cobblemon");

    private static IEnumerable<string> CopiedPlayers(string copies)
    {
        if (!Directory.Exists(copies)) return [];
        return Directory.EnumerateFiles(copies)
            .Where(f => Path.GetExtension(f).Equals(".cobblemon", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Where(uuid => Guid.TryParse(uuid, out _))
            .Order(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The copy of another PC's world named <paramref name="name"/>, added (keeping its players in a new
    /// folder under <paramref name="copiesRoot"/>) when there is none yet.
    /// </summary>
    public CobblemonEntry WorldCopy(string name, string copiesRoot)
    {
        lock (_gate)
        {
            if (Load().FirstOrDefault(e => e is { Kind: CobblemonPackKind.World, CopyPath: not null } && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known)
                return known;
        }
        var entry = Add(name, CobblemonPackKind.World, null, null, null) with { CopyPath = Path.Combine(copiesRoot, Guid.NewGuid().ToString("N")) };
        Update(entry);
        return entry;
    }

    /// <summary>The player's UUID in a world player's entry or document id; null for any other.</summary>
    public static string? PlayerOf(string idOrDocumentId) =>
        idOrDocumentId.IndexOf(PlayerSeparator) is var at and >= 0 ? idOrDocumentId[(at + 1)..] : null;

    /// <summary>
    /// An entry by id. A world's player (<c>&lt;world id&gt;/&lt;uuid&gt;</c>) comes back as a save of their
    /// party and PC files, under the world's name and boxes; null once those files are gone.
    /// </summary>
    public CobblemonEntry? Get(string idOrDocumentId)
    {
        var id = IsEntry(idOrDocumentId) ? idOrDocumentId[Prefix.Length..] : idOrDocumentId;
        var split = id.IndexOf(PlayerSeparator);
        CobblemonEntry? entry;
        lock (_gate) entry = Load().FirstOrDefault(e => e.Id == (split < 0 ? id : id[..split]));
        if (split < 0) return entry;
        var uuid = id[(split + 1)..];
        if (entry is not { Kind: CobblemonPackKind.World } || !Guid.TryParse(uuid, out _)) return null;
        if (entry.CopyPath is { } copies)
        {
            var file = CopiedPlayerFile(copies, uuid);
            return File.Exists(file)
                ? new CobblemonEntry { Id = id, Name = entry.Name, Kind = CobblemonPackKind.Save, CopyPath = file, Boxes = entry.Boxes }
                : null;
        }
        if (entry.FolderId is not { } folder || CobblemonWorld.Player(folder, uuid) is not { } player) return null;
        return new CobblemonEntry
        {
            Id = id,
            Name = entry.Name,
            Kind = CobblemonPackKind.Save,
            PartyPath = player.PartyPath,
            PcPath = player.PcPath,
            Boxes = entry.Boxes,
        };
    }

    /// <summary>
    /// An entry's file name in the PKForge folder, below its Cobblemon folder: "&lt;name&gt;.cobblemon", or for a
    /// world's player "&lt;world&gt;/&lt;uuid&gt;.cobblemon" (by UUID, the same on every PC whatever it can name them).
    /// </summary>
    public static string SyncName(CobblemonEntry entry) => PlayerOf(entry.Id) is { } uuid
        ? $"{entry.Name}/{uuid}.cobblemon"
        : $"{entry.Name}.cobblemon";

    /// <summary>A sync name as the folder spells it (each part made safe), for comparing.</summary>
    public static string FolderSpelling(string syncName) => string.Join('/', syncName.Split('/').Select(PkFileExport.SafeFileName));

    /// <summary>True when the file at <paramref name="syncName"/> belonged to an entry taken off this PC's list.</summary>
    public bool WasRemoved(string syncName)
    {
        lock (_gate) return Removed().Contains(FolderSpelling(syncName));
    }

    /// <summary>The sync names an entry has: one, or one per player of a world.</summary>
    private IReadOnlyList<string> SyncNames(CobblemonEntry entry) =>
        entry.Kind == CobblemonPackKind.World ? [.. PlayersOf(entry).Select(SyncName)] : [SyncName(entry)];

    public CobblemonEntry Add(string name, CobblemonPackKind kind, string? partyPath, string? pcPath, string? folderId)
    {
        var entry = new CobblemonEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(name) ? "Cobblemon" : name.Trim(),
            Kind = kind,
            PartyPath = partyPath,
            PcPath = pcPath,
            FolderId = folderId,
        };
        lock (_gate)
        {
            Load().Add(entry);
            Save();
            // Its name is in use again: what it puts in the folder is its own.
            var spelled = FolderSpelling(entry.Name);
            if (Removed().RemoveWhere(n => n.Equals(spelled + ".cobblemon", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith(spelled + "/", StringComparison.OrdinalIgnoreCase)) > 0)
                SaveRemoved();
        }
        return entry;
    }

    /// <summary>Adds a world kept only as PKForge's own copy (<see cref="CobblemonEntry.CopyPath"/>).</summary>
    public CobblemonEntry AddCopy(string name, CobblemonPackKind kind, string copyPath, int boxes)
    {
        var entry = Add(name, kind, null, null, null) with { CopyPath = copyPath, Boxes = boxes };
        Update(entry);
        return entry;
    }

    public void Update(CobblemonEntry entry)
    {
        // Renamed: its files under the old name leave the folder, as if it had been removed.
        if (Get(entry.Id) is { } before && before.Name != entry.Name) Forget(SyncNames(before));
        lock (_gate)
        {
            var list = Load();
            var at = list.FindIndex(e => e.Id == entry.Id);
            if (at < 0) return;
            list[at] = entry;
            Save();
        }
    }

    /// <summary>Takes an entry off the list; its files leave the PKForge folder at the next sync. Its own files are never touched.</summary>
    public void Remove(string id)
    {
        if (Get(id) is { } entry) Forget(SyncNames(entry));
        Drop(id);
    }

    /// <summary>Takes an entry off the list without removing it from the folder (it already left there).</summary>
    public void Drop(string id)
    {
        lock (_gate)
        {
            if (Load().RemoveAll(e => e.Id == id) > 0) Save();
        }
    }

    private void Forget(IEnumerable<string> syncNames)
    {
        lock (_gate)
        {
            var added = false;
            foreach (var name in syncNames) added |= Removed().Add(FolderSpelling(name));
            if (added) SaveRemoved();
        }
    }

    private HashSet<string> Removed()
    {
        if (_removed is not null) return _removed;
        try
        {
            _removed = new(File.Exists(_removedPath) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_removedPath)) ?? [] : [],
                StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is JsonException or IOException)
        {
            _removed = new(StringComparer.OrdinalIgnoreCase);
        }
        return _removed;
    }

    private void SaveRemoved()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_removedPath)!);
        var temp = _removedPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_removed!.Order(StringComparer.OrdinalIgnoreCase), Json));
        File.Move(temp, _removedPath, overwrite: true);
    }

    private List<CobblemonEntry> Load()
    {
        if (_entries is not null) return _entries;
        try
        {
            _entries = File.Exists(path) ? JsonSerializer.Deserialize<List<CobblemonEntry>>(File.ReadAllText(path), Json) ?? [] : [];
        }
        catch (Exception error) when (error is JsonException or IOException)
        {
            _entries = [];
        }
        return _entries;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_entries, Json));
        File.Move(temp, path, overwrite: true);
    }
}
