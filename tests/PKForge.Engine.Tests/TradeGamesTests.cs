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
    public void An_Emerald_Pokemon_leaves_out_FireRed_which_came_out_before_it() =>
        Assert.DoesNotContain("frlg", Keys(GameVersion.E));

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

    [Fact]
    public void Gen_3s_other_games_and_older_generations_dont_trade() =>
        Assert.Multiple(
            () => Assert.Null(TradeGames.ForSave("Gen3", ["Emerald"])),
            () => Assert.Null(TradeGames.ForSave("Gen7", ["Sun", "Moon"])));
}
