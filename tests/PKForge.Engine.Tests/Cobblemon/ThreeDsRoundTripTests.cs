using PKForge.Engine.Cobblemon;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests.Cobblemon;

/// <summary>An Ultra Sun Pokémon into Cobblemon and back: its moves stay its own, and it comes home
/// to the 3DS from somewhere.</summary>
public sealed class ThreeDsRoundTripTests
{
    private static readonly ushort[] Moves = [(ushort)Move.StoneEdge, (ushort)Move.Accelerock, (ushort)Move.Crunch, (ushort)Move.SwordsDance];

    private static SAVCobblemon Cobblemon()
    {
        var pc = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Cobblemon", "Fixtures", "harvey-pc.dat"));
        return new SAVCobblemon(new CobblemonPack
        {
            Kind = CobblemonPackKind.Save,
            Boxes = 60,
            Players = new Dictionary<string, string>(),
            Files = [new CobblemonPackFile(CobblemonPackFile.Pc, "p.dat", pc)],
        });
    }

    private static SaveFile UltraSun()
    {
        var us = BlankSaveFile.Get(GameVersion.US, "Archie", LanguageID.English);
        var console = (IRegionOrigin)us;
        console.ConsoleRegion = 2;
        console.Country = 64;
        console.Region = 5;
        return us;
    }

    private static PK7 Lycanroc(SaveFile us)
    {
        var pk = new PK7
        {
            Species = (ushort)Species.Lycanroc, CurrentLevel = 50, Version = GameVersion.US,
            OriginalTrainerName = us.OT, TID16 = us.TID16, SID16 = us.SID16, Language = 2,
            MetLocation = 30, MetLevel = 5, EncryptionConstant = 0x12345678, PID = 0x9ABCDEF0, Ball = 4,
            ConsoleRegion = 2, Country = 64, Region = 5,
        };
        pk.SetMoves(Moves);
        pk.HealPP();
        pk.RefreshChecksum();
        return pk;
    }

    [Fact]
    public void A_3DS_Pokemon_keeps_its_moves_in_Cobblemon_and_back()
    {
        var us = UltraSun();
        var inCobblemon = CrossFormatConverter.Convert(Lycanroc(us), Cobblemon(), out _)!.Entity;
        Assert.Equal(Moves, inCobblemon.Moves);

        var back = CrossFormatConverter.Convert(inCobblemon, us, out _)!.Entity;
        Assert.Equal(Moves, back.Moves);
    }

    [Fact]
    public void A_Pokemon_back_in_a_3DS_game_has_its_geolocation()
    {
        var us = UltraSun();
        var inCobblemon = CrossFormatConverter.Convert(Lycanroc(us), Cobblemon(), out _)!.Entity;
        var back = (PK7)CrossFormatConverter.Convert(inCobblemon, us, out _)!.Entity;
        Assert.Equal((2, 64, 5), (back.ConsoleRegion, back.Country, back.Region));
        Assert.True(back.Valid);
    }

    [Fact]
    public void A_handled_Pokemon_in_a_3DS_game_remembers_where_its_handler_is()
    {
        var us = UltraSun();
        var other = BlankSaveFile.Get(GameVersion.UM, "Sof", LanguageID.English);
        var theirs = Lycanroc(other);
        theirs.TID16 = 4321;
        theirs.CurrentHandler = 1;
        theirs.HandlingTrainerName = us.OT;
        theirs.RefreshChecksum();
        var back = (PK7)CrossFormatConverter.Convert(theirs, us, out _)!.Entity;
        Assert.Equal(1, back.CurrentHandler);
        Assert.Equal((64, 5), (back.Geo1_Country, back.Geo1_Region));
    }

    [Fact]
    public void Geolocation_it_already_has_is_kept()
    {
        var us = UltraSun();
        var pk = Lycanroc(us);
        pk.ConsoleRegion = 1; pk.Country = 49; pk.Region = 7;
        var moved = (PK7)CrossFormatConverter.Convert(pk, us, out _)!.Entity;
        Assert.Equal((1, 49, 7), (moved.ConsoleRegion, moved.Country, moved.Region));
    }

    [Fact]
    public void A_species_Scarlet_and_Violet_lack_can_go_into_Cobblemon()
    {
        var us = UltraSun();
        var pk = Lycanroc(us);
        // The first species Ultra Sun has and Scarlet/Violet have not.
        pk.Species = Enumerable.Range(1, 807).Select(n => (ushort)n)
            .First(n => PersonalTable.USUM.IsPresentInGame(n, 0) && !PersonalTable.SV.IsPresentInGame(n, 0));
        pk.SetMoves([(ushort)Move.Tackle]);
        pk.HealPP();
        pk.RefreshChecksum();
        Assert.False(PersonalTable.SV.IsPresentInGame(pk.Species, 0));
        var bytes = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(bytes);

        var engine = new SaveEngine();
        using var session = engine.OpenSession(Cobblemon().Write().ToArray(), "World");
        var snapshot = session.Snapshot;
        Assert.NotNull(TransferCompatibility.ExplainRefusal(bytes, "It", snapshot.Format, snapshot.Generation, "World", "PK7"));
        Assert.Null(TransferCompatibility.ExplainRefusal(bytes, "It", snapshot, "World", "PK7"));

        // Pokémon History is not asked: Cobblemon is no Scarlet, to restore a Scarlet copy into.
        var historyAsked = false;
        ((SaveEngineSession)session).HistorySource = () => { historyAsked = true; return null; };
        var empty = snapshot.Slots.First(s => s.Box >= 0 && s.Species is null);
        var landed = ((SaveEngineSession)session).ImportSlotWithReport(empty.Box, empty.Slot, bytes, out var refusal, "PK7");
        Assert.True(landed is not null, refusal);
        Assert.Equal(pk.Species, landed!.Entity.Species);
        Assert.False(historyAsked);
    }
}
