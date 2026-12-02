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

    private static readonly Lock Gate = new();
    private static readonly Dictionary<GameVersion, SaveFile> Blanks = [];

    /// <summary>The HOME form of the Pokémon in <paramref name="data"/>, or null when it has none
    /// other than its own bytes (already a Switch game's, or it cannot reach one).</summary>
    public static HomeGameCopy? Build(byte[] data, string? format, HomeEntity? home, IPokemonHistoryStore? history, out IReadOnlyList<string> notes)
    {
        notes = [];
        if (EntityBytes.Parse(data, format) is not { Species: > 0 } pk || pk.IsEgg) return null;

        if (home is not null && home.ToGameFormat() is { } held)
        {
            if (HomeUpdateBuilder.Build(home, pk, held.GetType(), out notes, out _) is { } updated)
                return HomeTracking.CopyOf(updated);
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

    /// <summary>A blank save of <paramref name="version"/> whose trainer is the Pokémon's own, so the
    /// conversion leaves it with its original trainer (no handler is stamped on it).</summary>
    private static SaveFile Blank(GameVersion version, PKM pk)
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
