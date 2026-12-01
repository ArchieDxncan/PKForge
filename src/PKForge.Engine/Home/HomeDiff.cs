using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// What one side of a link has that the other does not, in plain words: evolved, levels and
/// EXP, moves learned or forgotten, EVs, a new nickname, friendship, ribbons. It works both
/// ways. <see cref="Compare"/> gives what the game copy did that HOME's copy lacks (HOME is
/// behind). <see cref="CompareHome"/> gives what HOME's copy has that the game copy lacks (the
/// game copy is behind).
/// <para>
/// Each side is measured from its own starting point when the link has one (the game copy and
/// HOME's copy as they were when linked), because a conversion to an older format rewrites
/// moves, EVs and ribbons on its own. A change also stops counting once the other side has it,
/// so re-importing to HOME, or updating the game copy from HOME, clears it at the next check.
/// Evolution and EXP need no starting point: a later evolution and more EXP are always ahead.
/// </para>
/// </summary>
public static class HomeDiff
{
    private static readonly string[] Stats = ["HP", "Atk", "Def", "SpA", "SpD", "Spe"];

    /// <summary>What the game copy did since it was linked that HOME's copy does not have.</summary>
    public static IReadOnlyList<HomeChange> Compare(HomeEntity home, PKM game, HomeBaseline? baseline = null)
    {
        var held = home.ToGameFormat() ?? home.Pokemon;
        // Without a starting point the game copy is measured against HOME itself.
        var start = baseline ?? HomeMatcher.Baseline(held, game.MaxMoveID);
        return Ahead(now: game, other: held, start, game, inHome: false);
    }

    /// <summary>What HOME's copy has that the game copy does not: changes made on the Switch since
    /// the link. Without <paramref name="homeAtLink"/> only evolution and EXP can be told.</summary>
    public static IReadOnlyList<HomeChange> CompareHome(HomeEntity home, PKM game, HomeBaseline? homeAtLink)
    {
        var held = home.ToGameFormat() ?? home.Pokemon;
        return Ahead(now: held, other: game, homeAtLink, game, inHome: true);
    }

    /// <summary>
    /// What <paramref name="now"/> has over <paramref name="start"/> (its own starting point) that
    /// <paramref name="other"/> does not have too. Moves are only those the game's format can hold.
    /// </summary>
    private static List<HomeChange> Ahead(PKM now, PKM other, HomeBaseline? start, PKM game, bool inHome)
    {
        var changes = new List<HomeChange>();
        var where = inHome ? " in HOME" : "";

        if (now.Species != other.Species && IsLaterEvolution(now, other, game))
            changes.Add(new(HomeChangeKind.Evolved,
                $"Evolved{where}: {PokemonHistoryService.Name(other.Species)} → {PokemonHistoryService.Name(now.Species)}"));

        // More EXP than the other copy is always ahead, whatever either had when they were linked:
        // a copy already ahead then (linked after play, or followed to a new game) is still ahead.
        var growth = game.PersonalInfo.EXPGrowth;
        if (now.EXP > other.EXP)
        {
            var from = Experience.GetLevel(other.EXP, growth);
            var to = Experience.GetLevel(now.EXP, growth);
            changes.Add(new(HomeChangeKind.Level, to > from
                ? $"Level {from} → {to}{where}"
                : $"+{now.EXP - other.EXP:N0} EXP{where} (still level {to})"));
        }

        if (start is null) return changes;

        var maxMove = game.MaxMoveID;
        var before = start.Moves.Select(m => (ushort)m).Where(m => m <= maxMove).ToHashSet();
        var mine = PokemonHistoryService.Moves(now).Where(m => m != 0 && m <= maxMove).ToHashSet();
        var theirs = PokemonHistoryService.Moves(other).Where(m => m != 0).ToHashSet();
        var learned = mine.Where(m => !before.Contains(m) && !theirs.Contains(m)).ToArray();
        var forgot = before.Where(m => !mine.Contains(m) && theirs.Contains(m)).ToArray();
        if (learned.Length > 0 || forgot.Length > 0)
        {
            var parts = new List<string>();
            if (learned.Length > 0) parts.Add("learned " + string.Join(", ", learned.Select(PokemonHistoryService.MoveName)));
            if (forgot.Length > 0) parts.Add("forgot " + string.Join(", ", forgot.Select(PokemonHistoryService.MoveName)));
            changes.Add(new(HomeChangeKind.Moves, $"Moves{where}: " + string.Join("; ", parts)));
        }

        if (game.Format >= 3)
        {
            // HOME caps EVs at 252: the older games' extra points never reach it.
            static int[] Capped(IEnumerable<int> evs) => [.. evs.Select(v => Math.Min(v, EffortValues.Max252))];
            var was = start.EffortValues.Count == 6 ? Capped(start.EffortValues) : new int[6];
            var mineEvs = Capped(PokemonHistoryService.Evs(now));
            var theirEvs = Capped(PokemonHistoryService.Evs(other));
            var gains = Enumerable.Range(0, 6)
                .Where(i => mineEvs[i] > Math.Max(was[i], theirEvs[i]))
                .Select(i => $"{Stats[i]} +{mineEvs[i] - Math.Max(was[i], theirEvs[i])}").ToArray();
            if (gains.Length > 0) changes.Add(new(HomeChangeKind.EffortValues, $"EVs{where}: " + string.Join(", ", gains)));
        }

        if (now.IsNicknamed && !string.Equals(now.Nickname, start.Nickname, StringComparison.Ordinal)
            && !string.Equals(now.Nickname, other.Nickname, StringComparison.Ordinal))
            changes.Add(new(HomeChangeKind.Nickname, start.Nickname.Length > 0
                ? $"Nickname{where}: {start.Nickname} → {now.Nickname}"
                : $"Nicknamed {now.Nickname}{where}"));

        // A move to a new format resets friendship, so it only counts against the side's own start.
        if (game.Format >= 2 && now.Format >= 2 && now.OriginalTrainerFriendship > start.Friendship
            && now.OriginalTrainerFriendship > other.OriginalTrainerFriendship && !inHome)
            changes.Add(new(HomeChangeKind.Friendship, $"Friendship {start.Friendship} → {now.OriginalTrainerFriendship}"));

        if (game.Format >= 3)
        {
            var had = start.Ribbons.ToHashSet(StringComparer.Ordinal);
            var otherHas = PokemonHistoryService.RibbonNames(other).ToHashSet(StringComparer.Ordinal);
            var gained = PokemonHistoryService.RibbonNames(now).Count(r => !had.Contains(r) && !otherHas.Contains(r));
            if (gained > 0) changes.Add(new(HomeChangeKind.Ribbons, gained == 1 ? $"Earned 1 ribbon{where}" : $"Earned {gained} ribbons{where}"));
        }
        return changes;
    }

    /// <summary>True when <paramref name="later"/> is an evolution of <paramref name="earlier"/>,
    /// judged in the game's data (or the newest data for a species it lacks).</summary>
    internal static bool IsLaterEvolution(PKM later, PKM earlier, PKM game)
    {
        var context = Math.Max(later.Species, earlier.Species) <= game.MaxSpeciesID ? game.Context : EntityContext.Gen9;
        var tree = EvolutionTree.GetEvolutionTree(context);
        return tree.Reverse.GetPreEvolutions(later.Species, later.Form).Any(p => p.Species == earlier.Species)
            || tree.Reverse.GetPreEvolutions(later.Species, 0).Any(p => p.Species == earlier.Species);
    }
}
