namespace PKForge.Domain;

/// <summary>
/// Pokémon History read once and looked up by soul: for work that asks about thousands of Pokémon
/// in a row (the HOME check), where <see cref="IPokemonHistoryStore.Find"/> would read every record
/// for each one. <see cref="Put"/> keeps it current with what the work itself saves.
/// </summary>
public sealed class PokemonHistoryIndex
{
    private readonly Dictionary<string, List<PokemonHistoryRecord>> _bySoul = new(StringComparer.Ordinal);

    public PokemonHistoryIndex(IEnumerable<PokemonHistoryRecord> records)
    {
        foreach (var record in records) Add(record);
    }

    /// <summary>The record of a Pokémon known by any of <paramref name="souls"/>, its copies merged, as the store finds it.</summary>
    public PokemonHistoryRecord? Find(IEnumerable<string> souls)
    {
        var matches = souls.SelectMany(soul => _bySoul.GetValueOrDefault(soul) ?? []).Distinct().ToList();
        return matches.Count == 0 ? null : matches.Skip(1).Aggregate(matches[0], PokemonHistoryRecord.Merge);
    }

    /// <summary>A record just saved: it replaces what was known of its souls.</summary>
    public void Put(PokemonHistoryRecord record)
    {
        foreach (var soul in record.Souls) _bySoul.Remove(soul);
        Add(record);
    }

    private void Add(PokemonHistoryRecord record)
    {
        foreach (var soul in record.Souls)
        {
            if (!_bySoul.TryGetValue(soul, out var list)) _bySoul[soul] = list = [];
            if (!list.Contains(record)) list.Add(record);
        }
    }
}
