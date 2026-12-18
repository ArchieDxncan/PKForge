using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// A LAN trade's offer is made the way the app's Trade over LAN makes it: the Bank's bytes imported into a
/// blank Sword save, then exported. pokeldn reads that file as a plain (decrypted) stored .pk8, which it
/// checks by the record's own checksum (pokeldn/gen8.py, <c>is_plain</c>).
/// </summary>
public sealed class LanTradeOfferTests
{
    private readonly SaveEngine _engine = new();

    private static byte[] Mon(GameVersion version, ushort species)
    {
        var save = BlankSaveFile.Get(version, "Duncan", LanguageID.English);
        var mon = save.BlankPKM;
        mon.Species = species;
        mon.CurrentLevel = 30;
        mon.Version = version;
        mon.OriginalTrainerName = "Duncan";
        mon.Language = (int)LanguageID.English;
        mon.PID = 0x12345678u;
        mon.EncryptionConstant = 0x9ABCDEF0u;
        mon.Move1 = 33; // Tackle
        mon.MetLevel = 30;
        mon.Nickname = SpeciesName.GetSpeciesNameGeneration(species, mon.Language, mon.Format);
        mon.RefreshChecksum();
        var data = new byte[mon.SIZE_PARTY];
        mon.WriteDecryptedDataParty(data);
        return data;
    }

    private byte[] Offer(byte[] bytes, string format)
    {
        using var session = _engine.OpenBlankSession(8, "Sword/Shield");
        Assert.True(BankTransfers.TryImport(session, 0, 0, bytes, out var refusal, format), refusal);
        var export = session.ExportSlot(0, 0);
        Assert.Equal("PK8", export.Format);
        return export.Data;
    }

    /// <summary>pokeldn's <c>is_plain</c>: the stored length, and the u16 sum of the body after the header
    /// equal to the checksum at 0x06.</summary>
    private static void AssertPlainStoredPk8(byte[] data)
    {
        Assert.Contains(data.Length, new[] { 0x148, 0x158 });
        ushort sum = 0;
        for (var i = 8; i < 0x148; i += 2) sum += BitConverter.ToUInt16(data, i);
        Assert.Equal(BitConverter.ToUInt16(data, 6), sum);
    }

    [Fact]
    public void A_Sword_Pokemon_goes_out_as_itself_with_its_PID_and_encryption_constant()
    {
        var offer = Offer(Mon(GameVersion.SH, 25), "PK8");

        AssertPlainStoredPk8(offer);
        var pk = new PK8(offer);
        Assert.Equal(25, pk.Species);
        Assert.Equal(0x12345678u, pk.PID);
        Assert.Equal(0x9ABCDEF0u, pk.EncryptionConstant);
        Assert.Equal("Duncan", pk.OriginalTrainerName);
    }

    [Fact]
    public void A_Scarlet_Pokemon_is_converted_to_a_Sword_record()
    {
        var offer = Offer(Mon(GameVersion.SL, 133), "PK9");

        AssertPlainStoredPk8(offer);
        var pk = new PK8(offer);
        Assert.Equal(133, pk.Species);
        Assert.Equal(0x12345678u, pk.PID);
    }

    /// <summary>A Pokémon from an older game is never with its OT in Sword: the game it arrives in makes its own
    /// trainer the handler, as PKHeX checks (TransferHandlerFlagRequired), even for the same trainer.</summary>
    [Fact]
    public void An_Ultra_Sun_Pokemon_arrives_with_a_handler_and_stays_legal()
    {
        var us = BlankSaveFile.Get(GameVersion.US, "Duncan", LanguageID.English);
        var blank = us.BlankPKM;
        blank.Species = (ushort)Species.Fomantis;
        var pk7 = EncounterMovesetGenerator.GenerateEncounters(blank, us, ReadOnlyMemory<ushort>.Empty, GameVersion.US).First().ConvertToPKM(us);
        Assert.Equal(0, pk7.CurrentHandler);
        var bytes = new byte[pk7.SIZE_PARTY];
        pk7.WriteDecryptedDataParty(bytes);

        var pk = new PK8(Offer(bytes, "PK7"));

        Assert.Equal(1, pk.CurrentHandler);
        Assert.False(string.IsNullOrEmpty(pk.HandlingTrainerName));
        Assert.True(new LegalityAnalysis(pk).Valid);
    }

    /// <summary>A Sword Pokémon still with its trainer is not stamped as traded.</summary>
    [Fact]
    public void A_Sword_Pokemon_with_its_trainer_keeps_no_handler()
    {
        var pk = new PK8(Offer(Mon(GameVersion.SH, 25), "PK8"));

        Assert.Equal(0, pk.CurrentHandler);
    }
}
