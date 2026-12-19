using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>Which games a Pokémon is offered in the Trade menu: none older than its own game, except the games
/// HOME converts between; Legends Z-A's stay in Legends Z-A.</summary>
public sealed class TradeGamesTests
{
    private static string[] Keys(GameVersion origin) => [.. TradeGames.For(origin).Select(g => g.Key)];

    [Fact]
    public void The_menu_is_in_release_order() =>
        Assert.Equal(TradeGames.All.OrderBy(g => g.Released), TradeGames.All);

    [Fact]
    public void An_Ultra_Sun_Pokemon_goes_to_the_Switch_games_after_it_but_not_Lets_Go_or_FireRed() =>
        Assert.Equal(["swsh", "bdsp", "pla", "sv", "za"], Keys(GameVersion.US));

    [Fact]
    public void A_Ruby_Pokemon_can_still_go_to_FireRed() =>
        Assert.Equal(["frlg", "swsh", "bdsp", "pla", "sv", "za"], Keys(GameVersion.R));

    [Fact]
    public void An_Emerald_Pokemon_can_go_to_FireRed_as_Gen_3s_games_trade_with_each_other() =>
        Assert.Equal(["frlg", "swsh", "bdsp", "pla", "sv", "za"], Keys(GameVersion.E));

    [Fact]
    public void A_Colosseum_or_XD_Pokemon_can_go_to_FireRed() =>
        Assert.Contains("frlg", Keys(GameVersion.CXD));

    [Fact]
    public void A_Lets_Go_Pokemon_goes_to_Lets_Go_and_on() =>
        Assert.Equal(["lgpe", "swsh", "bdsp", "pla", "sv", "za"], Keys(GameVersion.GP));

    [Fact]
    public void A_GO_Pokemon_can_go_to_Lets_Go() => Assert.Contains("lgpe", Keys(GameVersion.GO));

    [Theory]
    [InlineData(GameVersion.SL)]
    [InlineData(GameVersion.PLA)]
    [InlineData(GameVersion.BD)]
    [InlineData(GameVersion.SW)]
    public void The_games_HOME_links_take_each_others_Pokemon(GameVersion origin) =>
        Assert.Equal(["swsh", "bdsp", "pla", "sv", "za"], Keys(origin));

    [Fact]
    public void A_Legends_ZA_Pokemon_stays_in_Legends_ZA() => Assert.Equal(["za"], Keys(GameVersion.ZA));

    [Theory]
    [InlineData("Gen9", "sv")]
    [InlineData("Gen8", "swsh")]
    [InlineData("Gen8b", "bdsp")]
    [InlineData("Gen8a", "pla")]
    [InlineData("Gen7b", "lgpe")]
    [InlineData("Gen9a", "za")]
    public void A_saves_records_say_which_game_it_trades_as(string context, string key) =>
        Assert.Equal(key, TradeGames.ForSave(context, [])?.Game.Key);

    [Fact]
    public void A_LeafGreen_save_trades_as_LeafGreen()
    {
        var names = new[] { PKHeX.Core.GameInfo.GetVersionName(GameVersion.LG) };
        Assert.Equal((TradeGames.FireRedLeafGreen, true), TradeGames.ForSave("Gen3", names));
        Assert.Equal((TradeGames.FireRedLeafGreen, false), TradeGames.ForSave("Gen3", [PKHeX.Core.GameInfo.GetVersionName(GameVersion.FR)]));
    }

    [Theory]
    [InlineData(GameVersion.R)]
    [InlineData(GameVersion.S)]
    [InlineData(GameVersion.E)]
    [InlineData(GameVersion.COLO)]
    [InlineData(GameVersion.XD)]
    public void Gen_3s_other_saves_trade_with_FireRed_LeafGreen_and_ask_which(GameVersion version) =>
        Assert.Equal((TradeGames.FireRedLeafGreen, (bool?)null),
            TradeGames.ForSave("Gen3", [PKHeX.Core.GameInfo.GetVersionName(version)]));

    [Fact]
    public void ROM_hacks_and_older_generations_dont_trade() =>
        Assert.Multiple(
            () => Assert.Null(TradeGames.ForSave("Gen3", ["Pokémon Unbound"])),
            () => Assert.Null(TradeGames.ForSave("Gen7", ["Sun", "Moon"])));
}

public sealed class Gen3TradeImportTests
{
    [Fact]
    public void A_Colosseum_Pokemon_goes_into_FireRed()
    {
        var colo = new CK3 { Species = (ushort)Species.Espeon, CurrentLevel = 25, OriginalTrainerName = "WES", TID16 = 12345, PID = 0x12345678, Version = GameVersion.COLO };
        colo.RefreshChecksum();
        using var fireRed = new SaveEngine().OpenBlankSession(GameVersion.FR);
        Assert.True(BankTransfers.TryImport(fireRed, 0, 0, colo.Data.ToArray(), out var refusal, "CK3"), refusal);
        Assert.Equal((int)Species.Espeon, fireRed.Snapshot.Slots.First(s => s.Box == 0 && s.Slot == 0).Species);
        Assert.Equal("PK3", fireRed.ExportSlot(0, 0).Format);
    }

    private static byte[] Pk3(Species species, uint pid)
    {
        var pk = new PK3 { Species = (ushort)species, CurrentLevel = 20, OriginalTrainerName = "RED", TID16 = 1, PID = pid, Version = GameVersion.FR };
        pk.RefreshChecksum();
        return pk.Data.ToArray();
    }

    [Fact]
    public void A_trades_arrival_replaces_the_traded_party_Pokemon_in_place()
    {
        using var fireRed = new SaveEngine().OpenBlankSession(GameVersion.FR);
        Species[] party = [Species.Bulbasaur, Species.Charmander, Species.Squirtle, Species.Pidgey, Species.Rattata, Species.Caterpie];
        for (var i = 0; i < party.Length; i++)
            Assert.True(BankTransfers.TryImport(fireRed, -1, i, Pk3(party[i], 0x1000u + (uint)i), out var refusal, "PK3"), refusal);

        Assert.True(BankTransfers.TryReplace(fireRed, -1, 2, Pk3(Species.Pikachu, 0x2000), out var why, "PK3"), why);

        var slots = fireRed.Snapshot.Slots.Where(s => s.Box == -1).OrderBy(s => s.Slot).Select(s => s.Species).ToList();
        Assert.Equal([(int)Species.Bulbasaur, (int)Species.Charmander, (int)Species.Pikachu, (int)Species.Pidgey, (int)Species.Rattata, (int)Species.Caterpie],
            slots.Where(s => s is > 0).Select(s => (int)s!).ToList());
    }
}
