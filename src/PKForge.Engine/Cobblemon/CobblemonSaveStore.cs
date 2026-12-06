using System.Text.Json;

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
    /// keeps it whole in this one file, and an edit goes back out the same way. Null for every other entry.
    /// </summary>
    public string? CopyPath { get; init; }

    /// <summary>The boxes to show; 0 for what the files hold (Cobblemon's 40 at least for a save).</summary>
    public int Boxes { get; init; }

    /// <summary>The document id PKForge opens it by.</summary>
    public string DocumentId => CobblemonSaveStore.Prefix + Id;
}

/// <summary>The Transporter list, kept in one small json file in PKForge's own folder.</summary>
public sealed class CobblemonSaveStore(string path)
{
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
        [.. All.SelectMany(e => e is { Kind: CobblemonPackKind.World, FolderId: { } folder }
            ? CobblemonWorld.Players(folder).Select(p => Get(e.Id + PlayerSeparator + p.Uuid)).OfType<CobblemonEntry>()
            : [e])];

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
        if (entry is not { Kind: CobblemonPackKind.World, FolderId: { } folder }
            || CobblemonWorld.Player(folder, id[(split + 1)..]) is not { } player) return null;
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
        lock (_gate)
        {
            var list = Load();
            var at = list.FindIndex(e => e.Id == entry.Id);
            if (at < 0) return;
            list[at] = entry;
            Save();
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            if (Load().RemoveAll(e => e.Id == id) > 0) Save();
        }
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
