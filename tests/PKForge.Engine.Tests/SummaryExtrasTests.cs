using PKForge.Domain;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>The summary's EXP, size, alpha and Dynamax facts, and its view of a Pokémon in another Switch game.</summary>
public sealed class SummaryExtrasTests
{
    private static PKM Made(GameVersion game, Species species, byte form = 0)
    {
        var save = BlankSaveFile.Get(game, "ARCHIE", LanguageID.English);
        var blank = save.BlankPKM;
        blank.Species = (ushort)species;
        blank.Form = form;
        return EncounterMovesetGenerator.GenerateEncounters(blank, save, ReadOnlyMemory<ushort>.Empty, game).First().ConvertToPKM(save);
    }

    private static MonSummary Summary(GameVersion game, PKM pk)
    {
        using var session = new SaveEngineSession(BlankSaveFile.Get(game, "ARCHIE", LanguageID.English), null);
        var bytes = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(bytes);
        Assert.NotNull(session.ImportSlotWithReport(0, 0, bytes, out _, EntityBytes.FormatOf(pk)));
        return new MonSummaryService().Build(session, 0, 0)!;
    }

    private static byte[] Bytes(PKM pk)
    {
        var bytes = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(bytes);
        return bytes;
    }

    [Fact]
    public void EXP_shows_its_total_and_what_the_next_level_needs()
    {
        var pk = Made(GameVersion.SW, Species.Pikachu);
        pk.CurrentLevel = 50;
        pk.EXP += 10;

        var exp = Summary(GameVersion.SW, pk).Exp!;

        Assert.Equal(pk.EXP, exp.Total);
        Assert.Equal(51, exp.NextLevel);
        Assert.Equal(Experience.GetEXP(51, pk.PersonalInfo.EXPGrowth) - pk.EXP, exp.ToNext);
    }

    [Fact]
    public void A_level_100_Pokemon_needs_no_more_EXP()
    {
        var pk = Made(GameVersion.SW, Species.Pikachu);
        pk.CurrentLevel = 100;

        Assert.Null(Summary(GameVersion.SW, pk).Exp!.ToNext);
    }

    [Fact]
    public void Sword_shows_Dynamax_level_and_Gigantamax_but_no_alpha()
    {
        var pk = (PK8)Made(GameVersion.SW, Species.Pikachu);
        pk.DynamaxLevel = 7;
        pk.CanGigantamax = true;

        var summary = Summary(GameVersion.SW, pk);

        Assert.Equal(7, summary.DynamaxLevel);
        Assert.True(summary.Gigantamax);
        Assert.Null(summary.Alpha);
        Assert.Equal(pk.HeightScalar, summary.Size!.Height);
        Assert.Null(summary.Size.Scale);
    }

    [Fact]
    public void Legends_Arceus_shows_an_alpha_and_its_stored_height_and_weight()
    {
        var pk = (PA8)Made(GameVersion.PLA, Species.Pikachu);
        pk.IsAlpha = true;
        pk.HeightScalar = pk.WeightScalar = 255;
        pk.ResetHeight();
        pk.ResetWeight();

        var summary = Summary(GameVersion.PLA, pk);

        Assert.True(summary.Alpha);
        Assert.Null(summary.DynamaxLevel);
        Assert.Equal(Math.Round(pk.HeightAbsolute / 100.0, 2), summary.Size!.HeightMetres);
        Assert.Equal("XXXL", SizeInfo.Class(summary.Size.Height));
    }

    [Fact]
    public void Scarlet_shows_its_scale()
    {
        var pk = (PK9)Made(GameVersion.SL, Species.Pikachu);
        pk.Scale = 255;

        Assert.Equal(255, Summary(GameVersion.SL, pk).Size!.Scale);
        Assert.Equal("Jumbo", SizeInfo.Extreme(255));
    }

    [Fact]
    public void A_Scarlet_Pokemon_can_be_seen_in_the_Switch_games_that_have_it()
    {
        var pk = Made(GameVersion.SL, Species.Pikachu);

        var games = SummaryGames.Available(Bytes(pk), "PK9").Select(g => g.Format).ToList();

        Assert.Equal(["PK8", "PB8", "PA8", "PA9"], games); // not Let's Go: only Let's Go and GO Pokémon go there
        var bdsp = SummaryGames.Copy(Bytes(pk), "PK9", null, SummaryGames.Available(Bytes(pk), "PK9")[1], null, out var refusal);
        Assert.Null(refusal);
        Assert.Equal("PB8", bdsp!.Format);
        Assert.Equal(pk.PID, EntityBytes.Parse(bdsp.Data, bdsp.Format)!.PID);
    }

    [Fact]
    public void Each_game_shows_its_own_moves_after_the_Pokemon_learned_new_ones()
    {
        // Scarlet's Pikachu went to HOME, came back and learned new moves there.
        var sent = (PK9)Made(GameVersion.SL, Species.Pikachu);
        sent.CurrentLevel = 40;
        sent.SetMoves([(ushort)Move.ThunderShock, (ushort)Move.QuickAttack, 0, 0]);
        sent.Tracker = 0xABCDEF0123456789;
        var pkh = PKH.ConvertFromPKM(sent);
        pkh.EncryptionSeed = 0x1122334455667788;
        var record = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(record);
        var home = PKForge.Engine.Home.HomeEntity.Read(record)!;
        var played = (PK9)sent.Clone();
        played.SetMoves([(ushort)Move.Thunderbolt, (ushort)Move.TeraBlast, (ushort)Move.ElectroBall, (ushort)Move.Agility]);
        var bytes = Bytes(played);
        ushort[] MovesIn(string format)
        {
            var game = SummaryGames.Available(bytes, "PK9", home).First(g => g.Format == format);
            var copy = SummaryGames.Copy(bytes, "PK9", home, game, null, out var refusal);
            Assert.True(copy is not null, refusal);
            return EntityBytes.Parse(copy!.Data, copy.Format)!.Moves;
        }

        // Sword/Shield's own moves (as HOME would send it there), not Scarlet's new ones.
        Assert.Equal(home.ToGameFormat(typeof(PK8))!.Moves, MovesIn("PK8"));
        Assert.NotEqual(played.Moves.Where(m => m <= 826), MovesIn("PK8").Where(m => m != 0));
    }

    [Fact]
    public void A_species_a_game_lacks_is_not_offered()
    {
        var pk = Made(GameVersion.SL, Species.Sprigatito);

        Assert.DoesNotContain(SummaryGames.Available(Bytes(pk), "PK9"), g => g.Format is "PK8" or "PB8" or "PA8");
    }
}
