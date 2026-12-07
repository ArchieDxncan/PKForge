using System.Buffers.Binary;
using PKForge.Domain;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// Let's Go keeps its party as pointers into box storage; an empty party spot points nowhere.
/// The box screen reads all six spots as it opens, so each empty one must read as blank.
/// </summary>
public class LetsGoPartyTests
{
    /// <summary>A Let's Go Eevee file as the game writes it: two Pokémon, both in the party.</summary>
    internal static byte[] SaveWithPartyOfTwo(Action<SAV7b>? more = null)
    {
        var save = (SAV7b)BlankSaveFile.Get(GameVersion.GE, "PKForge", LanguageID.English);
        BinaryPrimitives.WriteUInt32LittleEndian(save.Zukan.Data, 0x2F120F17);
        ushort[] species = [133, 25];
        for (var i = 0; i < species.Length; i++)
        {
            var pk = new PB7
            {
                Species = species[i], CurrentLevel = 10, Version = GameVersion.GE, Language = 2,
                OriginalTrainerName = save.OT, TID16 = save.TID16, SID16 = save.SID16,
                PID = (uint)(0x1234 + i), EncryptionConstant = (uint)(0x5678 + i), Ball = 4, MetLocation = 3,
            };
            pk.Nickname = SpeciesName.GetSpeciesName(pk.Species, 2);
            pk.ResetPartyStats();
            pk.RefreshChecksum();
            save.SetBoxSlotAtIndex(pk, 0, i);
        }
        // Party pointers: box slots 0 and 1, four empty spots (1001), starter at slot 0.
        ushort[] pointers = [0, 1, 1001, 1001, 1001, 1001, 0];
        for (var i = 0; i < pointers.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(save.Blocks.Storage.Data[(i * 2)..], pointers[i]);
        save.Blocks.Storage.Count = species.Length;
        more?.Invoke(save);
        var bytes = save.Write().ToArray();
        // PKHeX's blank leaves the footer a real file carries, which is how a Let's Go save is recognised.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0xB8800 - 0x1F0), 0x42454546); // BEEF
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0xB8800 - 0x200 + 0xB0), 0x13);
        return bytes;
    }

    [Fact]
    public void Every_party_spot_reads_and_the_empty_ones_are_blank()
    {
        var bytes = SaveWithPartyOfTwo();
        var engine = new SaveEngine();
        using var session = engine.OpenSession(bytes, "Pokémon Let's Go, Eevee!", SaveFormat.Auto);

        Assert.Equal([133, 25], session.Snapshot.Slots.Where(s => s.Box == -1).Select(s => s.Species ?? 0));
        Assert.Equal(133, session.ReadEntity(-1, 0).Species);
        Assert.Equal(25, session.ReadEntity(-1, 1).Species);
        for (var slot = 2; slot < 6; slot++)
            Assert.True(session.ReadEntity(-1, slot).IsEmpty);
    }

    [Fact]
    public void Its_write_passes_the_safety_check()
    {
        var bytes = SaveWithPartyOfTwo();
        var engine = new SaveEngine();
        using var session = engine.OpenSession(bytes, "Pokémon Let's Go, Eevee!", SaveFormat.Auto);
        session.MoveSlot(0, 5, 1, 0);
        Assert.Null(engine.CheckWriteSafety(bytes, session.Serialize(), null));
    }
}

/// <summary>Let's Go reads only as many box Pokémon as its storage count says, packed with no gaps.</summary>
public class LetsGoStorageTests
{
    private static int StoredCount(byte[] file) => new SAV7b(file).Blocks.Storage.Count;

    [Fact]
    public void A_Pokemon_put_after_a_gap_is_packed_in_and_counted()
    {
        var bytes = LetsGoPartyTests.SaveWithPartyOfTwo();
        Assert.Equal(2, StoredCount(bytes));
        var engine = new SaveEngine();
        using var session = engine.OpenSession(bytes, "Pokémon Let's Go, Eevee!", SaveFormat.Auto);
        var bulbasaur = session.ExportSlot(0, 0) with { };
        var pk = (PB7)EntityBytes.Parse(bulbasaur.Data, "PB7")!;
        pk.Species = 1;
        pk.Nickname = "BULBASAUR";
        pk.PID ^= 0x10000;
        pk.ResetPartyStats();
        pk.RefreshChecksum();
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);

        Assert.True(session.ImportSlot(3, 7, data, "PB7")); // far past the two the game counts

        var written = session.Serialize().ToArray();
        Assert.Null(engine.CheckWriteSafety(bytes, written, null));
        Assert.Equal(3, StoredCount(written));
        var game = new SAV7b(written);
        Assert.Equal([133, 25, 1], Enumerable.Range(0, 3).Select(i => (int)game.GetBoxSlotAtIndex(0, i).Species));
        // The party still points at Eevee and Pikachu.
        Assert.Equal(2, game.PartyCount);
        Assert.Equal([133, 25], Enumerable.Range(0, 2).Select(i => (int)game.GetPartySlotAtIndex(i).Species));
    }

    /// <summary>The two party Pokémon, then Charmander and Squirtle in box 1.</summary>
    private static byte[] FourStored() => LetsGoPartyTests.SaveWithPartyOfTwo(save =>
    {
        ushort[] more = [4, 7];
        for (var i = 0; i < more.Length; i++)
        {
            var pk = save.GetBoxSlotAtIndex(0, 0).Clone();
            pk.Species = more[i];
            pk.PID ^= (uint)(0x20000 << i);
            pk.RefreshChecksum();
            save.SetBoxSlotAtIndex(pk, 0, 2 + i);
        }
        save.Blocks.Storage.Count = 4;
    });

    [Fact]
    public void A_released_Pokemon_closes_the_gap_and_the_count_drops()
    {
        var engine = new SaveEngine();
        using var session = engine.OpenSession(FourStored(), "Pokémon Let's Go, Eevee!", SaveFormat.Auto);

        session.ReleaseSlot(0, 2); // Charmander

        var game = new SAV7b(session.Serialize().ToArray());
        Assert.Equal(3, game.Blocks.Storage.Count);
        Assert.Equal([133, 25, 7], Enumerable.Range(0, 3).Select(i => (int)game.GetBoxSlotAtIndex(0, i).Species));
        Assert.Equal([133, 25], Enumerable.Range(0, 2).Select(i => (int)game.GetPartySlotAtIndex(i).Species));
    }

    [Fact]
    public void Party_Pokemon_show_only_in_the_party_as_in_game()
    {
        var engine = new SaveEngine();
        using var session = engine.OpenSession(FourStored(), "Pokémon Let's Go, Eevee!", SaveFormat.Auto);

        var box = session.Snapshot.Slots.Where(s => s.Box == 0).Take(4).Select(s => s.Species ?? 0);
        Assert.Equal([0, 0, 4, 7], box);
        Assert.Equal([133, 25], session.Snapshot.Slots.Where(s => s.Box == -1).Select(s => s.Species ?? 0));
        Assert.True(session.ReadEntity(0, 0).IsEmpty);
    }

    [Fact]
    public void A_party_Pokemon_s_box_spot_takes_nothing()
    {
        var engine = new SaveEngine();
        var bytes = FourStored();
        using var session = engine.OpenSession(bytes, "Pokémon Let's Go, Eevee!", SaveFormat.Auto);

        Assert.Throws<InvalidOperationException>(() => session.MoveSlot(0, 2, 0, 0));
        Assert.Throws<InvalidOperationException>(() => session.ReleaseSlot(0, 1));
        session.ClearBox(0);
        session.SortBoxes(SortCriteria.DexNumber);

        var game = new SAV7b(session.Serialize().ToArray());
        Assert.Equal([133, 25], Enumerable.Range(0, 2).Select(i => (int)game.GetPartySlotAtIndex(i).Species));
        Assert.Equal(2, game.Blocks.Storage.Count); // box 1 cleared around the party
    }

}
