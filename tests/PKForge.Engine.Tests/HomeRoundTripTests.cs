using PKForge.Domain;
using PKForge.Engine.Home;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// A Gen 5 Pokémon taken to HOME by the official route, then brought back to a Gen 5 game by
/// PKForge, must come back as itself: its original PID (kept by Poké Transporter as its encryption
/// constant), so HOME still recognises it.
/// </summary>
public sealed class HomeRoundTripTests
{
    private const ushort Pidove = (ushort)Species.Pidove;
    private const ushort Tid = 12345, Sid = 54321;

    private static PK5 BlackPidove(uint pid)
    {
        var pk = new PK5
        {
            Species = Pidove,
            PID = pid,
            TID16 = Tid,
            SID16 = Sid,
            OriginalTrainerName = "ARCHIE",
            Version = GameVersion.B,
            Language = (int)LanguageID.English,
            MetLocation = 6,
            MetLevel = 8,
            Ball = (byte)Ball.Poke,
            Move1 = (ushort)Move.Gust,
            IV_HP = 31, IV_ATK = 20, IV_DEF = 15, IV_SPA = 10, IV_SPD = 5, IV_SPE = 25,
        };
        pk.Nature = Nature.Adamant;
        pk.Gender = EntityGender.GetFromPID(pid, pk.PersonalInfo.Gender);
        pk.RefreshAbility((int)((pid >> 16) & 1));
        pk.Nickname = SpeciesName.GetSpeciesNameGeneration(Pidove, (int)LanguageID.English, 5);
        pk.CurrentLevel = 10;
        pk.RefreshChecksum();
        return pk;
    }

    /// <summary>Gen 5 → Gen 6 → Gen 7 → Sword/Shield → HOME, as the official route does it;
    /// <paramref name="onSwitch"/> is whatever happened to it on the Switch.</summary>
    private static HomeEntity ToHome(PK5 pk5, Action<PK8>? onSwitch = null)
    {
        var pk8 = (PK8)EntityConverter.ConvertToType(pk5.ConvertToPK6().ConvertToPK7(), typeof(PK8), out _)!;
        pk8.Tracker = 0x0102030405060708;
        onSwitch?.Invoke(pk8);
        pk8.RefreshChecksum();
        var pkh = PKH.ConvertFromPKM(pk8);
        pkh.EncryptionSeed = 0x1122334455667788;
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);
        return HomeEntity.Read(bytes)!;
    }

    /// <summary>HOME's copy, out of HOME as PKForge takes it (to the Bank), then into Black.</summary>
    private static TransferConversion BackToBlack(HomeEntity home)
    {
        var copy = HomeTracking.GameCopy(home)!;
        var modern = EntityBytes.Parse(copy.Data, copy.Format)!;
        var black = BlankSaveFile.Get(GameVersion.B, "ARCHIE", LanguageID.English);
        var back = CrossFormatConverter.Convert(modern, black, out var refusal);
        Assert.True(back is not null, refusal);
        return back!;
    }

    [Fact]
    public void BackInItsOwnGenerationItHasItsOriginalPidAndHomeKnowsItAgain()
    {
        var original = BlackPidove(0x12345678);
        var home = ToHome(original);

        var back = BackToBlack(home);

        Assert.Equal(original.PID, back.Entity.PID);
        Assert.Equal(original.Gender, back.Entity.Gender);
        Assert.Equal(HomeMatchKind.Exact, HomeMatcher.Match(home, back.Entity));
    }

    [Fact]
    public void APidTransporterFlippedForTheNewShinyRuleComesBackAsItWas()
    {
        // Not shiny in Gen 5 (shiny value 10), which the Gen 6 rule (below 16) would make shiny:
        // Poké Transporter flips the PID's top bit, and only the encryption constant keeps the old one.
        const uint low = 0x1234;
        var high = (low ^ Tid ^ Sid ^ 10u) & 0xFFFF;
        var original = BlackPidove(high << 16 | low);
        var home = ToHome(original);
        Assert.NotEqual(original.PID, home.Pokemon.PID); // flipped on the way up

        var back = BackToBlack(home);

        Assert.Equal(original.PID, back.Entity.PID);
        Assert.False(back.Entity.IsShiny);
        Assert.Equal(HomeMatchKind.Exact, HomeMatcher.Match(home, back.Entity));
    }

    [Fact]
    public void AnAbilityCapsuleSinceDoesNotCostItsIdentity()
    {
        var original = BlackPidove(0x12345678);
        var slot = (int)((original.PID >> 16) & 1);
        var home = ToHome(original, pk8 => pk8.RefreshAbility(1 - slot)); // the capsule, on the Switch

        var back = BackToBlack(home);

        Assert.Equal(original.PID, back.Entity.PID);
        Assert.Equal(original.Ability, back.Entity.Ability);
        Assert.Contains(back.Warnings, w => w.Contains("original PID is back", StringComparison.Ordinal));
        Assert.Equal(HomeMatchKind.Exact, HomeMatcher.Match(home, back.Entity));
    }

    [Fact]
    public void AConvertingImportNotesTheTrailOnlyOnceTheSaveIsWritten()
    {
        // A Gen 8-born Pokémon has no older identity to restore: going back to Black, it gets a
        // new PID, and the trail is what still ties it to its HOME copy.
        var pk8 = new PK8 { Species = Pidove, PID = 0x0BADF00D, EncryptionConstant = 0x0BADF00D, TID16 = Tid, SID16 = Sid,
            OriginalTrainerName = "ARCHIE", Version = GameVersion.SW, Language = (int)LanguageID.English, MetLevel = 5,
            Ball = (byte)Ball.Poke, Move1 = (ushort)Move.Gust, IV_HP = 31, Tracker = 0x0A0B0C0D0E0F1011 };
        pk8.Nature = Nature.Adamant;
        pk8.Gender = 1;
        pk8.Nickname = SpeciesName.GetSpeciesNameGeneration(Pidove, (int)LanguageID.English, 8);
        pk8.CurrentLevel = 10;
        pk8.RefreshChecksum();
        var bytes = new byte[pk8.SIZE_PARTY];
        pk8.WriteDecryptedDataParty(bytes);

        var trail = new IdentityTrail();
        using var black = new SaveEngineSession(BlankSaveFile.Get(GameVersion.B, "ARCHIE", LanguageID.English), null) { Trail = trail };
        Assert.NotNull(black.ImportSlotWithReport(0, 0, bytes, out var refusal, "PK8"));
        Assert.Null(refusal);
        var landed = PokemonHistoryService.Soul(EntityBytes.Parse(black.ExportSlot(0, 0).Data, "PK5")!);
        var home = PokemonHistoryService.Soul(pk8);
        Assert.Single(trail.Group(home)); // nothing noted before the save is written

        black.CommitHistory();
        Assert.Contains(landed, trail.Group(home));
    }

    [Fact]
    public void AGameCopyAlreadyAheadWhenLinkedIsNotInSync()
    {
        // HOME has it at level 10; the game copy was played to 30 before PKForge linked them, so
        // its starting point (the baseline) is already level 30.
        var game = BlackPidove(0x12345678);
        var home = ToHome(game);
        game.CurrentLevel = 30;
        game.RefreshChecksum();
        var baseline = HomeMatcher.Baseline(game);

        Assert.Contains(HomeDiff.Compare(home, game, baseline), c => c.Kind == HomeChangeKind.Level && c.Text.Contains("→ 30", StringComparison.Ordinal));
    }

    [Fact]
    public void AHomeCopyAlreadyAheadWhenLinkedIsNotInSync()
    {
        // The other way round: HOME's copy is at 30 from the start, the game copy at 10.
        var game = BlackPidove(0x12345678);
        var played = (PK5)game.Clone();
        played.CurrentLevel = 30;
        played.RefreshChecksum();
        var home = ToHome(played);
        var homeAtLink = HomeTracking.HomeBaselineOf(home);

        Assert.Contains(HomeDiff.CompareHome(home, game, homeAtLink), c => c.Kind == HomeChangeKind.Level);
        Assert.Empty(HomeDiff.Compare(home, game, HomeMatcher.Baseline(game)));
    }
}
