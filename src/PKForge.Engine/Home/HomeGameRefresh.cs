using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// Brings a game copy up to date with HOME's copy when HOME moved on (played on the Switch). It
/// starts from the game copy itself, so everything only it has stays exactly as it was: its PID,
/// held item, met data, ball, and the format's own fields. HOME's newer data is laid on top:
/// evolution, EXP, moves, EVs and nickname. What the game cannot hold is left out and said: a
/// move newer than the game, an evolution into a species it does not have.
/// </summary>
public static class HomeGameRefresh
{
    /// <summary>The updated game copy (same format as <paramref name="game"/>), or null with a reason.</summary>
    public static PKM? Build(HomeEntity home, PKM game, out IReadOnlyList<string> applied, out IReadOnlyList<string> leftOut, out string? refusal)
    {
        var done = new List<string>();
        var dropped = new List<string>();
        applied = done;
        leftOut = dropped;
        refusal = null;
        var held = home.ToGameFormat() ?? home.Pokemon;
        if (!HomeMatcher.SameFamily(held, game))
        {
            refusal = "HOME's copy is not of this Pokémon's family.";
            return null;
        }
        var copy = game.Clone();

        if (held.Species != copy.Species && HomeDiff.IsLaterEvolution(held, copy, game))
        {
            if (held.Species <= copy.MaxSpeciesID && HomeUpdateBuilder.PresentInGame(copy, held.Species))
            {
                done.Add($"evolved into {PokemonHistoryService.Name(held.Species)}");
                copy.Species = held.Species;
                copy.Form = 0;
                if (copy.Format >= 3 && !copy.IsNicknamed)
                    copy.Nickname = SpeciesName.GetSpeciesNameGeneration(copy.Species, copy.Language, copy.Format);
            }
            else dropped.Add($"its evolution into {PokemonHistoryService.Name(held.Species)}, which this game does not have");
        }

        if (held.EXP > copy.EXP)
        {
            // An older game's own level cap holds (Gen 1–2 stop at 100 like the rest, but the EXP
            // table is the game's): the EXP is HOME's, the level read from it.
            var level = Experience.GetLevel(held.EXP, copy.PersonalInfo.EXPGrowth);
            copy.CurrentLevel = level;
            copy.EXP = Math.Min(held.EXP, Experience.GetEXP(Experience.MaxLevel, copy.PersonalInfo.EXPGrowth));
            done.Add($"level {level}");
        }

        var moves = PokemonHistoryService.Moves(held).Where(m => m != 0).ToArray();
        var fits = moves.Where(m => m <= copy.MaxMoveID).ToArray();
        dropped.AddRange(moves.Except(fits).Select(m => $"{PokemonHistoryService.MoveName(m)} (not in this game)"));
        var current = PokemonHistoryService.Moves(copy).Where(m => m != 0).ToArray();
        if (fits.Length > 0 && !fits.ToHashSet().SetEquals(current))
        {
            copy.Move1 = fits.ElementAtOrDefault(0);
            copy.Move2 = fits.ElementAtOrDefault(1);
            copy.Move3 = fits.ElementAtOrDefault(2);
            copy.Move4 = fits.ElementAtOrDefault(3);
            copy.HealPP();
            done.Add("its moves");
        }

        if (copy.Format >= 3)
        {
            var evs = PokemonHistoryService.Evs(held);
            var mine = PokemonHistoryService.Evs(copy);
            // Only raised, never lowered: an older game's points past HOME's 252 cap stay.
            var merged = Enumerable.Range(0, 6).Select(i => Math.Max(mine[i], evs[i])).ToArray();
            if (!merged.SequenceEqual(mine) && merged.Sum() <= (copy.Format >= 6 ? EffortValues.Max510 : 510))
            {
                copy.SetEVs(merged);
                done.Add("its EVs");
            }
        }

        if (held.IsNicknamed && held.Nickname != copy.Nickname)
        {
            if (held.Nickname.Length <= copy.MaxStringLengthNickname)
            {
                copy.IsNicknamed = true;
                copy.Nickname = held.Nickname;
                done.Add($"nickname {held.Nickname}");
            }
            else dropped.Add($"the nickname {held.Nickname}, too long for this game");
        }

        if (done.Count == 0)
        {
            refusal = "HOME's copy has nothing this game can take.";
            return null;
        }
        copy.ResetPartyStats();
        copy.RefreshChecksum();
        return copy;
    }
}
