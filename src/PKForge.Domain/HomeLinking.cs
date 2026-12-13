namespace PKForge.Domain;

/// <summary>Where a check found a HOME Pokémon in a game or the Bank: the link it would make there.</summary>
public sealed record HomeLinkCandidate(HomeLink Link);

/// <summary>
/// The rules that keep HOME's links honest, one check at a time:
/// <list type="bullet">
/// <item>One link per HOME Pokémon. When it moves (in its save, to another game, to the Bank) the
/// link moves with it rather than a second one being made.</item>
/// <item>A link whose Pokémon is no longer found in any game or the Bank is removed. Only when its
/// save was actually read: a save that could not be read this time says nothing.</item>
/// <item>A loose link (<see cref="HomeMatchKind.Likely"/>, the old Game Boy rule: same trainer and
/// family) is dropped: the check links that Pokémon again only where it matches exactly.</item>
/// <item>A HOME Pokémon that has left HOME (not in the latest whole-HOME read) keeps no link: its game
/// copy is then a Pokémon HOME does not have, so it is listed as needing importing.</item>
/// </list>
/// </summary>
public static class HomeLinking
{
    /// <param name="existing">The links kept so far (older data may hold several per HOME Pokémon).</param>
    /// <param name="found">Where this check found HOME Pokémon (exact matches, followed conversions…).</param>
    /// <param name="copyFound">Whether a save (document id) holds a Pokémon (soul) right now.</param>
    /// <param name="documentsRead">The saves read this check ("bank" included).</param>
    /// <param name="inHome">Whether a HOME Pokémon (tracker) is in HOME as of the latest read.</param>
    public static IReadOnlyList<HomeLink> Resolve(IEnumerable<HomeLink> existing, IEnumerable<HomeLinkCandidate> found,
        Func<string, string, bool> copyFound, IReadOnlySet<string> documentsRead, Func<ulong, bool> inHome)
    {
        var old = existing.Where(l => l.Match != HomeMatchKind.Likely).GroupBy(l => l.Tracker).ToDictionary(g => g.Key, g => g.ToList());
        var fresh = found.GroupBy(c => c.Link.Tracker).ToDictionary(g => g.Key, g => g.Select(c => c.Link).ToList());
        var result = new List<HomeLink>();
        var taken = new HashSet<(string, string)>();
        foreach (var tracker in old.Keys.Union(fresh.Keys).Order())
        {
            if (!inHome(tracker)) continue;
            var before = old.GetValueOrDefault(tracker) ?? [];
            var here = fresh.GetValueOrDefault(tracker) ?? [];
            var chosen =
                // Still where it was: it stays linked there.
                before.Where(l => copyFound(l.DocumentId, l.Soul)).OrderBy(l => l.Confirmed ? 0 : 1).ThenByDescending(l => l.LinkedUtc).FirstOrDefault()
                // Moved: the link follows it, preferring the save it was in and the surest match.
                ?? here.Where(l => !taken.Contains((l.DocumentId, l.Soul)))
                    .OrderBy(l => before.Any(b => b.DocumentId == l.DocumentId) ? 0 : 1).ThenBy(l => Rank(l.Match)).FirstOrDefault()
                // Its save could not be read this time: nothing is known, so it is kept.
                ?? before.Where(l => !documentsRead.Contains(l.DocumentId)).OrderByDescending(l => l.LinkedUtc).FirstOrDefault();
            if (chosen is null) continue; // nowhere to be found: the link goes
            // A link that moved keeps what it knew (confirmation, the update it waits for).
            if (!before.Contains(chosen) && before.FirstOrDefault() is { } was && was.Confirmed && !chosen.Confirmed && chosen.Match != HomeMatchKind.Likely)
                chosen = chosen with { Confirmed = true };
            if (!before.Contains(chosen) && before.FirstOrDefault(b => b.UpdateHash is not null) is { } waiting)
                chosen = chosen with { UpdateHash = waiting.UpdateHash };
            if (!before.Contains(chosen) && before.FirstOrDefault(b => b.Discarded is not null) is { } discarded)
                chosen = chosen with { Discarded = discarded.Discarded };
            if (!taken.Add((chosen.DocumentId, chosen.Soul))) continue; // one game Pokémon, one HOME Pokémon
            result.Add(chosen);
        }
        return result;
    }

    private static int Rank(HomeMatchKind kind) => kind switch
    {
        HomeMatchKind.Manual => 0,
        HomeMatchKind.Copied => 1,
        HomeMatchKind.Tracker => 2,
        HomeMatchKind.Exact => 3,
        HomeMatchKind.Followed => 4,
        _ => 5,
    };
}
