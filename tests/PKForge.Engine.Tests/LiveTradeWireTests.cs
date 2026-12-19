using PKForge.Engine;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>A live trade's records: what PKForge sends is encrypted as each game's console sends it, and what the
/// console sends reads back as the same Pokémon.</summary>
public sealed class LiveTradeWireTests
{
    private static PKM Pikachu(TradeGame game)
    {
        PKM pk = game.Key switch
        {
            "swsh" => new PK8(),
            "bdsp" => new PB8(),
            "pla" => new PA8(),
            "sv" => new PK9(),
            _ => new PA9(),
        };
        pk.Species = (ushort)Species.Pikachu;
        pk.EncryptionConstant = 0x12345678;
        pk.PID = 0x9ABCDEF0;
        pk.Nickname = "Sparky";
        pk.CurrentLevel = 25;
        pk.ResetPartyStats();
        pk.RefreshChecksum();
        return pk;
    }

    private static byte[] Plain(PKM pk)
    {
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);
        return data;
    }

    public static TheoryData<string> Games => [.. LiveTradeWire.Games.Select(g => g.Key)];

    private static TradeGame Game(string key) => LiveTradeWire.Games.Single(g => g.Key == key);

    [Theory]
    [MemberData(nameof(Games))]
    public void A_box_Pokemon_goes_over_with_its_stats_worked_out(string key)
    {
        var game = Game(key);
        var pk = Pikachu(game);
        var stored = new byte[pk.SIZE_STORED];
        pk.WriteDecryptedDataStored(stored);
        var back = LiveTradeWire.FromWire(game, LiveTradeWire.ToWire(game, stored));
        Assert.NotNull(back);
        var arrived = EntityFormat.GetFromBytes(back)!;
        if (game == TradeGames.BrilliantDiamond) return; // BD/SP's console takes the stored record
        Assert.Equal(pk.Stat_HPMax, arrived.Stat_HPMax);
        Assert.Equal(pk.Stat_HPMax, arrived.Stat_HPCurrent);
        Assert.Equal(25, arrived.Stat_Level);
    }

    [Theory]
    [MemberData(nameof(Games))]
    public void What_goes_over_is_encrypted_and_reads_back_as_the_same_Pokemon(string key)
    {
        var game = Game(key);
        var pk = Pikachu(game);
        var plain = Plain(pk);
        var wire = LiveTradeWire.ToWire(game, plain);

        Assert.NotEqual(plain, wire.Take(plain.Length));
        var back = LiveTradeWire.FromWire(game, wire);
        Assert.NotNull(back);
        var read = EntityFormat.GetFromBytes(back!)!;
        Assert.Equal((ushort)Species.Pikachu, read.Species);
        Assert.Equal("Sparky", read.Nickname);
        Assert.True(read.ChecksumValid);
    }

    [Theory]
    [InlineData("swsh", 0x158)]
    [InlineData("bdsp", 0x148)]
    [InlineData("pla", 0x178)]
    [InlineData("sv", 4 + 0x158)]
    [InlineData("za", 9 + 0x158 + 1)]
    public void Each_game_gets_its_consoles_own_size(string key, int size) =>
        Assert.Equal(size, LiveTradeWire.ToWire(Game(key), Plain(Pikachu(Game(key)))).Length);

    [Fact]
    public void Scarlet_and_Z_A_carry_their_framing()
    {
        var sv = LiveTradeWire.ToWire(TradeGames.ScarletViolet, Plain(Pikachu(TradeGames.ScarletViolet)));
        Assert.Equal(new byte[] { 0xBC, 0x81, 0x58, 0x01 }, sv[..4]);
        var za = LiveTradeWire.ToWire(TradeGames.LegendsZA, Plain(Pikachu(TradeGames.LegendsZA)));
        Assert.Equal(new byte[] { 0x01, 0x01, 0xB9, 0x03, 0x00, 0xBC, 0x81, 0x58, 0x01 }, za[..9]);
        Assert.Equal(0, za[^1]);
    }

    [Fact]
    public void Something_that_is_not_a_record_reads_as_nothing()
    {
        Assert.Null(LiveTradeWire.FromWire(TradeGames.ScarletViolet, new byte[348]));
        Assert.Null(LiveTradeWire.FromWire(TradeGames.SwordShield, new byte[10]));
    }

    [Theory]
    [MemberData(nameof(Games))]
    public void The_holder_is_the_original_trainer_until_traded_then_the_handler(string key)
    {
        var pk = Pikachu(Game(key));
        pk.OriginalTrainerName = "Archie";
        pk.HandlingTrainerName = "Leon";
        pk.CurrentHandler = 0;
        Assert.Equal("Archie", LiveTradeWire.Holder(Game(key), Plain(pk)));
        pk.CurrentHandler = 1;
        Assert.Equal("Leon", LiveTradeWire.Holder(Game(key), Plain(pk)));
    }
}
