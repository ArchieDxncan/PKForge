using PKForge.Engine.Home;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// A Pokémon from Legends: Arceus, BD/SP, S/V or FR/LG VC that HOME sent to Sword/Shield carries
/// Sword or Shield as its game and a stand-in met location: the summary shows the real game (and,
/// from HOME's own block, the real met place), while the stored data stays Sword/Shield's.
/// </summary>
public sealed class HomeOriginGameTests
{
    private static PK8 SwordCopy(GameVersion stored, ushort met)
    {
        var pk = new PK8
        {
            Species = (ushort)Species.Pikachu,
            PID = 0x12345678,
            EncryptionConstant = 0x87654321,
            TID16 = 12345,
            SID16 = 54321,
            OriginalTrainerName = "ARCHIE",
            Version = stored,
            Language = (int)LanguageID.English,
            MetLocation = met,
            MetLevel = 10,
            Ball = (byte)Ball.Poke,
            Move1 = (ushort)Move.ThunderShock,
        };
        pk.Nickname = SpeciesName.GetSpeciesNameGeneration(pk.Species, pk.Language, 8);
        pk.CurrentLevel = 10;
        pk.RefreshChecksum();
        return pk;
    }

    [Theory]
    [InlineData(GameVersion.SW, LocationsHOME.SWLA, GameVersion.PLA)]
    [InlineData(GameVersion.SW, LocationsHOME.SWBD, GameVersion.BD)]
    [InlineData(GameVersion.SH, LocationsHOME.SHSP, GameVersion.SP)]
    [InlineData(GameVersion.SW, LocationsHOME.SWSL, GameVersion.SL)]
    [InlineData(GameVersion.SW, LocationsHOME.SWFR, GameVersion.FRX)]
    [InlineData(GameVersion.SW, 6, GameVersion.SW)] // an ordinary Galar catch
    public void TheSummaryShowsTheRealGameButKeepsTheStoredOne(GameVersion stored, ushort met, GameVersion real)
    {
        var pk = SwordCopy(stored, met);
        using var session = new SaveEngine().OpenEntitySession(pk.Data.ToArray(), "test", "PK8");
        Assert.NotNull(session);

        var info = session!.GetMetInfo(0, 0);

        Assert.Equal(GameInfo.GetVersionName(real), info.VersionName);
        Assert.Equal((int)stored, info.Version);
        Assert.Equal(met, info.MetLocation);
        Assert.Equal(real != stored, info.MetLocationName.Contains("exact place not kept", StringComparison.Ordinal));
    }

    [Fact]
    public void HomeStillKnowsTheRealPlaceFromItsLegendsArceusBlock()
    {
        var pa8 = new PA8
        {
            Species = (ushort)Species.Pikachu,
            PID = 0x12345678,
            EncryptionConstant = 0x87654321,
            TID16 = 12345,
            SID16 = 54321,
            OriginalTrainerName = "ARCHIE",
            Version = GameVersion.PLA,
            Language = (int)LanguageID.English,
            MetLocation = 6,
            MetLevel = 12,
            Ball = (byte)Ball.LAPoke,
            Tracker = 0x0102030405060708,
        };
        pa8.Nickname = SpeciesName.GetSpeciesNameGeneration(pa8.Species, pa8.Language, 8);
        pa8.CurrentLevel = 12;
        pa8.RefreshChecksum();
        var place = GameInfo.GetLocationName(false, pa8.MetLocation, pa8.Format, pa8.Generation, pa8.Version);
        Assert.False(string.IsNullOrEmpty(place));

        var pkh = PKH.ConvertFromPKM(pa8);
        Assert.NotNull(pkh.ConvertToPK8()); // it visited Sword/Shield: HOME made that block too
        pkh.EncryptionSeed = 0x1122334455667788;
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);
        var home = HomeEntity.Read(bytes)!;

        // What PKForge shows first is the Sword/Shield block, with HOME's stand-in.
        var shown = home.ToGameFormat()!;
        Assert.IsType<PK8>(shown);
        Assert.True(HomeOrigin.IsStandIn(shown));

        var real = home.OriginalMet();
        Assert.NotNull(real);
        Assert.Equal(GameInfo.GetVersionName(GameVersion.PLA), real!.VersionName);
        Assert.Equal(place, real.MetLocationName);
        Assert.Equal(12, real.MetLevel);
    }

    [Fact]
    public void NothingBetterIsMadeUpForAnOrdinarySwordCatch()
    {
        var pk8 = SwordCopy(GameVersion.SW, 6);
        pk8.Tracker = 0x0102030405060708;
        pk8.RefreshChecksum();
        var pkh = PKH.ConvertFromPKM(pk8);
        pkh.EncryptionSeed = 0x1122334455667788;
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);

        Assert.Null(HomeEntity.Read(bytes)!.OriginalMet());
    }
}
