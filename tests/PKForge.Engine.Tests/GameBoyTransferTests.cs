using PKForge.Domain;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>Game Boy Pokémon into later games: met where the remakes have it in Gen 3-6, and the
/// official Virtual Console way into Gen 7+, even after a stop in Gen 3-6.</summary>
public class GameBoyTransferTests
{
    private static PKM Caught(GameVersion game, Species species)
    {
        var save = BlankSaveFile.Get(game, "ARCHIE", LanguageID.English);
        var blank = save.BlankPKM;
        blank.Species = (ushort)species;
        return EncounterMovesetGenerator.GenerateEncounters(blank, save, ReadOnlyMemory<ushort>.Empty, game)
            .First(e => e is not EncounterEgg2).ConvertToPKM(save);
    }

    private static byte[] Party(PKM pk)
    {
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);
        return data;
    }

    private static TransferConversion Into(PKM pk, GameVersion game) =>
        CrossFormatConverter.Convert(pk, BlankSaveFile.Get(game, "ARCHIE", LanguageID.English), out _)!;

    [Fact]
    public void A_Red_Pokemon_in_Gen_3_is_a_FireRed_one_met_where_Red_has_it()
    {
        var pidgey = Into(Caught(GameVersion.RD, Species.Pidgey), GameVersion.FR).Entity;
        Assert.IsType<PK3>(pidgey);
        Assert.Equal(GameVersion.FR, pidgey.Version);
        Assert.Equal("Route 1", LocationNames.Of(pidgey, pidgey.MetLocation));
        Assert.Equal((byte)Ball.Poke, pidgey.Ball);
    }

    [Fact]
    public void A_Red_Pokemon_in_Gen_4_came_through_Pal_Park_from_FireRed()
    {
        var pidgey = Into(Caught(GameVersion.RD, Species.Pidgey), GameVersion.HG).Entity;
        Assert.IsType<PK4>(pidgey);
        Assert.Equal(GameVersion.FR, pidgey.Version);
        Assert.Equal(Locations.Transfer3, pidgey.MetLocation);
    }

    [Fact]
    public void A_Crystal_Pokemon_in_Gen_4_is_a_HeartGold_one_met_where_Crystal_recorded()
    {
        var sentret = Caught(GameVersion.C, Species.Sentret);
        Assert.NotEqual(0, ((PK2)sentret).CaughtData);
        var arrived = Into(sentret, GameVersion.HG).Entity;
        Assert.Equal(GameVersion.HG, arrived.Version);
        Assert.Equal("Route 29", LocationNames.Of(arrived, arrived.MetLocation));
        Assert.Equal(sentret.MetLevel, arrived.MetLevel);
    }

    [Fact]
    public void Gen_7_still_takes_the_Virtual_Console_route()
    {
        var pidgey = Into(Caught(GameVersion.RD, Species.Pidgey), GameVersion.US).Entity;
        Assert.Equal(GameVersion.RD, pidgey.Version);
        Assert.Equal(Locations.Transfer1, pidgey.MetLocation);
    }

    [Fact]
    public void A_Gen_1_Pokemon_taken_to_Gen_4_then_Gen_7_is_still_a_Red_Pokemon()
    {
        var red = Caught(GameVersion.RD, Species.Pidgey);
        var trail = new IdentityTrail();

        using var heartGold = new SaveEngineSession(BlankSaveFile.Get(GameVersion.HG, "ARCHIE", LanguageID.English), null) { Trail = trail };
        Assert.NotNull(heartGold.ImportSlotWithReport(0, 0, Party(red), out var refusal, "PK1"));
        Assert.Null(refusal);
        heartGold.CommitHistory();
        var pk4 = (PK4)EntityBytes.Parse(heartGold.ExportSlot(0, 0).Data, "PK4")!;
        Assert.Equal(GameVersion.FR, pk4.Version);
        var group = trail.Group(PokemonHistoryService.Soul(pk4));
        Assert.True(group.Count > 1, string.Join(",", trail.Pairs));
        var gb = CrossFormatConverter.GameBoyOrigin(group);
        Assert.NotNull(gb);
        // Played in HeartGold: it grew and learned a move.
        pk4.CurrentLevel = 25;
        pk4.Move2 = (ushort)Move.Gust;
        pk4.RefreshChecksum();

        using var ultraSun = new SaveEngineSession(BlankSaveFile.Get(GameVersion.US, "ARCHIE", LanguageID.English), null) { Trail = trail };
        var landed = ultraSun.ImportSlotWithReport(0, 0, Party(pk4), out refusal, "PK4");
        Assert.Null(refusal);
        Assert.NotNull(landed);
        var pk7 = (PK7)EntityBytes.Parse(ultraSun.ExportSlot(0, 0).Data, "PK7")!;
        Assert.Equal(GameVersion.RD, pk7.Version);
        Assert.Equal(Locations.Transfer1, pk7.MetLocation);
        Assert.Equal(25, pk7.CurrentLevel);
        Assert.Contains((ushort)Move.Gust, new[] { pk7.Move1, pk7.Move2, pk7.Move3, pk7.Move4 });
    }

    [Fact]
    public void A_FireRed_Pokemon_PKForge_never_saw_on_a_Game_Boy_goes_to_Gen_7_as_FireRed()
    {
        var fireRed = Caught(GameVersion.FR, Species.Pidgey);
        using var ultraSun = new SaveEngineSession(BlankSaveFile.Get(GameVersion.US, "ARCHIE", LanguageID.English), null) { Trail = new IdentityTrail() };
        ultraSun.ImportSlotWithReport(0, 0, Party(fireRed), out var refusal, "PK3");
        Assert.Null(refusal);
        Assert.Equal(GameVersion.FR, EntityBytes.Parse(ultraSun.ExportSlot(0, 0).Data, "PK7")!.Version);
    }
}
