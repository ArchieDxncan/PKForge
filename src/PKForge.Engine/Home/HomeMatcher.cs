using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// Tells whether a game's Pokémon is a HOME Pokémon, and how sure that is. The identity facts
/// survive every official move into HOME:
/// <list type="bullet">
/// <item>Gen 3–5 → Gen 6 (Poké Transporter): the old PID becomes the encryption constant (the
/// PID itself may get one bit flipped for the new shiny rule); trainer IDs and IVs carry over.</item>
/// <item>Gen 6–7 → Bank → HOME, and the Switch games: encryption constant and PID are kept, and
/// a Switch-era copy carries HOME's tracker.</item>
/// <item>Gen 1–2 (Virtual Console): PID, encryption constant and IVs are rolled anew. What the
/// transfer keeps exactly must all agree: the species, the trainer ID, the nickname (or none) as
/// the transfer writes it, and the Poké Ball every one arrives in.</item>
/// </list>
/// Every match also needs the same evolution family.
/// </summary>
public static class HomeMatcher
{
    public static HomeMatchKind? Match(HomeEntity home, PKM game)
    {
        var h = home.Pokemon;
        if (game.Species == 0 || game.IsEgg || h.IsEgg) return null;
        if (!SameFamily(h, game)) return null;

        // Two trackers decide alone: different trackers are different Pokémon.
        if (game is IHomeTrack { Tracker: not 0 } track && home.Tracker != 0)
            return track.Tracker == home.Tracker ? HomeMatchKind.Tracker : null;

        if (game.Format >= 6)
            return h.EncryptionConstant == game.EncryptionConstant && h.PID == game.PID ? HomeMatchKind.Exact : null;

        if (game.Format >= 3)
            return h.EncryptionConstant == game.PID && h.TID16 == game.TID16 && h.SID16 == game.SID16 && SameIvs(h, game)
                ? HomeMatchKind.Exact
                : null;

        return game is GBPKM gb && IsVirtualConsole(h.Version) && h.Species == game.Species && h.TID16 == game.TID16
            && h.Ball == (byte)Ball.Poke && SameTransferName(h, gb)
            ? HomeMatchKind.Exact
            : null;
    }

    /// <summary>Whether HOME's copy carries the nickname the Virtual Console transfer gives this Game
    /// Boy Pokémon: none when it has none, else its name exactly as the transfer writes it.</summary>
    private static bool SameTransferName(PKM home, GBPKM game)
    {
        PK7 sent;
        lock (HomeForm.Gate)
            sent = game switch { PK1 pk1 => pk1.ConvertToPK7(), PK2 pk2 => pk2.ConvertToPK7(), _ => null! };
        if (sent is null || sent.IsNicknamed != home.IsNicknamed) return false;
        return !sent.IsNicknamed || string.Equals(sent.Nickname, home.Nickname, StringComparison.Ordinal);
    }

    private static bool IsVirtualConsole(GameVersion version) =>
        version is GameVersion.RD or GameVersion.GN or GameVersion.BU or GameVersion.YW
            or GameVersion.GD or GameVersion.SI or GameVersion.C;

    private static bool SameIvs(PKM a, PKM b)
    {
        Span<int> x = stackalloc int[6];
        Span<int> y = stackalloc int[6];
        a.GetIVs(x);
        b.GetIVs(y);
        return x.SequenceEqual(y);
    }

    /// <summary>Same evolution family, judged in the game copy's own data (where both species
    /// exist when one was made from the other), or the newest data for a species it lacks.</summary>
    internal static bool SameFamily(PKM home, PKM game)
    {
        var context = home.Species <= game.MaxSpeciesID ? game.Context : EntityContext.Gen9;
        var tree = EvolutionTree.GetEvolutionTree(context);
        var mine = tree.GetBaseSpeciesForm(game.Species, game.Form).Species;
        if (tree.GetBaseSpeciesForm(home.Species, home.Form).Species == mine) return true;
        // A HOME form (regional, seasonal) the older game does not know: its base form's family.
        return tree.GetBaseSpeciesForm(home.Species, 0).Species == mine;
    }

    /// <summary>A copy's values now, kept on its link (<see cref="HomeLink.Baseline"/> for the game
    /// copy, <see cref="HomeLink.HomeAtLink"/> for HOME's). <paramref name="maxMove"/> leaves out the
    /// moves a game's format cannot hold.</summary>
    public static HomeBaseline Baseline(PKM game, int maxMove = int.MaxValue) => new(
        game.Species, game.EXP,
        [.. PokemonHistoryService.Moves(game).Where(m => m != 0 && m <= maxMove).Select(m => (int)m)],
        game.Format >= 3 ? PokemonHistoryService.Evs(game) : [],
        game.IsNicknamed ? game.Nickname : "",
        game.Format >= 2 ? game.OriginalTrainerFriendship : 0,
        game.Format >= 3 ? [.. PokemonHistoryService.RibbonNames(game)] : []);
}
