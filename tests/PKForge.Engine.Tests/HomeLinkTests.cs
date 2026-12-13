using PKForge.Domain;
using PKForge.Engine.Home;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// The HOME tracker's engine: a Gen 5 Pokémon taken through the official route into HOME's
/// format (Transporter to Gen 6, Bank to Gen 7, HOME) must be recognised as itself back in its
/// Black save, and what it did there since must be named; a different Pokémon must not match.
/// </summary>
public sealed class HomeLinkTests
{
    private const ushort Pidove = (ushort)Species.Pidove, Tranquill = (ushort)Species.Tranquill;

    private static PK5 BlackPidove(uint pid = 0x12345678)
    {
        var pk = new PK5
        {
            Species = Pidove,
            PID = pid,
            TID16 = 12345,
            SID16 = 54321,
            OriginalTrainerName = "ARCHIE",
            Version = GameVersion.B,
            Language = (int)LanguageID.English,
            MetLocation = 6, // Route 3
            MetLevel = 8,
            Ball = (byte)Ball.Poke,
            Move1 = (ushort)Move.Gust,
            Move2 = (ushort)Move.Growl,
            IV_HP = 31, IV_ATK = 20, IV_DEF = 15, IV_SPA = 10, IV_SPD = 5, IV_SPE = 25,
            OriginalTrainerFriendship = 70,
        };
        pk.Nature = Nature.Adamant;
        pk.Nickname = SpeciesName.GetSpeciesNameGeneration(Pidove, (int)LanguageID.English, 5);
        pk.CurrentLevel = 10;
        pk.RefreshChecksum();
        return pk;
    }

    /// <summary>Gen 5 → Gen 6 → Gen 7 → Sword/Shield → HOME's record, as the official route does it.</summary>
    private static HomeEntity ToHome(PK5 pk5)
    {
        var pk6 = pk5.ConvertToPK6();
        var pk7 = pk6.ConvertToPK7();
        var pk8 = EntityConverter.ConvertToType(pk7, typeof(PK8), out var result) as PK8;
        Assert.Equal(EntityConverterResult.Success, result);
        pk8!.Tracker = 0xABCDEF0123456789;
        var pkh = PKH.ConvertFromPKM(pk8);
        pkh.EncryptionSeed = 0x1122334455667788; // HOME seeds every record; zero means an empty slot
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);
        return HomeEntity.Read(bytes) ?? throw new InvalidOperationException("HOME record did not read back");
    }

    [Fact]
    public void TheSameGen5PokemonMatchesItsHomeCopyExactly()
    {
        var black = BlackPidove();
        var home = ToHome(black);

        Assert.Equal(0xABCDEF0123456789ul, home.Tracker);
        Assert.Equal(black.PID, home.Pokemon.EncryptionConstant); // Transporter: the old PID is the EC
        Assert.Equal(HomeMatchKind.Exact, HomeMatcher.Match(home, black));
    }

    [Fact]
    public void AnotherPokemonOfTheSameTrainerDoesNotMatch()
    {
        var home = ToHome(BlackPidove());
        Assert.Null(HomeMatcher.Match(home, BlackPidove(pid: 0x0BADF00D)));

        var otherIvs = BlackPidove();
        otherIvs.IV_ATK = 0;
        Assert.Null(HomeMatcher.Match(home, otherIvs));
    }

    [Fact]
    public void AnEvolvedLevelledCopyStillMatchesAndItsChangesAreNamed()
    {
        var black = BlackPidove();
        var home = ToHome(black);
        var baseline = HomeMatcher.Baseline(black);

        var played = (PK5)black.Clone();
        played.Species = Tranquill;
        played.CurrentLevel = 25;
        played.Move3 = (ushort)Move.QuickAttack;
        played.EV_SPE = 40;
        played.RefreshChecksum();

        Assert.Equal(HomeMatchKind.Exact, HomeMatcher.Match(home, played));
        var changes = HomeDiff.Compare(home, played, baseline);
        Assert.Contains(changes, c => c.Kind == HomeChangeKind.Evolved && c.Text.Contains("Tranquill", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Kind == HomeChangeKind.Level && c.Text.Contains("→ 25", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Kind == HomeChangeKind.Moves && c.Text.Contains("Quick Attack", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Kind == HomeChangeKind.EffortValues && c.Text.Contains("Spe +40", StringComparison.Ordinal));
    }

    [Fact]
    public void Teaching_it_an_HM_is_not_a_change()
    {
        var black = BlackPidove();
        var home = ToHome(black);
        var played = (PK5)black.Clone();
        played.Move4 = (ushort)Move.Fly;
        played.RefreshChecksum();

        Assert.DoesNotContain(HomeDiff.Compare(home, played, HomeMatcher.Baseline(black)), c => c.Kind == HomeChangeKind.Moves);
    }

    [Fact]
    public void AnUntouchedCopyHasNoChanges()
    {
        var black = BlackPidove();
        var home = ToHome(black);
        Assert.Empty(HomeDiff.Compare(home, black, HomeMatcher.Baseline(black)));
    }

    [Fact]
    public void EncryptedRecordsReadLikeDecryptedOnes()
    {
        var home = ToHome(BlackPidove());
        var encrypted = HomeCrypto.Encrypt(home.Decrypted);
        var again = HomeEntity.Read(encrypted);
        Assert.NotNull(again);
        Assert.Equal(home.Tracker, again!.Tracker);
        Assert.Equal(home.Hash, again.Hash);
    }

    /// <summary>A Red Pidgey (nicknamed or not), and HOME's record of it after the Virtual Console transfer.</summary>
    private static (PK1 Game, HomeEntity Home) RedPidgey(string? nickname)
    {
        var pk1 = new PK1 { Species = (ushort)Species.Pidgey, TID16 = 24680, OriginalTrainerName = "ARCHIE", CurrentLevel = 12 };
        pk1.Nickname = nickname ?? SpeciesName.GetSpeciesNameGeneration(pk1.Species, (int)LanguageID.English, 1);
        var pk8 = EntityConverter.ConvertToType(pk1.ConvertToPK7(), typeof(PK8), out var result) as PK8;
        Assert.Equal(EntityConverterResult.Success, result);
        pk8!.Tracker = 0x0102030405060708;
        var pkh = PKH.ConvertFromPKM(pk8);
        pkh.EncryptionSeed = 0x1122334455667788;
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);
        return (pk1, HomeEntity.Read(bytes)!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("BIRDY")]
    public void AGameBoyPokemonMatchesHomeExactlyByWhatTheTransferKeeps(string? nickname)
    {
        var (game, home) = RedPidgey(nickname);

        Assert.Equal(HomeMatchKind.Exact, HomeMatcher.Match(home, game));
    }

    [Fact]
    public void AGameBoyPokemonWithAnotherNicknameSpeciesOrTrainerIdIsNotLinked()
    {
        var (game, home) = RedPidgey("BIRDY");

        var renamed = (PK1)game.Clone();
        renamed.Nickname = "PIDGE";
        Assert.Null(HomeMatcher.Match(home, renamed));

        var plain = (PK1)game.Clone();
        plain.Nickname = SpeciesName.GetSpeciesNameGeneration(plain.Species, (int)LanguageID.English, 1);
        Assert.Null(HomeMatcher.Match(home, plain));

        var evolved = (PK1)game.Clone();
        evolved.Species = (ushort)Species.Pidgeotto;
        Assert.Null(HomeMatcher.Match(home, evolved));

        var other = (PK1)game.Clone();
        other.TID16 = 13579;
        Assert.Null(HomeMatcher.Match(home, other));
    }

    [Fact]
    public void AGameBoyPokemonIsNotLinkedToOneHomeHoldsInAnotherBall()
    {
        var (game, home) = RedPidgey("BIRDY");
        var pk = home.Pokemon;
        var pkh = PKH.ConvertFromPKM((PK8)home.ToGameFormat(typeof(PK8))!);
        pkh.Ball = (byte)Ball.Great;
        pkh.EncryptionSeed = 0x1122334455667788;
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);

        Assert.Equal((byte)Ball.Poke, pk.Ball);
        Assert.Null(HomeMatcher.Match(HomeEntity.Read(bytes)!, game));
    }

    [Fact]
    public void AnEmptySlotIsNotAPokemon()
    {
        Assert.Null(HomeEntity.Read(new byte[HomeEntity.SlotSize]));
    }

    [Fact]
    public void TheUpdatedCopyKeepsTheTrackerAndCarriesThePlay()
    {
        var black = BlackPidove();
        var home = ToHome(black);
        var played = (PK5)black.Clone();
        played.Species = Tranquill;
        played.CurrentLevel = 30;
        played.RefreshChecksum();

        var copy = HomeUpdateBuilder.Build(home, played, typeof(PK9), out var notes, out var refusal);
        if (copy is null)
        {
            // Pidove's line is not in Scarlet/Violet: HOME cannot send it there, and says so.
            Assert.NotNull(refusal);
            copy = HomeUpdateBuilder.Build(home, played, typeof(PK8), out notes, out refusal);
        }
        Assert.NotNull(copy);
        Assert.Equal(home.Tracker, ((IHomeTrack)copy!).Tracker);
        Assert.Equal(home.Pokemon.EncryptionConstant, copy.EncryptionConstant);
        Assert.Equal(30, copy.CurrentLevel);
        Assert.NotEmpty(notes);
    }

    [Fact]
    public void LinkStatesFollowTheImportAndTheCheck()
    {
        var entry = new HomeEntryInfo(1, Pidove, 0, "Pidove", "ARCHIE", 10, 560, false, 0, 0, HomeSource.Dump,
            DateTimeOffset.UtcNow, true, 4, "AA", 5);
        var link = new HomeLink(1, "doc", "Black", "soul", 0, 0, HomeMatchKind.Copied, DateTimeOffset.UtcNow);

        Assert.Equal(HomeLinkState.UpToDate, HomeTracker.StateOf(link, entry, copyFound: true, changes: 0));
        Assert.Equal(HomeLinkState.ChangedInGame, HomeTracker.StateOf(link, entry, true, 2));
        Assert.Equal(HomeLinkState.CopyNotFound, HomeTracker.StateOf(link, entry, false, 0));
        Assert.Equal(HomeLinkState.NotInHome, HomeTracker.StateOf(link, entry with { InLatestImport = false }, true, 0));
        Assert.Equal(HomeLinkState.WaitingForHome, HomeTracker.StateOf(link with { UpdateHash = "AA" }, entry, true, 2));
        Assert.Equal(HomeLinkState.ChangedInGame, HomeTracker.StateOf(link with { UpdateHash = "BB" }, entry, true, 2));
        Assert.Equal(HomeLinkState.Unconfirmed, HomeTracker.StateOf(link with { Confirmed = false }, entry, true, 0));
    }

    /// <summary>The same Pidove, played on the Switch after it reached HOME: evolved and levelled there.</summary>
    private static HomeEntity PlayedInHome(PK5 black)
    {
        var played = (PK5)black.Clone();
        played.Species = Tranquill;
        played.CurrentLevel = 30;
        played.Move3 = (ushort)Move.QuickAttack;
        played.RefreshChecksum();
        return ToHome(played);
    }

    [Fact]
    public void ANewerHomeCopyIsReportedOnTheHomeSideOnly()
    {
        var black = BlackPidove();
        var atLink = HomeTracking.HomeBaselineOf(ToHome(black));
        var newer = PlayedInHome(black);

        Assert.Equal(HomeMatchKind.Exact, HomeMatcher.Match(newer, black));
        Assert.Empty(HomeDiff.Compare(newer, black, HomeMatcher.Baseline(black))); // the game did nothing
        var homeSide = HomeDiff.CompareHome(newer, black, atLink);
        Assert.Contains(homeSide, c => c.Kind == HomeChangeKind.Evolved && c.Text.Contains("in HOME", StringComparison.Ordinal));
        Assert.Contains(homeSide, c => c.Kind == HomeChangeKind.Level && c.Text.Contains("→ 30", StringComparison.Ordinal));
        Assert.Contains(homeSide, c => c.Kind == HomeChangeKind.Moves && c.Text.Contains("Quick Attack", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUpdateFromHomeRewritesAPartyMemberWhereItIsEvenInAFullParty()
    {
        var save = BlankSaveFile.Get(GameVersion.B, "ARCHIE", LanguageID.English);
        using var session = new SaveEngineSession(save, null);
        var black = BlackPidove();
        // A full party: five others, and the Pidove third.
        for (var i = 0; i < 6; i++)
        {
            var member = i == 2 ? black : BlackPidove(0x1000u + (uint)i);
            var party = (PK5)member.Clone();
            party.ResetPartyStats();
            save.SetPartySlotAtIndex(party, i, EntityImportSettings.None);
        }
        Assert.Equal(6, save.PartyCount);

        var export = session.ExportSlot(-1, 2);
        var copy = HomeTracking.RefreshedGameCopy(PlayedInHome(black), export.Data, export.Format, out _, out _, out var refusal);
        Assert.Null(refusal);
        Assert.True(HomeTracking.WriteInPlace(session, -1, 2, copy!, out var why), why);

        Assert.Equal(6, save.PartyCount); // nothing added, nothing refused
        var updated = save.GetPartySlotAtIndex(2);
        Assert.Equal(Tranquill, updated.Species);
        Assert.Equal(30, updated.CurrentLevel);
        Assert.Equal(black.PID, updated.PID);
        Assert.Equal(6, updated.MetLocation); // its own met place stays
        Assert.Equal(Pidove, save.GetPartySlotAtIndex(3).Species); // the others are untouched
    }

    [Fact]
    public void UpdatingTheGameCopyFromHomeKeepsWhatOnlyTheGameHasAndClearsTheChanges()
    {
        var black = BlackPidove();
        black.HeldItem = 155; // Oran Berry: HOME never holds items
        black.RefreshChecksum();
        var atLink = HomeTracking.HomeBaselineOf(ToHome(black));
        var newer = PlayedInHome(black);

        var refreshed = HomeGameRefresh.Build(newer, black, out var applied, out _, out var refusal);
        Assert.Null(refusal);
        Assert.NotNull(refreshed);
        var pk5 = Assert.IsType<PK5>(refreshed);
        Assert.Equal(Tranquill, pk5.Species);
        Assert.Equal(30, pk5.CurrentLevel);
        Assert.Equal(black.PID, pk5.PID);
        Assert.Equal(155, pk5.HeldItem);
        Assert.NotEmpty(applied);

        // Both sides now agree: nothing is behind either way.
        Assert.Empty(HomeDiff.CompareHome(newer, pk5, atLink));
        Assert.Empty(HomeDiff.Compare(newer, pk5, HomeMatcher.Baseline(pk5)));
    }

    [Fact]
    public void AGameChangeStopsCountingOnceHomeHasIt()
    {
        var black = BlackPidove();
        var baseline = HomeMatcher.Baseline(black);
        var played = (PK5)black.Clone();
        played.Species = Tranquill;
        played.CurrentLevel = 30;
        played.Move3 = (ushort)Move.QuickAttack;
        played.RefreshChecksum();
        // Re-imported to HOME: HOME's copy now has what the game did.
        var reimported = ToHome(played);
        Assert.Empty(HomeDiff.Compare(reimported, played, baseline));
    }

    [Fact]
    public void ChangesOnBothSidesAreDiverged()
    {
        var entry = new HomeEntryInfo(1, Pidove, 0, "Pidove", "ARCHIE", 10, 560, false, 0, 0, HomeSource.Dump,
            DateTimeOffset.UtcNow, true, 4, "AA", 5);
        var link = new HomeLink(1, "doc", "Black", "soul", 0, 0, HomeMatchKind.Copied, DateTimeOffset.UtcNow);
        Assert.Equal(HomeLinkState.HomeAhead, HomeTracker.StateOf(link, entry, true, changes: 0, homeChanges: 2));
        Assert.Equal(HomeLinkState.Diverged, HomeTracker.StateOf(link, entry, true, changes: 1, homeChanges: 2));
        Assert.Equal(2, HomeTracker.NeedingAttention([
            new HomeLinkStatus(link, HomeLinkState.HomeAhead, [], DateTimeOffset.UtcNow),
            new HomeLinkStatus(link, HomeLinkState.Diverged, [], DateTimeOffset.UtcNow),
            new HomeLinkStatus(link, HomeLinkState.UpToDate, [], DateTimeOffset.UtcNow)]));
    }

    [Theory]
    [InlineData("Box 001", 0)]
    [InlineData("Caja 012", 11)]
    [InlineData("ボックス 300", 299)]
    [InlineData("Box 301", null)]
    [InlineData("dumps", null)]
    public void DumpFolderNamesGiveTheBox(string folder, int? box) => Assert.Equal(box, HomeTracker.BoxFromFolder(folder));

    [Fact]
    public void AnEmptyHomeSlotIsToldFromOneThatCannotBeRead()
    {
        // An empty slot has no seed; a slot whose record PKForge cannot read still holds a Pokémon.
        Assert.True(HomeEntity.IsEmptySlot(new byte[HomeEntity.SlotSize]));
        var unknown = new byte[HomeEntity.SlotSize];
        unknown[0] = 9; // a record version PKForge does not know
        unknown[2] = 0x5A; // seeded: something is there
        Assert.False(HomeEntity.IsEmptySlot(unknown));
        Assert.Null(HomeEntity.Read(unknown));
    }
}
