using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// What the game copy has done since HOME's copy, in plain words: evolved, gained levels or
/// EXP, learned or forgot moves, trained EVs, was renamed, grew friendlier, earned ribbons.
/// Species and EXP are measured against HOME itself. The rest is measured against the link's
/// baseline when it has one (the copy as it was linked), because a conversion to an older
/// format rewrites moves, EVs and ribbons on its own; without one, against HOME. Only what
/// moved ahead counts: HOME being further along (played on the Switch) is not a game change.
/// </summary>
public static class HomeDiff
{
    public static IReadOnlyList<HomeChange> Compare(HomeEntity home, PKM game, HomeBaseline? baseline = null)
    {
        var changes = new List<HomeChange>();
        var held = home.ToGameFormat() ?? home.Pokemon;

        if (game.Species != held.Species && HomeMatcher.SameFamily(held, game))
            changes.Add(new(HomeChangeKind.Evolved,
                $"Evolved: {PokemonHistoryService.Name(held.Species)} → {PokemonHistoryService.Name(game.Species)}"));

        var growth = game.PersonalInfo.EXPGrowth;
        var since = Math.Max(held.EXP, baseline?.Exp ?? 0);
        if (game.EXP > since)
        {
            var from = Experience.GetLevel(since, growth);
            var to = Experience.GetLevel(game.EXP, growth);
            changes.Add(new(HomeChangeKind.Level, to > from
                ? $"Level {from} → {to}"
                : $"+{game.EXP - since:N0} EXP (still level {to})"));
        }

        // Moves HOME holds that the game's format has no room for were never forgettable there.
        var before = baseline?.Moves.Select(m => (ushort)m).ToArray()
            ?? PokemonHistoryService.Moves(held).Where(m => m != 0 && m <= game.MaxMoveID).ToArray();
        var now = PokemonHistoryService.Moves(game).Where(m => m != 0).ToArray();
        var learned = now.Except(before).ToArray();
        var forgot = before.Except(now).ToArray();
        if (learned.Length > 0 || forgot.Length > 0)
        {
            var parts = new List<string>();
            if (learned.Length > 0) parts.Add("learned " + string.Join(", ", learned.Select(PokemonHistoryService.MoveName)));
            if (forgot.Length > 0) parts.Add("forgot " + string.Join(", ", forgot.Select(PokemonHistoryService.MoveName)));
            changes.Add(new(HomeChangeKind.Moves, "Moves: " + string.Join("; ", parts)));
        }

        if (game.Format >= 3)
        {
            // HOME caps EVs at 252: the older games' extra points never reach it.
            var was = (baseline?.EffortValues.Count == 6 ? baseline.EffortValues.ToArray() : PokemonHistoryService.Evs(held))
                .Select(v => Math.Min(v, EffortValues.Max252)).ToArray();
            var evs = PokemonHistoryService.Evs(game).Select(v => Math.Min(v, EffortValues.Max252)).ToArray();
            string[] stats = ["HP", "Atk", "Def", "SpA", "SpD", "Spe"];
            var gains = Enumerable.Range(0, 6).Where(i => evs[i] > was[i]).Select(i => $"{stats[i]} +{evs[i] - was[i]}").ToArray();
            if (gains.Length > 0) changes.Add(new(HomeChangeKind.EffortValues, "EVs: " + string.Join(", ", gains)));
        }

        var name = baseline is not null ? baseline.Nickname : held.IsNicknamed ? held.Nickname : "";
        if (game.IsNicknamed && !string.Equals(game.Nickname, name, StringComparison.Ordinal))
            changes.Add(new(HomeChangeKind.Nickname, name.Length > 0 ? $"Nickname: {name} → {game.Nickname}" : $"Nicknamed {game.Nickname}"));

        // A move to a new format resets friendship, so it only counts against the link's own baseline.
        if (baseline is not null && game.Format >= 2 && game.OriginalTrainerFriendship > baseline.Friendship)
            changes.Add(new(HomeChangeKind.Friendship, $"Friendship {baseline.Friendship} → {game.OriginalTrainerFriendship}"));

        if (game.Format >= 3)
        {
            var had = (baseline?.Ribbons ?? PokemonHistoryService.RibbonNames(held)).ToHashSet(StringComparer.Ordinal);
            var gained = PokemonHistoryService.RibbonNames(game).Count(r => !had.Contains(r));
            if (gained > 0) changes.Add(new(HomeChangeKind.Ribbons, gained == 1 ? "Earned 1 ribbon" : $"Earned {gained} ribbons"));
        }
        return changes;
    }
}
