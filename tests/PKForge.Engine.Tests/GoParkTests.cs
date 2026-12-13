using System.Buffers.Binary;
using PKForge.Domain;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>Let's Go's GO Park shows as boxes of its own after the save's 40 boxes.</summary>
public class GoParkTests
{
    private const int ParkBox = 40;

    /// <summary>A GO record as Pokémon GO sends it: species, level, IVs, date and its GO trainer.</summary>
    private static GP1 Record(ushort species, string goTrainer)
    {
        var record = new GP1();
        var data = record.Data;
        System.Text.Encoding.Unicode.GetBytes(goTrainer).CopyTo(data);
        BinaryPrimitives.WriteUInt16LittleEndian(data[0x28..], species);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x2C..], 1234);
        BinaryPrimitives.WriteSingleLittleEndian(data[0x30..], 20f);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x50..], 15);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x54..], 14);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x58..], 13);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x5C..], 2019_06_01);
        data[0x70] = 3; // genderless
        return record;
    }

    private static ISaveEngineSession Open(out SaveEngine engine, out byte[] bytes)
    {
        bytes = LetsGoPartyTests.SaveWithPartyOfTwo(save =>
        {
            save.Park[0] = Record(144, "GoAsh");
            save.Park[7] = Record(1, "GoMisty");
        });
        engine = new SaveEngine();
        return engine.OpenSession(bytes, "Pokémon Let's Go, Eevee!", SaveFormat.Auto);
    }

    [Fact]
    public void The_park_is_a_box_of_its_own_after_the_save_boxes()
    {
        using var session = Open(out _, out _);
        var park = session.Snapshot.Slots.Where(s => s.Box == ParkBox).ToList();

        Assert.Equal(ParkBox + 1, session.Snapshot.Slots.Max(s => s.Box) + 1);
        Assert.Equal(25, park.Count);
        Assert.Equal([144, 1], park.Where(s => s.Species is not null).Select(s => s.Species!.Value));
        Assert.Equal("GO PARK", session.GetBoxName(ParkBox));

        var articuno = session.ReadEntity(ParkBox, 0);
        Assert.Equal(144, articuno.Species);
        Assert.Equal(20, articuno.Level);
        Assert.True(session.ReadEntity(ParkBox, 2).IsEmpty);
        // One reading: the PID is rolled once, so the box, the checks and the move agree.
        Assert.Equal(session.GetShowdownText(ParkBox, 0), session.GetShowdownText(ParkBox, 0));
    }

    [Fact]
    public void Moving_one_out_brings_it_into_the_game_and_empties_its_park_spot()
    {
        using var session = Open(out var engine, out var bytes);
        var seen = (PB7)EntityBytes.Parse(session.ExportSlot(ParkBox, 0).Data, "PB7")!;

        session.MoveSlot(ParkBox, 0, 0, 10);

        var landed = (PB7)EntityBytes.Parse(session.ExportSlot(0, 10).Data, "PB7")!;
        // The Pokémon the park showed is the one that arrives (its PID, nature and IVs were rolled once).
        Assert.Equal((seen.PID, seen.EncryptionConstant, seen.Nature, seen.IV32), (landed.PID, landed.EncryptionConstant, landed.Nature, landed.IV32));
        Assert.Equal(GameVersion.GO, landed.Version);
        Assert.Equal(Locations.GO7, landed.MetLocation);
        Assert.Equal([1], session.Snapshot.Slots.Where(s => s.Box == ParkBox && s.Species is not null).Select(s => s.Species!.Value));

        using var reopened = engine.OpenSession(session.Serialize(), "x", SaveFormat.Auto);
        // Written packed, as the game keeps it: straight after the two party Pokémon, the boxes' first spot.
        Assert.Equal(144, reopened.ReadEntity(0, 0).Species);
        Assert.Equal(1, reopened.ReadEntity(ParkBox, 0).Species);
        Assert.Null(engine.CheckWriteSafety(bytes, session.Serialize(), null));
    }

    [Fact]
    public void Nothing_can_be_put_into_the_park()
    {
        using var session = Open(out _, out _);
        Assert.Throws<InvalidOperationException>(() => session.MoveSlot(-1, 0, ParkBox, 5)); // from the party
        session.MoveSlot(ParkBox, 1, 0, 0); // Bulbasaur out to the boxes' first spot
        Assert.Throws<InvalidOperationException>(() => session.MoveSlot(ParkBox, 0, 0, 0)); // onto a Pokémon
        Assert.Throws<InvalidOperationException>(() => session.ApplyEdit(ParkBox, 0, new EntityEdit(Nickname: "Bird")));
        Assert.Equal(144, session.ReadEntity(ParkBox, 0).Species);
    }

    [Fact]
    public void Releasing_one_clears_its_park_record()
    {
        using var session = Open(out _, out _);
        session.ReleaseSlot(ParkBox, 0);
        Assert.Equal(1, session.ReadEntity(ParkBox, 0).Species);
        Assert.True(session.ReadEntity(ParkBox, 1).IsEmpty);
    }

    [Fact]
    public void An_empty_park_still_has_its_box()
    {
        var engine = new SaveEngine();
        using var session = engine.OpenSession(LetsGoPartyTests.SaveWithPartyOfTwo(), "x", SaveFormat.Auto);
        Assert.Equal(25, session.Snapshot.Slots.Count(s => s.Box == ParkBox && s.Species is null));
    }

    [Fact]
    public void A_park_Pokemon_s_summary_shows_its_GO_trainer_and_CP()
    {
        using var session = Open(out _, out _);

        var go = new MonSummaryService().Build(session, ParkBox, 0)!.GoPark;

        Assert.NotNull(go);
        Assert.Equal("GoAsh", go!.TrainerName);
        Assert.Equal(1234, go.CombatPower);
        Assert.Equal("01/06/2019", go.CaughtOn);
        Assert.Null(((SaveEngineSession)session).GoParkInfoAt(0, 0));
    }
}
