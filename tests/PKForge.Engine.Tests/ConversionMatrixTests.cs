using PKForge.Domain;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// Every game's Pokémon into every game's save: PKHeX makes legal Pokémon of a handful of species in
/// each game, and each is imported into a blank save of every other. Whatever the route (official,
/// downgrade, sideways), an import never throws, never refuses a Pokémon the game has, never changes
/// its species, and always leaves a readable Pokémon behind.
/// </summary>
public sealed class ConversionMatrixTests
{
    private static readonly GameVersion[] Games =
    [
        GameVersion.RD, GameVersion.C, GameVersion.E, GameVersion.FR, GameVersion.Pt, GameVersion.HG,
        GameVersion.B, GameVersion.B2, GameVersion.X, GameVersion.OR, GameVersion.SN, GameVersion.US,
        GameVersion.GP, GameVersion.SW, GameVersion.BD, GameVersion.PLA, GameVersion.SL, GameVersion.ZA,
    ];

    // Kanto's mainstays, a starter from each generation, and two species with regional forms.
    private static readonly ushort[] Species = [25, 133, 129, 1, 152, 252, 387, 495, 650, 722, 810, 906, 37, 52];

    private static List<(GameVersion Game, PKM Pokemon)> Sources()
    {
        var sources = new List<(GameVersion, PKM)>();
        foreach (var game in Games)
        {
            var save = BlankSaveFile.Get(game, "ARCHIE", LanguageID.English);
            foreach (var species in Species)
            for (byte form = 0; form < 2; form++)
            {
                if (!save.Personal.IsPresentInGame(species, form)) continue;
                var blank = save.BlankPKM;
                blank.Species = species;
                blank.Form = form;
                var encounter = EncounterMovesetGenerator.GenerateEncounters(blank, save, ReadOnlyMemory<ushort>.Empty, game).FirstOrDefault();
                if (encounter?.ConvertToPKM(save) is { } pk && pk.Species == species) sources.Add((game, pk));
            }
        }
        return sources;
    }

    [Fact]
    public void Every_game_s_Pokemon_imports_into_every_game_or_is_refused_with_a_reason()
    {
        var sources = Sources();
        Assert.True(sources.Count > 100);
        var problems = new List<string>();
        foreach (var target in Games)
        {
            using var session = new SaveEngineSession(BlankSaveFile.Get(target, "MISTY", LanguageID.English), null);
            var save = session.SaveFile;
            foreach (var (game, pk) in sources)
            {
                var label = $"{game} {(Species)pk.Species}-{pk.Form} → {target}";
                var bytes = new byte[pk.SIZE_PARTY];
                pk.WriteDecryptedDataParty(bytes);
                try
                {
                    var arrived = session.ImportSlotWithReport(0, 0, bytes, out var refusal, EntityBytes.FormatOf(pk));
                    if (arrived is null)
                    {
                        if (save.Personal.IsPresentInGame(pk.Species, pk.Form)) problems.Add($"{label}: refused though the game has it ({refusal})");
                        else if (string.IsNullOrWhiteSpace(refusal)) problems.Add($"{label}: refused without a reason");
                        continue;
                    }
                    var export = session.ExportSlot(0, 0);
                    if (EntityBytes.Parse(export.Data, export.Format) is not { } landed) problems.Add($"{label}: unreadable");
                    else if (landed.Species != pk.Species) problems.Add($"{label}: became {(Species)landed.Species}");
                    else if (pk.Ball != 0 && landed.Format > 2 && landed.Ball == 0) problems.Add($"{label}: lost its ball");
                    else _ = LegalityChecks.Group(new LegalityAnalysis(landed)); // the check never fails on it
                    session.ReleaseSlot(0, 0);
                }
                catch (Exception error)
                {
                    problems.Add($"{label}: {error.GetType().Name} {error.Message}");
                }
            }
        }
        Assert.Empty(problems);
    }

    private static PA9 ZaPikachu()
    {
        var za = BlankSaveFile.Get(GameVersion.ZA, "ARCHIE", LanguageID.English);
        var blank = za.BlankPKM;
        blank.Species = (ushort)PKHeX.Core.Species.Pikachu;
        return (PA9)EncounterMovesetGenerator.GenerateEncounters(blank, za, ReadOnlyMemory<ushort>.Empty, GameVersion.ZA).First().ConvertToPKM(za);
    }

    [Theory]
    [InlineData(GameVersion.SW)]
    [InlineData(GameVersion.BD)]
    [InlineData(GameVersion.SL)]
    [InlineData(GameVersion.PLA)]
    public void A_Legends_ZA_Pokemon_takes_HOME_s_route_with_its_scale_as_height_and_weight(GameVersion game)
    {
        var pikachu = ZaPikachu();

        var arrived = CrossFormatConverter.Convert(pikachu, BlankSaveFile.Get(game, "MISTY", LanguageID.English), out var refusal);

        Assert.Null(refusal);
        Assert.False(arrived!.Backwards);
        var size = Assert.IsAssignableFrom<IScaledSize>(arrived.Entity);
        Assert.Equal(pikachu.Scale, size.HeightScalar);
        Assert.Equal(pikachu.Scale, size.WeightScalar);
    }

    [Theory]
    [InlineData(GameVersion.SW, (byte)Ball.Ultra, (byte)Ball.Ultra)]
    [InlineData(GameVersion.US, (byte)Ball.Premier, (byte)Ball.Premier)]
    [InlineData(GameVersion.SL, (byte)Ball.Dusk, (byte)Ball.Poke)] // Let's Go has no Dusk Ball
    public void A_Pokemon_moved_into_Lets_Go_keeps_its_ball_when_the_game_has_it(GameVersion game, byte ball, byte expected)
    {
        var save = BlankSaveFile.Get(game, "ARCHIE", LanguageID.English);
        var blank = save.BlankPKM;
        blank.Species = (ushort)PKHeX.Core.Species.Pikachu;
        var pikachu = EncounterMovesetGenerator.GenerateEncounters(blank, save, ReadOnlyMemory<ushort>.Empty, game)
            .First(e => e.Species == blank.Species && !e.IsEgg).ConvertToPKM(save);
        pikachu.Ball = ball;

        var arrived = CrossFormatConverter.Convert(pikachu, BlankSaveFile.Get(GameVersion.GP, "MISTY", LanguageID.English), out _)!;

        Assert.Equal(expected, arrived.Entity.Ball);
        Assert.Equal(ball != expected, arrived.Warnings.Any(w => w.Contains("now a Poké Ball")));
    }

    [Fact]
    public void A_regional_form_a_game_lacks_arrives_as_its_base_form()
    {
        var sun = BlankSaveFile.Get(GameVersion.SN, "ARCHIE", LanguageID.English);
        var blank = sun.BlankPKM;
        blank.Species = (ushort)PKHeX.Core.Species.Vulpix;
        blank.Form = 1;
        var alolan = EncounterMovesetGenerator.GenerateEncounters(blank, sun, ReadOnlyMemory<ushort>.Empty, GameVersion.SN).First().ConvertToPKM(sun);

        var arrived = CrossFormatConverter.Convert(alolan, BlankSaveFile.Get(GameVersion.BD, "MISTY", LanguageID.English), out _)!;

        Assert.Equal(0, arrived.Entity.Form); // Brilliant Diamond has no Alolan Vulpix
        Assert.Equal(1, CrossFormatConverter.Convert(alolan, BlankSaveFile.Get(GameVersion.SW, "MISTY", LanguageID.English), out _)!.Entity.Form);
    }
}
