using PKForge.Domain;
using PKForge.Engine.Home;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>A Pokémon's HOME form: what the Bank shows and gives to Switch games.</summary>
public sealed class HomeFormTests
{
    private const ushort Tid = 12345, Sid = 54321;

    private static PK5 BlackPidove()
    {
        var pk = new PK5
        {
            Species = (ushort)Species.Pidove, PID = 0x12345678, TID16 = Tid, SID16 = Sid, OriginalTrainerName = "ARCHIE",
            Version = GameVersion.B, Language = (int)LanguageID.English, MetLocation = 6, MetLevel = 8, Ball = (byte)Ball.Poke,
            Move1 = (ushort)Move.Gust, IV_HP = 31, IV_ATK = 20, IV_DEF = 15, IV_SPA = 10, IV_SPD = 5, IV_SPE = 25,
        };
        pk.Nature = Nature.Adamant;
        pk.Gender = EntityGender.GetFromPID(pk.PID, pk.PersonalInfo.Gender);
        pk.RefreshAbility((int)((pk.PID >> 16) & 1));
        pk.Nickname = SpeciesName.GetSpeciesNameGeneration(pk.Species, (int)LanguageID.English, 5);
        pk.CurrentLevel = 10;
        pk.RefreshChecksum();
        return pk;
    }

    private static HomeEntity ToHome(PK5 pk5)
    {
        var pk8 = (PK8)EntityConverter.ConvertToType(pk5.ConvertToPK6().ConvertToPK7(), typeof(PK8), out _)!;
        pk8.Tracker = 0x0102030405060708;
        pk8.RibbonChampionGalar = true; // earned on the Switch
        pk8.RefreshChecksum();
        var pkh = PKH.ConvertFromPKM(pk8);
        pkh.EncryptionSeed = 0x1122334455667788;
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);
        return HomeEntity.Read(bytes)!;
    }

    private static byte[] Bytes(PKM pk)
    {
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);
        return data;
    }

    [Fact]
    public void ALinkedPokemonIsHomesCopyWithItsGamePlayOnTop()
    {
        var black = BlackPidove();
        var home = ToHome(black);
        var played = (PK5)black.Clone();
        played.Species = (ushort)Species.Tranquill;
        played.CurrentLevel = 30;
        played.Move2 = (ushort)Move.QuickAttack;
        played.RefreshChecksum();

        var form = HomeForm.Build(Bytes(played), "PK5", home, null, out _);

        var pk = Assert.IsType<PK8>(EntityBytes.Parse(form!.Data, form.Format));
        Assert.Equal(home.Tracker, pk.Tracker);
        Assert.Equal(home.Pokemon.EncryptionConstant, pk.EncryptionConstant);
        Assert.True(pk.RibbonChampionGalar); // HOME's own, which Black cannot hold
        Assert.Equal((ushort)Species.Tranquill, pk.Species);
        Assert.Equal(30, pk.CurrentLevel);
        Assert.Contains((ushort)Move.QuickAttack, new[] { pk.Move1, pk.Move2, pk.Move3, pk.Move4 });
    }

    [Fact]
    public void APokemonNotInHomeTakesTheOfficialRouteUp()
    {
        var wingull = new PK3
        {
            Species = (ushort)Species.Wingull, PID = 0x0000_0003, TID16 = Tid, SID16 = Sid, OriginalTrainerName = "ARCHIE",
            Version = GameVersion.E, Language = (int)LanguageID.English, MetLocation = 16, MetLevel = 5, Ball = (byte)Ball.Poke,
            Move1 = (ushort)Move.WaterGun, IV_HP = 31,
        };
        wingull.Gender = EntityGender.GetFromPID(wingull.PID, wingull.PersonalInfo.Gender);
        wingull.Nickname = SpeciesName.GetSpeciesNameGeneration(wingull.Species, (int)LanguageID.English, 3);
        wingull.CurrentLevel = 12;
        wingull.RefreshChecksum();

        var form = HomeForm.Build(Bytes(wingull), "PK3", null, null, out _);

        var pk = Assert.IsType<PK8>(EntityBytes.Parse(form!.Data, form.Format));
        Assert.Equal((ushort)Species.Wingull, pk.Species);
        Assert.Equal(12, pk.CurrentLevel);
        Assert.Equal(wingull.PID, pk.EncryptionConstant); // Poké Transporter's rule
        Assert.Equal("ARCHIE", pk.OriginalTrainerName);
        // Out of its own game, its own trainer is its handler (as after a real transfer), never
        // the placeholder save's.
        Assert.Equal("ARCHIE", pk.HandlingTrainerName);
    }

    [Fact]
    public void ASwitchPokemonNotInHomeIsItsOwnHomeForm()
    {
        var pk8 = new PK8 { Species = (ushort)Species.Wingull, PID = 1, EncryptionConstant = 1, TID16 = Tid, SID16 = Sid,
            OriginalTrainerName = "ARCHIE", Version = GameVersion.SW, Language = 2, CurrentLevel = 5 };
        pk8.RefreshChecksum();
        Assert.Null(HomeForm.Build(Bytes(pk8), "PK8", null, null, out _));
    }

    [Fact]
    public void WithHistoryItGetsBackWhatItHadInSword()
    {
        // A Sword Wingull that went to Emerald with history on comes back to its Sword self.
        var sw = BlankSaveFile.Get(GameVersion.SW, "ARCHIE", LanguageID.English);
        var pk8 = new PK8 { Species = (ushort)Species.Wingull, TID16 = (ushort)sw.TID16, SID16 = (ushort)sw.SID16, OriginalTrainerName = "ARCHIE",
            Version = GameVersion.SW, Language = 2, MetLocation = 122, MetLevel = 8, Ball = (byte)Ball.Dusk, Move1 = (ushort)Move.WaterGun,
            IV_HP = 31, Tracker = 0x0A0B0C0D0E0F1011 };
        pk8.PID = 0x87654321;
        pk8.EncryptionConstant = 0x11223344;
        pk8.Nature = Nature.Adamant;
        pk8.Gender = EntityGender.GetFromPID(pk8.PID, pk8.PersonalInfo.Gender);
        pk8.ClearNickname();
        pk8.CurrentLevel = 15;
        pk8.RefreshAbility(0);
        pk8.RefreshChecksum();
        var store = new InMemoryPokemonHistoryStore();
        var em = BlankSaveFile.Get(GameVersion.E, "ARCHIE", LanguageID.English);
        using (var emerald = new SaveEngineSession(em, null) { HistorySource = () => store })
        {
            Assert.NotNull(emerald.ImportSlotWithReport(0, 0, Bytes(pk8), out _, "PK8"));
            emerald.CommitHistory();
        }
        var inEmerald = em.GetBoxSlotAtIndex(0, 0);

        var form = HomeForm.Build(Bytes(inEmerald), "PK3", null, store, out _);

        var pk = Assert.IsType<PK8>(EntityBytes.Parse(form!.Data, form.Format));
        Assert.Equal(pk8.EncryptionConstant, pk.EncryptionConstant);
        Assert.Equal(pk8.Tracker, pk.Tracker);
        Assert.Equal(122, pk.MetLocation);
        Assert.Equal((byte)Ball.Dusk, pk.Ball);
    }
}
