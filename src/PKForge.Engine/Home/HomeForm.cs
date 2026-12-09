using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// A Pokémon as HOME would hold it: in a Switch game's format, the form the Bank shows and gives
/// to Switch games, while the Bank keeps the exact bytes it came with.
/// <list type="bullet">
/// <item>Linked to a HOME Pokémon: HOME's own copy (its tracker, encryption constant, met data,
/// ball, mint, ribbons and marks) with the play the game copy has on top (evolution, EXP, moves,
/// EVs, nickname), as <see cref="HomeUpdateBuilder"/> builds it.</item>
/// <item>Not in HOME: the official route up to Sword/Shield (else Scarlet/Violet, then Brilliant
/// Diamond/Shining Pearl), with Pokémon History restoring what it had there when that is on.</item>
/// <item>Already in a Switch game's format and not linked: it is its own HOME form (null).</item>
/// </list>
/// </summary>
public static class HomeForm
{
    // The games a HOME form is made for when HOME's own copy does not say, in HOME's order.
    private static readonly GameVersion[] Targets = [GameVersion.SW, GameVersion.SL, GameVersion.BD];

    internal static readonly Lock Gate = new();
    private static readonly Dictionary<GameVersion, SaveFile> Blanks = [];

    /// <summary>The HOME form of the Pokémon in <paramref name="data"/>, or null when it has none
    /// other than its own bytes (already a Switch game's, or it cannot reach one).</summary>
    /// <param name="targetFormat">The Switch game it is going to ("PB7" for Let's Go), or null for the
    /// form the Bank shows. With HOME's copy, that game gets HOME's own data for it.</param>
    public static HomeGameCopy? Build(byte[] data, string? format, HomeEntity? home, IPokemonHistoryStore? history, out IReadOnlyList<string> notes,
        string? targetFormat = null)
    {
        notes = [];
        if (EntityBytes.Parse(data, format) is not { Species: > 0 } pk || pk.IsEgg) return null;

        if (home is not null && home.ToGameFormat() is { } held)
        {
            var target = HomeTracking.SwitchType(targetFormat) ?? held.GetType();
            // Not played since it left HOME: HOME's copy for that game exactly as HOME keeps it. Laying
            // "what it did" on top would only put the other game's moves and EVs over HOME's own.
            if (!PlayedSince(pk, held) && home.ToGameFormat(target) is { } exact && exact.GetType() == target)
                return HomeTracking.CopyOf(WithMoves(exact, pk, home));
            if (HomeUpdateBuilder.Build(home, pk, target, out notes, out _) is { } updated)
                return HomeTracking.CopyOf(WithMoves(updated, pk, home));
        }

        if (HomeTracking.SwitchFormat(pk.GetType()) != HomeGameDataFormat.None) return null;

        foreach (var version in Targets)
        {
            lock (Gate)
            {
                var target = Blank(version, pk);
                if (CrossFormatConverter.ExplainImpossible(pk, target) is not null) continue;
                var conversion = CrossFormatConverter.Convert(pk, target, out _);
                if (conversion is null || conversion.Backwards) continue;
                if (history is not null)
                {
                    try { (conversion, _) = PokemonHistoryService.Apply(history, pk, conversion, target); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                notes = conversion.Warnings;
                return HomeTracking.CopyOf(conversion.Entity);
            }
        }
        return null;
    }

    /// <summary>A Let's Go copy HOME has no Let's Go moves for takes those of the Pokémon sent, else HOME's other games'.</summary>
    private static PKM WithMoves(PKM made, PKM sent, HomeEntity home)
    {
        if (made is PB7 letsGo) LetsGoMoves.Refill(letsGo, HomeTracking.OtherGames(home).Prepend(sent));
        return made;
    }

    /// <summary>Whether <paramref name="pk"/> evolved, levelled, learned moves, trained or was renamed
    /// after HOME made <paramref name="held"/> (the copy it left HOME as).</summary>
    private static bool PlayedSince(PKM pk, PKM held)
    {
        var now = HomeMatcher.Baseline(pk);
        var then = HomeMatcher.Baseline(held);
        return now.Species != then.Species || now.Exp != then.Exp || now.Nickname != then.Nickname
            || !now.Moves.SequenceEqual(then.Moves) || !now.EffortValues.SequenceEqual(then.EffortValues);
    }

    /// <summary>A blank save of <paramref name="version"/> whose trainer is the Pokémon's own, so the
    /// conversion leaves it with its original trainer (no handler is stamped on it).</summary>
    internal static SaveFile Blank(GameVersion version, PKM pk)
    {
        if (!Blanks.TryGetValue(version, out var save))
            Blanks[version] = save = BlankSaveFile.Get(version, "HOME", LanguageID.English);
        save.OT = pk.OriginalTrainerName;
        save.TID16 = pk.TID16;
        save.SID16 = pk.SID16;
        save.Gender = pk.OriginalTrainerGender;
        if ((uint)pk.Language is > 0 and <= 12) save.Language = pk.Language;
        return save;
    }
}
