using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// Let's Go knows only part of the move list. A Pokémon arriving there keeps every move the game has,
/// in its order, and each move the game does not have is left blank: nothing is put in its place.
/// </summary>
internal static class LetsGoMoves
{
    private static readonly Lazy<HashSet<ushort>> Allowed = new(() =>
        [.. new FilteredGameDataSource(new SAV7b(), GameInfo.Sources).Moves.Select(m => (ushort)m.Value).Where(m => m != 0)]);

    internal static bool Has(ushort move) => move != 0 && Allowed.Value.Contains(move);

    /// <summary>
    /// Sets <paramref name="pk"/>'s moves to those of <paramref name="moves"/> Let's Go has, blank after
    /// them, and clears relearn moves it does not have. Returns the moves left out (none when all fit).
    /// </summary>
    internal static IReadOnlyList<ushort> Fit(PB7 pk, ReadOnlySpan<ushort> moves, ReadOnlySpan<int> ppUps)
    {
        var kept = new List<(ushort Move, int PPUps)>(4);
        var dropped = new List<ushort>();
        for (var i = 0; i < moves.Length; i++)
        {
            var move = moves[i];
            if (move == 0 || kept.Any(k => k.Move == move)) continue;
            if (Has(move)) kept.Add((move, i < ppUps.Length ? ppUps[i] : 0));
            else dropped.Add(move);
        }
        Span<ushort> set = stackalloc ushort[4];
        for (var i = 0; i < kept.Count && i < 4; i++) set[i] = kept[i].Move;
        pk.SetMoves(set);
        pk.Move1_PPUps = kept.Count > 0 ? kept[0].PPUps : 0;
        pk.Move2_PPUps = kept.Count > 1 ? kept[1].PPUps : 0;
        pk.Move3_PPUps = kept.Count > 2 ? kept[2].PPUps : 0;
        pk.Move4_PPUps = kept.Count > 3 ? kept[3].PPUps : 0;
        pk.HealPP();

        if (!Has(pk.RelearnMove1)) pk.RelearnMove1 = 0;
        if (!Has(pk.RelearnMove2)) pk.RelearnMove2 = 0;
        if (!Has(pk.RelearnMove3)) pk.RelearnMove3 = 0;
        if (!Has(pk.RelearnMove4)) pk.RelearnMove4 = 0;
        pk.RefreshChecksum();
        return dropped;
    }
}
