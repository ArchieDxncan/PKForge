using PKForge.Domain;
using PKForge.Engine.Home;
using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>A Switch game a Pokémon's summary can be seen in: its format ("PB8") and its name.</summary>
public sealed record SummaryGame(string Format, string Name);

/// <summary>
/// A Pokémon as another Switch game would hold it, for the summary's game switch: what HOME would
/// send there when HOME's copy is known, else what PKForge would put there on a move (the same
/// conversion, Pokémon History's saved copy for that game included). Only for looking: nothing is
/// written anywhere.
/// </summary>
public static class SummaryGames
{
    private static readonly (SummaryGame Game, GameVersion Version, IPersonalTable Table)[] Games =
    [
        (new(nameof(PB7), "Let's Go"), GameVersion.GP, PersonalTable.GG),
        (new(nameof(PK8), "Sword/Shield"), GameVersion.SW, PersonalTable.SWSH),
        (new(nameof(PB8), "BDSP"), GameVersion.BD, PersonalTable.BDSP),
        (new(nameof(PA8), "Legends: Arceus"), GameVersion.PLA, PersonalTable.LA),
        (new(nameof(PK9), "Scarlet/Violet"), GameVersion.SL, PersonalTable.SV),
        (new(nameof(PA9), "Legends: Z-A"), GameVersion.ZA, PersonalTable.ZA),
    ];

    /// <summary>The Switch game a format belongs to ("PK9" → "Scarlet/Violet"), or the format itself.</summary>
    public static string NameOf(string format) =>
        Games.FirstOrDefault(g => g.Game.Format == format).Game?.Name ?? format;

    /// <summary>
    /// The Switch games other than its own that the Pokémon in <paramref name="data"/> can be seen in:
    /// those with its species (a form a game lacks arrives as the base form). Let's Go only takes
    /// Pokémon from Let's Go or GO, as HOME does. Empty for an egg or bytes PKHeX cannot read.
    /// </summary>
    public static IReadOnlyList<SummaryGame> Available(byte[] data, string? format, HomeEntity? home = null)
    {
        if (EntityBytes.Parse(data, format) is not { Species: > 0 } pk || pk.IsEgg) return [];
        var own = pk.GetType().Name;
        var origin = home?.Pokemon.Version ?? pk.Version;
        var list = new List<SummaryGame>();
        foreach (var (game, _, table) in Games)
        {
            if (game.Format == own) continue;
            if (!table.IsPresentInGame(pk.Species, pk.Form) && !table.IsPresentInGame(pk.Species, 0)) continue;
            if (game.Format == nameof(PB7) && origin is not (GameVersion.GP or GameVersion.GE or GameVersion.GO)) continue;
            list.Add(game);
        }
        return list;
    }

    /// <summary>
    /// The Pokémon in <paramref name="data"/> as <paramref name="game"/> would hold it (with
    /// <paramref name="home"/>, HOME's record of it, when it has one), or null with
    /// <paramref name="refusal"/> saying why it cannot go there.
    /// </summary>
    public static HomeGameCopy? Copy(byte[] data, string? format, HomeEntity? home, SummaryGame game,
        IPokemonHistoryStore? history, out string? refusal)
    {
        refusal = null;
        // HOME's copy known: made as a move there makes it, from HOME's data with its play since on top.
        if (home is not null && HomeForm.Build(data, format, home, history, out _, game.Format) is { } built && built.Format == game.Format) return built;
        if (EntityBytes.Parse(data, format) is not { Species: > 0 } pk)
        {
            refusal = "PKHeX can't read this Pokémon.";
            return null;
        }
        if (pk.GetType().Name == game.Format) return HomeTracking.CopyOf(pk);
        var version = Games.First(g => g.Game.Format == game.Format).Version;
        lock (HomeForm.Gate)
        {
            var target = HomeForm.Blank(version, pk);
            var conversion = CrossFormatConverter.Convert(pk, target, out refusal);
            if (conversion is null) return null;
            if (conversion.Backwards)
            {
                refusal = $"HOME can't send it to {game.Name}.";
                return null;
            }
            if (history is not null)
            {
                try { (conversion, _) = PokemonHistoryService.Apply(history, pk, conversion, target); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return HomeTracking.CopyOf(conversion.Entity);
        }
    }
}
