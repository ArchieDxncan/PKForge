using PKForge.Domain;
using PKForge.Engine.Home;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// A GO Articuno that went GO → Let's Go → HOME → Sword/Shield: HOME keeps its Let's Go data, so it
/// goes back to Let's Go with its awakening values, size and Let's Go moves, not a Sword/Shield copy
/// pushed down a generation.
/// </summary>
public sealed class HomeLetsGoReturnTests
{
    private static PB7 GoArticuno()
    {
        var pk = new PB7
        {
            Species = (ushort)Species.Articuno, PID = 0x2468ACE0, EncryptionConstant = 0x13579BDF,
            TID16 = 1234, SID16 = 5678, OriginalTrainerName = "ARCHIE", Version = GameVersion.GO,
            Language = (int)LanguageID.English, MetLocation = Locations.GO7, MetLevel = 30, Ball = (byte)Ball.Poke,
            MetYear = 19, MetMonth = 6, MetDay = 1,
            Move1 = (ushort)Move.IceBeam, Move2 = (ushort)Move.Fly, Move3 = (ushort)Move.Mist, Move4 = (ushort)Move.Agility,
            IV_HP = 31, IV_ATK = 29, IV_DEF = 27, IV_SPA = 29, IV_SPD = 27, IV_SPE = 12,
            HeightScalar = 100, WeightScalar = 100,
        };
        pk.Nickname = SpeciesName.GetSpeciesNameGeneration(pk.Species, (int)LanguageID.English, 7);
        pk.CurrentLevel = 50;
        pk.AwakeningSetAllTo(200);
        pk.ResetCalculatedValues();
        pk.RefreshChecksum();
        return pk;
    }

    /// <summary>HOME's record after Let's Go and a trip to Sword/Shield: both games' data.</summary>
    private static (HomeEntity Home, byte[] Record) InHomeAfterSwordShield(PB7 pb7)
    {
        var pkh = PKH.ConvertFromPKM(pb7);
        pkh.Tracker = 0x0A0B0C0D0E0F1011;
        pkh.EncryptionSeed = 0x1122334455667788;
        Assert.NotNull(pkh.ConvertToPK8()); // its visit to Sword/Shield
        var record = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(record);
        return (HomeEntity.Read(record)!, record);
    }

    [Fact]
    public void Homes_Let_s_Go_copy_has_its_Let_s_Go_data()
    {
        var (home, record) = InHomeAfterSwordShield(GoArticuno());

        var copy = HomeTracking.GameCopy(HomeTracking.ReadRecord(record)!, "PB7")!;

        var pk = Assert.IsType<PB7>(EntityBytes.Parse(copy.Data, copy.Format));
        Assert.Equal(200, pk.AV_HP);
        Assert.Equal(200, pk.AV_SPE);
        Assert.Equal((ushort)Move.Mist, pk.Move3);
        Assert.Equal(0x0A0B0C0D0E0F1011UL, home.Tracker);
    }

    [Fact]
    public void The_Bank_copy_is_Sword_Shield_s_but_Let_s_Go_gets_HOME_s_Let_s_Go_data()
    {
        var (home, _) = InHomeAfterSwordShield(GoArticuno());
        var bankCopy = HomeTracking.GameCopy(home)!;
        Assert.Equal("PK8", bankCopy.Format);

        var form = HomeForm.Build(bankCopy.Data, bankCopy.Format, home, null, out _, "PB7")!;

        var pk = Assert.IsType<PB7>(EntityBytes.Parse(form.Data, form.Format));
        Assert.Equal(200, pk.AV_ATK);
        Assert.Equal(GameVersion.GO, pk.Version);
        Assert.Equal(Locations.GO7, pk.MetLocation);
        Assert.Equal([(ushort)Move.IceBeam, (ushort)Move.Fly, (ushort)Move.Mist, (ushort)Move.Agility], [pk.Move1, pk.Move2, pk.Move3, pk.Move4]);
    }

    [Fact]
    public void Levels_earned_in_the_Bank_copy_come_with_it()
    {
        var (home, _) = InHomeAfterSwordShield(GoArticuno());
        var played = (PK8)EntityBytes.Parse(HomeTracking.GameCopy(home)!.Data, "PK8")!;
        played.CurrentLevel = 60;
        played.RefreshChecksum();
        var bytes = new byte[played.SIZE_PARTY];
        played.WriteDecryptedDataParty(bytes);

        var form = HomeForm.Build(bytes, "PK8", home, null, out _, "PB7")!;

        var pk = Assert.IsType<PB7>(EntityBytes.Parse(form.Data, form.Format));
        Assert.Equal(60, pk.CurrentLevel);
        Assert.Equal(200, pk.AV_DEF); // HOME's Let's Go data underneath
    }

    /// <summary>The Bank's Sword/Shield copy of it, as any route hands it over (no HOME data with it).</summary>
    private static byte[] SwordCopy(HomeEntity home) => HomeTracking.GameCopy(home)!.Data;

    private static PB7 Arrive(byte[] record, byte[] sent, string label)
    {
        var engine = new SaveEngine { HomeRecords = tracker => tracker == 0x0A0B0C0D0E0F1011 ? record : null };
        using var session = (SaveEngineSession)engine.OpenSession(LetsGoPartyTests.SaveWithPartyOfTwo(), label, SaveFormat.Auto);
        Assert.NotNull(session.ImportSlotWithReport(1, 0, sent, out var refusal, "PK8"));
        return (PB7)EntityBytes.Parse(session.ExportSlot(1, 0).Data, "PB7")!;
    }

    [Theory]
    [InlineData("Pokémon Let's Go, Eevee!")]
    [InlineData("My renamed save")] // the save's name plays no part
    public void Any_route_into_Let_s_Go_finds_HOME_s_Let_s_Go_data_by_its_tracker(string label)
    {
        var (home, record) = InHomeAfterSwordShield(GoArticuno());

        var pk = Arrive(record, SwordCopy(home), label);

        Assert.Equal(200, pk.AV_HP);
        Assert.Equal(200, pk.AV_SPA);
        var homes = new[] { (ushort)Move.IceBeam, (ushort)Move.Fly, (ushort)Move.Mist, (ushort)Move.Agility };
        Assert.Equal(homes.Where(LetsGoMoves.Has), new[] { pk.Move1, pk.Move2, pk.Move3, pk.Move4 }.Where(m => m != 0));
    }

    [Fact]
    public void Without_HOME_s_record_it_converts_as_before()
    {
        var (home, _) = InHomeAfterSwordShield(GoArticuno());

        var pk = Arrive([], SwordCopy(home), "Pokémon Let's Go, Eevee!");

        Assert.Equal(0, pk.AV_HP);
    }

    [Fact]
    public void Same_format_keeps_its_exact_bytes()
    {
        var (home, record) = InHomeAfterSwordShield(GoArticuno());
        var sent = SwordCopy(home);
        var sword = BlankSaveFile.Get(GameVersion.SW, "ARCHIE", LanguageID.English);
        using var session = new SaveEngineSession(sword, null) { HomeSource = _ => record };

        Assert.NotNull(session.ImportSlotWithReport(0, 0, sent, out _, "PK8"));

        var landed = (PK8)EntityBytes.Parse(session.ExportSlot(0, 0).Data, "PK8")!;
        var original = (PK8)EntityBytes.Parse(sent, "PK8")!;
        Assert.Equal(original.Tracker, landed.Tracker);
        Assert.Equal(original.EncryptionConstant, landed.EncryptionConstant);
        Assert.Equal(new[] { original.Move1, original.Move2 }, new[] { landed.Move1, landed.Move2 });
    }
}
