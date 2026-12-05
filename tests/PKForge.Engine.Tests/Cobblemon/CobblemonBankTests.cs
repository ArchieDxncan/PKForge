using PKForge.Domain;
using PKForge.Engine.Cobblemon;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests.Cobblemon;

/// <summary>Cobblemon Pokémon in the Bank: kept as Cobblemon saves them, unless HOME knows them.</summary>
public sealed class CobblemonBankTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Cobblemon", "Fixtures", name);

    private static SAVCobblemon Pc() => new(new CobblemonPack
    {
        Kind = CobblemonPackKind.Save,
        Players = new Dictionary<string, string> { ["b531aa6c-002f-432c-8d6d-f84ed3d1f66a"] = "MiniDuncan" },
        Files = [new(CobblemonPackFile.Pc, "b531aa6c-002f-432c-8d6d-f84ed3d1f66a.dat", File.ReadAllBytes(Fixture("harvey-pc.dat")))],
    });

    private static (int Box, int Slot) Find(SaveFile sav, Func<PKM, bool> match)
    {
        for (var box = 0; box < sav.BoxCount; box++)
        for (var slot = 0; slot < sav.BoxSlotCount; slot++)
            if (sav.GetBoxSlotAtIndex(box, slot) is { Species: > 0 } pk && match(pk)) return (box, slot);
        throw new InvalidOperationException("None found.");
    }

    [Fact]
    public void A_Cobblemon_Pokemon_goes_to_the_Bank_as_Cobblemon_keeps_it_and_comes_back_exactly()
    {
        var sav = Pc();
        using var session = new SaveEngineSession(sav, "Cobblemon");
        var (box, slot) = Find(sav, pk => pk is not IHomeTrack { Tracker: not 0 });
        var before = sav.GetBoxSlotAtIndex(box, slot);
        var original = Nbt.Bytes(sav.CobblemonAt(box, slot)!);

        var export = session.ExportSlot(box, slot);
        Assert.Equal(CobblemonEntity.Format, export.Format);
        var info = new SaveEngine().TryDescribeEntity(export.Data, "Cobblemon", export.Format);
        Assert.NotNull(info);
        Assert.Equal(before.Species, info.Species);
        Assert.Equal(CobblemonEntity.Format, info.Format);
        var view = EntityBytes.Parse(export.Data, export.Format);
        Assert.Equal(before.EncryptionConstant, view!.EncryptionConstant);
        Assert.Equal("ArchieDxncan", view.OriginalTrainerName);

        // Out of the entry, and back from the Bank into another slot: the same compound, byte for byte.
        sav.SetBoxSlotAtIndex(sav.BlankPKM, box, slot);
        var (emptyBox, emptySlot) = (sav.BoxCount - 1, sav.BoxSlotCount - 1);
        Assert.Equal(0, sav.GetBoxSlotAtIndex(emptyBox, emptySlot).Species);
        Assert.True(BankTransfers.TryImport(session, emptyBox, emptySlot, export.Data, out var refusal, export.Format), refusal);
        Assert.Equal(original, Nbt.Bytes(sav.CobblemonAt(emptyBox, emptySlot)!));

        // And into a game, as the PK9 it is there.
        using var sv = new SaveEngineSession(new SAV9SV(), "Scarlet");
        Assert.True(BankTransfers.TryImport(sv, 0, 0, export.Data, out refusal, export.Format), refusal);
        Assert.Equal(before.Species, sv.SaveFile.GetBoxSlotAtIndex(0, 0).Species);

        // The Bank's own view of it is a one-Pokémon Cobblemon entry that gives the record back.
        using var host = new SaveEngine().OpenEntitySession(export.Data, "Bank", export.Format)!;
        Assert.Equal(original, Nbt.Bytes(CobblemonEntity.Open(host.ExportSlot(0, 0).Data)!.Value.Mon));
    }

    [Fact]
    public void A_Cobblemon_Pokemon_linked_to_HOME_goes_to_the_Bank_as_HOMEs_PK9()
    {
        var sav = Pc();
        using var session = new SaveEngineSession(sav, "Cobblemon");
        var (box, slot) = Find(sav, _ => true);
        var pk = (PK9)sav.GetBoxSlotAtIndex(box, slot);
        pk.Tracker = 0x1234_5678_9ABC;
        sav.SetBoxSlotAtIndex(pk, box, slot);
        Assert.Equal("PK9", session.ExportSlot(box, slot).Format);
    }

    private static (SlotExport Export, PKM Pk) Banked()
    {
        var sav = Pc();
        using var session = new SaveEngineSession(sav, "Cobblemon");
        var (box, slot) = Find(sav, pk => pk is not IHomeTrack { Tracker: not 0 } && pk.CurrentLevel < 90 && !pk.IsEgg);
        return (session.ExportSlot(box, slot), sav.GetBoxSlotAtIndex(box, slot));
    }

    [Fact]
    public void Achievements_read_a_Cobblemon_record_whole()
    {
        var (export, pk) = Banked();
        var entry = new PKForge.Domain.BankEntry(Guid.NewGuid(), 0, 0, new SaveEngine().TryDescribeEntity(export.Data, "Cobblemon", export.Format)!, DateTimeOffset.UtcNow);
        var facts = EntityBytes.AchievementFacts(entry, export.Data)!;
        Assert.Equal(pk.Ball, facts.Ball);
        Assert.Equal(9, facts.Format);
        Assert.Equal(pk.OriginalTrainerName, facts.Trainer);
        Assert.Equal(pk.Move1, facts.Move1);
        Assert.Equal((pk.IsEgg, pk.Gender, pk.Ball, pk.HeldItem), EntityBytes.StoredFacts(entry, export.Data));
    }

    [Fact]
    public void The_Pokepark_knows_a_Cobblemon_Pokemon_as_the_same_one_in_the_Bank_and_in_its_entry()
    {
        var (export, pk) = Banked();
        Assert.Equal(PokemonHistoryService.Soul(pk), ParkSourceReader.Soul(export.Data, export.Format));
        // Scarlet and Violet's rules: no EXP from the daycare, eggs with a partner.
        Assert.Equal(ParkDaycareService.RulesFor(pk), ParkDaycareService.RulesFor(export.Data, export.Format));
        Assert.Equal(export.Data, ParkDaycareService.GrowBytes(export.Data, export.Format, 5000)!.Value.Data);
    }

    [Fact]
    public void A_walk_grows_a_Cobblemon_record_in_its_own_compound()
    {
        var (export, pk) = Banked();
        var grown = HackEntity.Grow(export.Data, CobblemonEntity.Format, 500, 10, level => level + 1)!.Value;
        Assert.True(grown.Exp > 0);
        var after = EntityBytes.Parse(grown.Data, CobblemonEntity.Format)!;
        Assert.Equal(pk.EXP + grown.Exp, after.EXP);
        Assert.Equal(pk.EncryptionConstant, after.EncryptionConstant);
        Assert.Equal(Math.Min(255, pk.CurrentFriendship + grown.Friendship), after.CurrentFriendship);
        Assert.Equal(CobblemonEntity.Open(export.Data)!.Value.Mon.GetString("UUID"), CobblemonEntity.Open(grown.Data)!.Value.Mon.GetString("UUID"));
    }
}
