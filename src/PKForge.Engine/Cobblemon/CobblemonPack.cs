using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace PKForge.Engine.Cobblemon;

/// <summary>What a Cobblemon entry reads: Cobblemon's own save files, a folder of Transporter 1's .json files,
/// or a whole world (a list of players, each opened as a save; a pack itself is never a world).</summary>
public enum CobblemonPackKind { Save, Legacy, World }

/// <summary>One file of a pack: the party or PC .dat of a Cobblemon save, or one Pokémon's .json.</summary>
public sealed record CobblemonPackFile(string Role, string Name, byte[] Bytes)
{
    public const string Party = "party";
    public const string Pc = "pc";
    public const string Mon = "mon";
}

/// <summary>
/// The files of one Cobblemon entry as one document, so PKForge opens, backs up and writes it like any
/// save: a short header (what it is, its boxes, the players' names), then each file as it is on disk.
/// The app reads the files into a pack and writes a pack back out to the files.
/// </summary>
public sealed class CobblemonPack
{
    private static readonly byte[] Magic = "PKFORGE-COBBLEMON\n"u8.ToArray();

    public required CobblemonPackKind Kind { get; init; }

    /// <summary>The boxes to show: 0 for what the files hold (Cobblemon's 40 at least for a save).</summary>
    public int Boxes { get; init; }

    /// <summary>Players' names by UUID, from the server's user cache: who a Pokémon's trainer is.</summary>
    public IReadOnlyDictionary<string, string> Players { get; init; } = new Dictionary<string, string>();

    public required IReadOnlyList<CobblemonPackFile> Files { get; init; }

    public CobblemonPackFile? File(string role) => Files.FirstOrDefault(f => f.Role == role);

    public static bool IsPack(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Magic);

    public byte[] Write()
    {
        var header = new Header
        {
            Kind = Kind == CobblemonPackKind.Legacy ? "legacy" : "save",
            Boxes = Boxes,
            Players = Players.ToDictionary(p => p.Key, p => p.Value),
            Files = [.. Files.Select(f => new HeaderFile { Role = f.Role, Name = f.Name, Length = f.Bytes.Length })],
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(header);
        var output = new MemoryStream();
        output.Write(Magic);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, json.Length);
        output.Write(length);
        output.Write(json);
        foreach (var file in Files) output.Write(file.Bytes);
        return output.ToArray();
    }

    public static CobblemonPack Read(ReadOnlySpan<byte> bytes)
    {
        if (!IsPack(bytes)) throw new InvalidDataException("This is not a Cobblemon entry.");
        var at = Magic.Length;
        var length = BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);
        at += 4;
        if (length <= 0 || at + length > bytes.Length) throw new InvalidDataException("The Cobblemon entry is damaged.");
        var header = JsonSerializer.Deserialize<Header>(bytes.Slice(at, length)) ?? throw new InvalidDataException("The Cobblemon entry is damaged.");
        at += length;
        var files = new List<CobblemonPackFile>();
        foreach (var file in header.Files ?? [])
        {
            if (file.Length < 0 || at + file.Length > bytes.Length) throw new InvalidDataException("The Cobblemon entry is damaged.");
            files.Add(new CobblemonPackFile(file.Role ?? "", file.Name ?? "", bytes.Slice(at, file.Length).ToArray()));
            at += file.Length;
        }
        return new CobblemonPack
        {
            Kind = header.Kind == "legacy" ? CobblemonPackKind.Legacy : CobblemonPackKind.Save,
            Boxes = header.Boxes,
            Players = header.Players ?? [],
            Files = files,
        };
    }

    /// <summary>
    /// True when two packs hold the same world: the same Minecraft files, byte for byte (a save's party and PC
    /// by role, a legacy folder's files by name). What each PC adds around them (players' names, the boxes
    /// shown, the save files' own names) does not count. False when either is not a pack.
    /// </summary>
    public static bool SameWorld(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.SequenceEqual(b)) return true;
        CobblemonPack first, second;
        try
        {
            first = Read(a);
            second = Read(b);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentOutOfRangeException) { return false; }
        if (first.Kind != second.Kind || first.Files.Count != second.Files.Count) return false;
        var legacy = first.Kind == CobblemonPackKind.Legacy;
        string Key(CobblemonPackFile file) => legacy ? $"{file.Role}/{file.Name.ToUpperInvariant()}" : file.Role;
        var theirs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in second.Files)
            if (!theirs.TryAdd(Key(file), file.Bytes)) return false;
        return first.Files.All(file => theirs.TryGetValue(Key(file), out var bytes) && bytes.AsSpan().SequenceEqual(file.Bytes));
    }

    /// <summary>Players' names from a Minecraft server's usercache.json, or Transporter 1's hyphens.json.</summary>
    public static Dictionary<string, string> ReadPlayerNames(ReadOnlySpan<byte> json)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in doc.RootElement.EnumerateArray())
                    if (entry.TryGetProperty("uuid", out var uuid) && entry.TryGetProperty("name", out var name)
                        && uuid.GetString() is { } u && name.GetString() is { } n)
                        names[u] = n;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    // { "uuid": "name" } or { "name": "uuid" }: whichever side is the UUID.
                    if (entry.Value.ValueKind != JsonValueKind.String) continue;
                    var value = entry.Value.GetString() ?? "";
                    if (Guid.TryParse(entry.Name, out _)) names[entry.Name] = value;
                    else if (Guid.TryParse(value, out _)) names[value] = entry.Name;
                }
            }
        }
        catch (JsonException) { }
        return names;
    }

    private sealed class Header
    {
        public string? Kind { get; set; }
        public int Boxes { get; set; }
        public Dictionary<string, string>? Players { get; set; }
        public List<HeaderFile>? Files { get; set; }
    }

    private sealed class HeaderFile
    {
        public string? Role { get; set; }
        public string? Name { get; set; }
        public int Length { get; set; }
    }

    internal static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
