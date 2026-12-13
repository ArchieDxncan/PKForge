using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// What one side of a link has that the other does not, in plain words: evolved, levels and
/// EXP, moves, EVs, a new nickname, friendship, ribbons. <see cref="Compare"/> gives what the game
/// copy has that HOME's copy lacks (HOME is behind); <see cref="CompareHome"/> what HOME's copy has
/// that the game copy lacks (the game copy is behind). Both come from one comparison of the two
/// copies as they are now, so a link made when they already differed (linked after play, or
/// followed to a new game) still shows the difference:
/// <list type="bullet">
/// <item>Evolution, EXP and EVs tell the side ahead on their own: a later evolution, more EXP, more
/// EVs in a stat (both capped at 252, as HOME holds them).</item>
/// <item>Moves and a nickname differ either way, so the side that changed since the link is the one
/// ahead; when neither changed since, the side with more EXP is, and with equal EXP the difference is
/// a conversion's (an older format's own text or moves), not play.</item>
/// <item>Friendship and ribbons do not survive a move between formats, so they count only on the game
/// side and only since the link.</item>
/// <item>HOME's side counts only what updating the game copy from HOME can bring into that game
/// (<see cref="HomeGameRefresh"/>), so an update always clears it.</item>
/// </list>
/// </summary>
public static class HomeDiff
{
    private static readonly string[] Stats = ["HP", "Atk", "Def", "SpA", "SpD", "Spe"];

    /// <summary>What the game copy has that HOME's copy lacks. <paramref name="baseline"/> and
    /// <paramref name="homeAtLink"/> are the two copies as they were when linked.</summary>
    /// <summary>Every move that was an HM in some game (Gen 1 to Gen 4), which never counts as a change.</summary>
    internal static readonly HashSet<ushort> HmMoves =
    [
        (ushort)Move.Cut, (ushort)Move.Fly, (ushort)Move.Surf, (ushort)Move.Strength, (ushort)Move.Flash,
        (ushort)Move.Whirlpool, (ushort)Move.RockSmash, (ushort)Move.Waterfall, (ushort)Move.Dive,
        (ushort)Move.Defog, (ushort)Move.RockClimb,
    ];

    public static IReadOnlyList<HomeChange> Compare(HomeEntity home, PKM game, HomeBaseline? baseline = null, HomeBaseline? homeAtLink = null) =>
        Diff(home, game, baseline, homeAtLink).Game;

    /// <summary>What HOME's copy has that the game copy lacks (and an update from HOME can bring).</summary>
    public static IReadOnlyList<HomeChange> CompareHome(HomeEntity home, PKM game, HomeBaseline? homeAtLink, HomeBaseline? baseline = null) =>
        Diff(home, game, baseline, homeAtLink).Home;

    private static (List<HomeChange> Game, List<HomeChange> Home) Diff(HomeEntity home, PKM game, HomeBaseline? gameStart, HomeBaseline? homeStart)
    {
        var held = home.ToGameFormat() ?? home.Pokemon;
        var mine = new List<HomeChange>();
        var theirs = new List<HomeChange>();
        // Who played more, for a difference neither side recorded making: 1 the game, -1 HOME, 0 neither.
        var played = game.EXP.CompareTo(held.EXP);

        // Evolution: the later species is ahead (HOME's only when the game has that species).
        if (held.Species != game.Species)
        {
            if (IsLaterEvolution(game, held, game))
                mine.Add(new(HomeChangeKind.Evolved, $"Evolved: {PokemonHistoryService.Name(held.Species)} → {PokemonHistoryService.Name(game.Species)}"));
            else if (IsLaterEvolution(held, game, game) && held.Species <= game.MaxSpeciesID && HomeUpdateBuilder.PresentInGame(game, held.Species))
                theirs.Add(new(HomeChangeKind.Evolved, $"Evolved in HOME: {PokemonHistoryService.Name(game.Species)} → {PokemonHistoryService.Name(held.Species)}"));
        }

        // EXP: more is ahead, whatever either had when linked.
        var growth = game.PersonalInfo.EXPGrowth;
        if (game.EXP != held.EXP)
        {
            var (ahead, behind, side, where) = game.EXP > held.EXP ? (game, held, mine, "") : (held, game, theirs, " in HOME");
            var from = Experience.GetLevel(behind.EXP, growth);
            var to = Experience.GetLevel(ahead.EXP, growth);
            side.Add(new(HomeChangeKind.Level, to > from
                ? $"Level {from} → {to}{where}"
                : $"+{ahead.EXP - behind.EXP:N0} EXP{where} (still level {to})"));
        }

        // Moves, as far as the game's format holds them.
        var maxMove = game.MaxMoveID;
        // HM moves are left out: a game teaches them to get around, not as the Pokémon's own moves.
        HashSet<ushort> Fit(IEnumerable<ushort> moves) => [.. moves.Where(m => m != 0 && m <= maxMove && !HmMoves.Contains(m))];
        var gameMoves = Fit(PokemonHistoryService.Moves(game));
        var homeMoves = Fit(PokemonHistoryService.Moves(held));
        if (!gameMoves.SetEquals(homeMoves) && homeMoves.Count > 0)
        {
            var gameMoved = gameStart is null || !gameMoves.SetEquals(Fit(gameStart.Moves.Select(m => (ushort)m)));
            var homeMoved = homeStart is not null && !homeMoves.SetEquals(Fit(homeStart.Moves.Select(m => (ushort)m)));
            if (Side(gameMoved, homeMoved, played) is { } toGame)
            {
                var (now, other, side, where) = toGame ? (gameMoves, homeMoves, mine, "") : (homeMoves, gameMoves, theirs, " in HOME");
                var parts = new List<string>();
                if (now.Except(other).ToArray() is { Length: > 0 } learned) parts.Add("learned " + string.Join(", ", learned.Select(PokemonHistoryService.MoveName)));
                if (other.Except(now).ToArray() is { Length: > 0 } forgot) parts.Add("forgot " + string.Join(", ", forgot.Select(PokemonHistoryService.MoveName)));
                side.Add(new(HomeChangeKind.Moves, $"Moves{where}: " + string.Join("; ", parts)));
            }
        }

        // EVs: more in a stat is ahead. HOME caps a stat at 252: the older games' extra points never reach it.
        if (game.Format >= 3)
        {
            static int[] Capped(IEnumerable<int> evs) => [.. evs.Select(v => Math.Min(v, EffortValues.Max252))];
            var gameEvs = Capped(PokemonHistoryService.Evs(game));
            var homeEvs = Capped(PokemonHistoryService.Evs(held));
            var gains = Enumerable.Range(0, 6).Where(i => gameEvs[i] > homeEvs[i]).Select(i => $"{Stats[i]} +{gameEvs[i] - homeEvs[i]}").ToArray();
            if (gains.Length > 0) mine.Add(new(HomeChangeKind.EffortValues, "EVs: " + string.Join(", ", gains)));
            // An update raises the game's EVs to HOME's only while the total stays within the game's limit.
            var merged = Enumerable.Range(0, 6).Select(i => Math.Max(PokemonHistoryService.Evs(game)[i], homeEvs[i])).Sum();
            var homeGains = Enumerable.Range(0, 6).Where(i => homeEvs[i] > gameEvs[i]).Select(i => $"{Stats[i]} +{homeEvs[i] - gameEvs[i]}").ToArray();
            if (homeGains.Length > 0 && merged <= (game.Format >= 6 ? EffortValues.Max510 : 510))
                theirs.Add(new(HomeChangeKind.EffortValues, "EVs in HOME: " + string.Join(", ", homeGains)));
        }

        // Nickname: either side may rename, so the side that changed since the link is ahead. Before
        // Gen 6 a game writes names in its own text, so a difference with no recorded change is the
        // conversion's.
        var gameName = game.IsNicknamed ? game.Nickname : "";
        var homeName = held.IsNicknamed ? held.Nickname : "";
        if (gameName != homeName)
        {
            var gameRenamed = gameStart is not null && gameName != gameStart.Nickname;
            var homeRenamed = homeStart is not null && homeName != homeStart.Nickname;
            var toGame = Side(gameRenamed, homeRenamed, game.Format >= 6 ? played : 0);
            if (toGame == true && gameName.Length > 0)
                mine.Add(new(HomeChangeKind.Nickname, homeName.Length > 0 ? $"Nickname: {homeName} → {gameName}" : $"Nicknamed {gameName}"));
            else if (toGame == false && homeName.Length > 0 && homeName.Length <= game.MaxStringLengthNickname)
                theirs.Add(new(HomeChangeKind.Nickname, gameName.Length > 0 ? $"Nickname in HOME: {gameName} → {homeName}" : $"Nicknamed {homeName} in HOME"));
        }

        if (gameStart is not null)
        {
            // A move to a new format resets friendship: it counts only against the game copy's own start.
            if (game.Format >= 2 && held.Format >= 2 && game.OriginalTrainerFriendship > gameStart.Friendship
                && game.OriginalTrainerFriendship > held.OriginalTrainerFriendship)
                mine.Add(new(HomeChangeKind.Friendship, $"Friendship {gameStart.Friendship} → {game.OriginalTrainerFriendship}"));

            if (game.Format >= 3)
            {
                var had = gameStart.Ribbons.ToHashSet(StringComparer.Ordinal);
                var homeHas = PokemonHistoryService.RibbonNames(held).ToHashSet(StringComparer.Ordinal);
                var gained = PokemonHistoryService.RibbonNames(game).Count(r => !had.Contains(r) && !homeHas.Contains(r));
                if (gained > 0) mine.Add(new(HomeChangeKind.Ribbons, gained == 1 ? "Earned 1 ribbon" : $"Earned {gained} ribbons"));
            }
        }
        return (mine, theirs);
    }

    /// <summary>The side ahead for a difference either side may have made: true the game, false
    /// HOME, null when it cannot be told (both changed it counts for both, through the caller's
    /// lists; neither changed it, the side that played more; equal play: the conversion's).</summary>
    private static bool? Side(bool gameChanged, bool homeChanged, int played) => (gameChanged, homeChanged) switch
    {
        (true, false) => true,
        (false, true) => false,
        (true, true) => played >= 0,
        _ => played == 0 ? null : played > 0,
    };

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
