using PKForge.Engine.Home;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>The Transfer Bank's choice of game for an updated copy, and the copy it builds.</summary>
public sealed class TransferBankTests
{
    private static PKM Made(GameVersion game, Species species)
    {
        var save = BlankSaveFile.Get(game, "ARCHIE", LanguageID.English);
        var blank = save.BlankPKM;
        blank.Species = (ushort)species;
        return EncounterMovesetGenerator.GenerateEncounters(blank, save, ReadOnlyMemory<ushort>.Empty, game).First().ConvertToPKM(save);
    }

    private static HomeEntity InHome(PKM pk)
    {
        if (pk is IHomeTrack track) track.Tracker = 0x0102030405060708; // Let's Go's format has none
        var pkh = PKH.ConvertFromPKM(pk);
        pkh.Tracker = 0x0102030405060708;
        pkh.EncryptionSeed = 0x1122334455667788;
        var bytes = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(bytes);
        return HomeEntity.Read(bytes)!;
    }

    private static byte[] Bytes(PKM pk)
    {
        var bytes = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(bytes);
        return bytes;
    }

    [Fact]
    public void A_Pokemon_played_in_Scarlet_goes_back_through_Scarlet_with_what_it_did()
    {
        var sent = Made(GameVersion.SL, Species.Pikachu);
        sent.CurrentLevel = 20;
        var home = InHome(sent);
        var played = sent.Clone();
        played.CurrentLevel = 35;
        played.SetMoves([(ushort)Move.Thunderbolt, (ushort)Move.TeraBlast, 0, 0]);

        var item = TransferBankBuilder.Build(home, Bytes(played), "PK9", out var refusal);

        Assert.True(item is not null, refusal);
        Assert.Equal("PK9", item!.Copy.Format);
        Assert.Equal("Scarlet/Violet", item.GameName);
        var copy = EntityBytes.Parse(item.Copy.Data, item.Copy.Format)!;
        Assert.Equal(35, copy.CurrentLevel);
        Assert.Contains((ushort)Move.TeraBlast, copy.Moves);
        Assert.Equal(home.Tracker, ((IHomeTrack)copy).Tracker);
        Assert.Equal(sent.EncryptionConstant, copy.EncryptionConstant);
    }

    [Fact]
    public void A_Pokemon_not_from_Z_A_is_never_given_Z_A_or_Let_s_Go()
    {
        var home = InHome(Made(GameVersion.SL, Species.Pikachu));

        var allowed = TransferFormat.Allowed(home);

        Assert.DoesNotContain(typeof(PA9), allowed);
        Assert.DoesNotContain(typeof(PB7), allowed);
        Assert.Contains(typeof(PK9), allowed);
    }

    [Fact]
    public void A_Z_A_Pokemon_can_only_go_back_through_Z_A()
    {
        var za = Made(GameVersion.ZA, Species.Pikachu);
        var home = InHome(za);

        Assert.Equal([typeof(PA9)], TransferFormat.Allowed(home));
        Assert.Equal(typeof(PA9), TransferFormat.Best(home, za, out _));
    }

    [Fact]
    public void Let_s_Go_is_offered_only_for_a_Pokemon_HOME_holds_as_Let_s_Go()
    {
        var letsGo = Made(GameVersion.GP, Species.Pikachu);
        var home = InHome(letsGo);

        Assert.Contains(typeof(PB7), TransferFormat.Allowed(home));
        // Asking for every game's copy left HOME's record as it was: still a Let's Go one.
        Assert.Equal(typeof(PB7), home.ToGameFormat()!.GetType());
        Assert.False(home.Holds(HomeGameDataFormat.PK8));
        Assert.Equal(typeof(PB7), TransferFormat.Best(home, letsGo, out _));
    }

    [Fact]
    public void A_Pokemon_played_in_an_older_game_goes_back_through_a_game_HOME_holds_it_for()
    {
        // Sword's Pikachu, with a copy played in an older game (a Gen 7 one: no Switch format).
        var sword = Made(GameVersion.SW, Species.Pikachu);
        var home = InHome(sword);
        var older = (PK7)EntityConverter.ConvertToType(Made(GameVersion.US, Species.Pikachu), typeof(PK7), out _)!;

        Assert.Equal(typeof(PK8), TransferFormat.Best(home, older, out _));
    }

    [Fact]
    public void A_game_without_the_species_is_never_chosen()
    {
        // Pidove's line is not in Scarlet/Violet.
        var home = InHome(Made(GameVersion.SW, Species.Pidove));

        Assert.DoesNotContain(typeof(PK9), TransferFormat.Allowed(home));
    }

    [Fact]
    public void Discarding_puts_HOME_s_copy_back_whole_and_only_into_a_Switch_game()
    {
        var sent = Made(GameVersion.SL, Species.Pikachu);
        sent.CurrentLevel = 20;
        var home = InHome(sent);

        var copy = HomeTracking.RestoredCopy(home, Bytes(sent), "PK9", out var refusal);

        Assert.True(copy is not null, refusal);
        var restored = EntityBytes.Parse(copy!.Data, copy.Format)!;
        Assert.Equal(20, restored.CurrentLevel);
        Assert.Equal(sent.EncryptionConstant, restored.EncryptionConstant);
    }

    [Fact]
    public void Discarding_in_an_older_game_transfers_HOME_s_Pokemon_back_with_the_game_s_met_data()
    {
        // HOME holds it as a Sword Pikachu at level 20; the copy in an older game (Gen 7) went on to 30.
        var sword = Made(GameVersion.SW, Species.Pikachu);
        sword.CurrentLevel = 20;
        var home = InHome(sword);
        var played = (PK7)EntityConverter.ConvertToType(Made(GameVersion.US, Species.Pikachu), typeof(PK7), out _)!;
        played.CurrentLevel = 30;
        played.MetLocation = 40;
        played.MetLevel = 7;
        played.Ball = (byte)Ball.Great;
        var bytes = new byte[played.SIZE_STORED];
        played.WriteDecryptedDataStored(bytes);

        var copy = HomeTracking.RestoredCopy(home, bytes, "PK7", out var refusal);

        Assert.True(copy is not null, refusal);
        Assert.Equal("PK7", copy!.Format);
        Assert.Equal(bytes.Length, copy.Data.Length);
        var back = EntityBytes.Parse(copy.Data, copy.Format)!;
        Assert.Equal(20, back.CurrentLevel);
        Assert.Equal(40, back.MetLocation);
        Assert.Equal(7, back.MetLevel);
        Assert.Equal((byte)Ball.Great, back.Ball);
        Assert.Equal(played.Version, back.Version);
    }

    [Fact]
    public void A_Scarlet_update_remade_for_Sword_keeps_HOME_s_tracker_and_what_it_did()
    {
        var sent = Made(GameVersion.SL, Species.Pikachu);
        sent.CurrentLevel = 20;
        var home = InHome(sent);
        var played = sent.Clone();
        played.CurrentLevel = 35;
        var item = TransferBankBuilder.Build(home, Bytes(played), "PK9", out var refusal);
        Assert.True(item is not null, refusal);

        var sword = TransferBankBuilder.ForGame(home, item!.Copy, typeof(PK8), "Sword/Shield", out _, out refusal);

        Assert.True(sword is not null, refusal);
        Assert.Equal("PK8", sword!.Format);
        var copy = EntityBytes.Parse(sword.Data, sword.Format)!;
        Assert.Equal(35, copy.CurrentLevel);
        Assert.Equal(home.Tracker, ((IHomeTrack)copy).Tracker);
        Assert.Equal(sent.EncryptionConstant, copy.EncryptionConstant);
        Assert.True(TradeIdentity.Same(sword.Data, sword.Format, item.Copy.Data, item.Copy.Format));
    }

    [Fact]
    public void A_Z_A_update_can_t_be_remade_for_Sword()
    {
        var za = Made(GameVersion.ZA, Species.Pikachu);
        var home = InHome(za);
        var item = TransferBankBuilder.Build(home, Bytes(za), "PA9", out var refusal);
        Assert.True(item is not null, refusal);

        Assert.Null(TransferBankBuilder.ForGame(home, item!.Copy, typeof(PK8), "Sword/Shield", out _, out refusal));
        Assert.Contains("Sword/Shield", refusal);
    }

    [Fact]
    public void Trade_identity_follows_the_HOME_tracker_then_the_Pokemon_s_own_identity()
    {
        var mon = Made(GameVersion.SW, Species.Pikachu);
        var other = mon.Clone();
        ((IHomeTrack)mon).Tracker = 0x11;
        ((IHomeTrack)other).Tracker = 0x11;
        other.CurrentLevel = 50; // played since: still the same Pokémon
        Assert.True(TradeIdentity.Same(Bytes(mon), "PK8", Bytes(other), "PK8"));

        ((IHomeTrack)other).Tracker = 0x22;
        Assert.False(TradeIdentity.Same(Bytes(mon), "PK8", Bytes(other), "PK8"));

        ((IHomeTrack)mon).Tracker = 0;
        ((IHomeTrack)other).Tracker = 0;
        Assert.True(TradeIdentity.Same(Bytes(mon), "PK8", Bytes(other), "PK8"));
        other.PID ^= 1;
        Assert.False(TradeIdentity.Same(Bytes(mon), "PK8", Bytes(other), "PK8"));
    }
}
