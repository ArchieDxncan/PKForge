using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// Builds an updated copy of a HOME Pokémon for a Switch game, to deposit into HOME again:
/// HOME's own copy (its tracker, encryption constant, PID, origin, met data and stamps kept) in
/// that game's format, with what the game copy did since laid on top: evolution, EXP, moves
/// (only into the game it is in, or from a pre-Switch game: each Switch game has its own),
/// EVs and nickname. This is not an official transfer: HOME holds the old copy under the same
/// tracker, and may refuse or flag the new one; the app says so before it is placed.
/// </summary>
public static class HomeUpdateBuilder
{
    /// <summary>The updated copy in <paramref name="targetType"/>'s format (a Switch format), or
    /// null with a reason when HOME cannot make a file for that game.</summary>
    public static PKM? Build(HomeEntity home, PKM game, Type targetType, out IReadOnlyList<string> notes, out string? refusal)
    {
        var applied = new List<string>();
        notes = applied;
        refusal = null;
        if (HomeTracking.SwitchFormat(targetType) == HomeGameDataFormat.None)
        {
            refusal = "An updated copy can only be made for a Switch game (Let's Go, Sword/Shield, BDSP, Legends, Scarlet/Violet, Z-A).";
            return null;
        }
        if (home.ToGameFormat(targetType) is not { } copy || copy.GetType() != targetType)
        {
            refusal = $"HOME cannot send {PokemonHistoryService.Name(home.Pokemon.Species)} to that game.";
            return null;
        }

        if (game.Species != copy.Species && HomeMatcher.SameFamily(copy, game))
        {
            if (game.Species <= copy.MaxSpeciesID && PresentInGame(copy, game.Species))
            {
                var from = copy.Species;
                copy.Species = game.Species;
                copy.Form = 0;
                applied.Add($"evolved {PokemonHistoryService.Name(from)} → {PokemonHistoryService.Name(game.Species)}");
            }
            else applied.Add($"{PokemonHistoryService.Name(game.Species)} does not exist in that game; it stays {PokemonHistoryService.Name(copy.Species)}");
        }

        if (game.EXP > copy.EXP)
        {
            var level = Experience.GetLevel(game.EXP, copy.PersonalInfo.EXPGrowth);
            copy.CurrentLevel = level;
            copy.EXP = game.EXP;
            applied.Add($"level {level}");
        }

        var moves = PokemonHistoryService.Moves(game).Where(m => m != 0 && m <= copy.MaxMoveID).ToArray();
        // HOME keeps a moveset for each Switch game: the moves a Switch game copy knows now are that
        // game's, so another Switch game keeps the moves HOME holds for it (its level-up moves where it
        // has never been). An older game's copy has no other moveset: its moves go with it, and so do
        // moves Let's Go has (below), as they always have.
        var ownMoves = copy is PB7 || copy.GetType() == game.GetType() || HomeTracking.SwitchFormat(game.GetType()) == HomeGameDataFormat.None;
        // Let's Go has few of the other games' moves: HOME's Let's Go moves stay unless every move it
        // has now is one Let's Go has, so moves Let's Go lacks never leave it with blanks in their place.
        var fits = copy is not PB7 || moves.All(LetsGoMoves.Has);
        if (ownMoves && fits && moves.Length > 0 && !moves.SequenceEqual(PokemonHistoryService.Moves(copy).Where(m => m != 0)))
        {
            copy.Move1 = moves.ElementAtOrDefault(0);
            copy.Move2 = moves.ElementAtOrDefault(1);
            copy.Move3 = moves.ElementAtOrDefault(2);
            copy.Move4 = moves.ElementAtOrDefault(3);
            copy.HealPP();
            applied.Add("its moves");
        }

        if (game.Format >= 3)
        {
            var evs = PokemonHistoryService.Evs(game).Select(v => Math.Min(v, EffortValues.Max252)).ToArray();
            // 510 in total at most: what an older game allowed past that is trimmed from the end.
            int room = EffortValues.Max510;
            for (var i = 0; i < evs.Length; i++) { evs[i] = Math.Min(evs[i], room); room -= evs[i]; }
            var had = PokemonHistoryService.Evs(copy);
            if (!evs.SequenceEqual(had))
            {
                copy.SetEVs(evs);
                applied.Add("its EVs");
            }
        }

        if (game.IsNicknamed && game.Nickname != copy.Nickname)
        {
            copy.IsNicknamed = true;
            copy.Nickname = game.Nickname;
            applied.Add($"nickname {game.Nickname}");
        }

        copy.ResetPartyStats();
        copy.RefreshChecksum();
        return copy;
    }

    internal static bool PresentInGame(PKM copy, ushort species) => copy switch
    {
        PK9 => PersonalTable.SV.IsPresentInGame(species, 0),
        PA9 => PersonalTable.ZA.IsPresentInGame(species, 0),
        PK8 => PersonalTable.SWSH.IsPresentInGame(species, 0),
        PB8 => PersonalTable.BDSP.IsPresentInGame(species, 0),
        PA8 => PersonalTable.LA.IsPresentInGame(species, 0),
        PB7 => PersonalTable.GG.IsPresentInGame(species, 0),
        _ => true,
    };
}
