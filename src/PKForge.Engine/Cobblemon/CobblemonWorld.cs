namespace PKForge.Engine.Cobblemon;

/// <summary>One player's Cobblemon files in a world: their party, their PC, or both.</summary>
public sealed record CobblemonWorldPlayer(string Uuid, string? PartyPath, string? PcPath);

/// <summary>
/// A Minecraft world's Cobblemon players. Cobblemon keeps each player's Pokémon under the world's
/// <c>pokemon</c> folder, in <c>playerpartystore</c> and <c>pcstore</c>, each split into folders named
/// after the first two characters of the player's UUID; one such folder can hold several players.
/// </summary>
public static class CobblemonWorld
{
    public const string PartyStore = "playerpartystore";
    public const string PcStore = "pcstore";

    /// <summary>The world's <c>pokemon</c> folder, whether the world or that folder itself was picked; null when neither has Cobblemon's stores.</summary>
    public static string? PokemonFolder(string folder)
    {
        try
        {
            foreach (var candidate in new[] { Path.Combine(folder, "pokemon"), folder })
                if (Directory.Exists(Path.Combine(candidate, PartyStore)) || Directory.Exists(Path.Combine(candidate, PcStore))) return candidate;
        }
        catch (ArgumentException) { }
        return null;
    }

    public static bool IsWorld(string folder) => PokemonFolder(folder) is not null;

    /// <summary>Every player with a party or PC file, in UUID order.</summary>
    public static IReadOnlyList<CobblemonWorldPlayer> Players(string folder)
    {
        if (PokemonFolder(folder) is not { } pokemon) return [];
        var party = Files(Path.Combine(pokemon, PartyStore));
        var pc = Files(Path.Combine(pokemon, PcStore));
        return [.. party.Keys.Union(pc.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(uuid => new CobblemonWorldPlayer(uuid, party.GetValueOrDefault(uuid), pc.GetValueOrDefault(uuid)))];
    }

    public static CobblemonWorldPlayer? Player(string folder, string uuid) =>
        Players(folder).FirstOrDefault(p => p.Uuid.Equals(uuid, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The players' names: from the name cache beside the world (a server's usercache.json, or the
    /// launcher's above a single-player world), then asked of Mojang for the rest when
    /// <paramref name="lookup"/> is given. A player no one can name is left out.
    /// </summary>
    public static async Task<Dictionary<string, string>> NamesAsync(IReadOnlyList<CobblemonWorldPlayer> players, CobblemonPlayerNames? lookup,
        CancellationToken cancellationToken = default)
    {
        var names = CobblemonFileAccess.NamesBeside(players.Select(p => p.PartyPath ?? p.PcPath).FirstOrDefault());
        var unknown = players.Select(p => p.Uuid).Where(uuid => !names.ContainsKey(uuid)).ToList();
        if (lookup is not null && unknown.Count > 0)
            foreach (var (uuid, name) in await lookup.ResolveAsync(unknown, cancellationToken).ConfigureAwait(false))
                names[uuid] = name;
        return names;
    }

    /// <summary>
    /// An entry's name where it stands among the games: its own, or "World · Player" for a world's player
    /// (named from the cache beside the world, else the start of their UUID).
    /// </summary>
    public static string DisplayName(CobblemonEntry entry) => CobblemonSaveStore.PlayerOf(entry.Id) is { } uuid
        ? $"{entry.Name} · {Label(uuid, CobblemonFileAccess.NamesBeside(entry.PartyPath, entry.PcPath))}"
        : entry.Name;

    /// <summary>A player's name for lists and file names: theirs when known, else the start of their UUID.</summary>
    public static string Label(string uuid, IReadOnlyDictionary<string, string> names) =>
        names.TryGetValue(uuid, out var name) ? name : uuid[..Math.Min(8, uuid.Length)];

    /// <summary>A store's <c>&lt;uuid&gt;.dat</c> files by UUID, from every two-letter folder in it.</summary>
    private static Dictionary<string, string> Files(string store)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(store)) return files;
        try
        {
            foreach (var prefix in Directory.EnumerateDirectories(store))
                foreach (var file in Directory.EnumerateFiles(prefix))
                {
                    // Only "<uuid>.dat": not Cobblemon's .dat.old copies or anything else beside them.
                    if (!Path.GetExtension(file).Equals(".dat", StringComparison.OrdinalIgnoreCase)) continue;
                    var uuid = Path.GetFileNameWithoutExtension(file);
                    if (!Guid.TryParse(uuid, out _)) continue;
                    // Where a UUID turns up twice, the file in the folder named after it is Cobblemon's.
                    var home = Path.GetFileName(prefix).Equals(uuid[..2], StringComparison.OrdinalIgnoreCase);
                    if (home || !files.ContainsKey(uuid)) files[uuid] = file;
                }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return files;
    }
}
