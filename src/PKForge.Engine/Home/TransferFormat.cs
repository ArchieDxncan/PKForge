using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// The Switch game an updated copy of a HOME Pokémon goes back to HOME through. Legends: Z-A only
/// takes, and only gives back, Pokémon HOME holds as Z-A ones (they can't go backwards); Let's Go
/// only those HOME holds as Let's Go ones.
/// </summary>
public static class TransferFormat
{
    // Newest first: the order a game is picked in when nothing else decides.
    private static readonly Type[] Newest = [typeof(PK9), typeof(PK8), typeof(PB8), typeof(PA8)];

    /// <summary>The Switch formats HOME can send it to (a game without its species drops out).</summary>
    public static IReadOnlyList<Type> Allowed(HomeEntity home)
    {
        var shown = home.ToGameFormat()?.GetType();
        if (shown == typeof(PA9)) return [typeof(PA9)];
        IEnumerable<Type> candidates = shown == typeof(PB7) ? [.. Newest, typeof(PB7)] : Newest;
        return [.. candidates.Where(type => Makes(home, type))];
    }

    /// <summary>
    /// The best of <see cref="Allowed"/> for the copy played in <paramref name="game"/>: the game it was
    /// played in when that is one (its new moves only go back through their own game), else a game HOME
    /// already holds it as (the one HOME shows first), else the newest that has it. Null, with a reason,
    /// when HOME can send it to none.
    /// </summary>
    public static Type? Best(HomeEntity home, PKM game, out string? refusal)
    {
        refusal = null;
        var allowed = Allowed(home);
        if (allowed.Count == 0)
        {
            refusal = $"HOME can't send {PokemonHistoryService.Name(home.Pokemon.Species)} to a Switch game PKForge can make a copy for.";
            return null;
        }
        if (allowed.Contains(game.GetType())) return game.GetType();
        bool Held(Type type) => home.Holds(HomeTracking.SwitchFormat(type));
        if (home.ToGameFormat()?.GetType() is { } shown && allowed.Contains(shown) && Held(shown)) return shown;
        return allowed.FirstOrDefault(Held) ?? allowed[0];
    }

    private static bool Makes(HomeEntity home, Type type)
    {
        try { return home.ToGameFormat(type)?.GetType() == type; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException) { return false; }
    }
}

/// <summary>A Changed in game Pokémon's updated copy, in the game it goes back to HOME through.</summary>
public sealed record TransferBankItem(ulong Tracker, string GameName, HomeGameCopy Copy, IReadOnlyList<string> Notes);

/// <summary>Builds the Transfer Bank's copies: HOME's own copy with what the game copy did laid on top.</summary>
public static class TransferBankBuilder
{
    public static TransferBankItem? Build(HomeEntity home, byte[] gameData, string? format, out string? refusal)
    {
        if (EntityBytes.Parse(gameData, format) is not { Species: > 0 } game)
        {
            refusal = "The game copy could not be read.";
            return null;
        }
        if (TransferFormat.Best(home, game, out refusal) is not { } type) return null;
        if (HomeUpdateBuilder.Build(home, game, type, out var notes, out refusal) is not { } copy) return null;
        var made = HomeTracking.CopyOf(copy);
        return new TransferBankItem(home.Tracker, SummaryGames.NameOf(made.Format), made, notes);
    }

    /// <summary>
    /// An updated copy (<paramref name="copy"/>, in the game it goes back through) remade for another Switch
    /// game: HOME's own copy for <paramref name="targetType"/> with the update laid on top, as the Transfer Bank
    /// builds its own. A LAN trade into Sword/Shield takes it this way. The copy itself when it is already that
    /// game's; null, with a reason, when HOME can't send it there.
    /// </summary>
    /// <summary><see cref="ForGame"/> for Sword/Shield, which a LAN trade goes to.</summary>
    public static HomeGameCopy? ForSwordShield(HomeEntity home, HomeGameCopy copy, out IReadOnlyList<string> notes, out string? refusal) =>
        ForGame(home, copy, typeof(PK8), "Sword/Shield", out notes, out refusal);

    public static HomeGameCopy? ForGame(HomeEntity home, HomeGameCopy copy, Type targetType, string gameName,
        out IReadOnlyList<string> notes, out string? refusal)
    {
        notes = [];
        refusal = null;
        if (EntityBytes.Parse(copy.Data, copy.Format) is not { Species: > 0 } updated)
        {
            refusal = "The updated copy could not be read.";
            return null;
        }
        if (updated.GetType() == targetType) return copy;
        if (!TransferFormat.Allowed(home).Contains(targetType))
        {
            refusal = $"HOME can't send {PokemonHistoryService.Name(home.Pokemon.Species)} to {gameName}.";
            return null;
        }
        return HomeUpdateBuilder.Build(home, updated, targetType, out notes, out refusal) is { } built ? HomeTracking.CopyOf(built) : null;
    }
}
