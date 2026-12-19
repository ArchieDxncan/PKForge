using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

public sealed class PokeldnGamesTests
{
    private static string After(IReadOnlyList<string> args, string flag) => args[args.ToList().IndexOf(flag) + 1];

    [Theory]
    [InlineData("frlg", PokeldnRole.Host, "bin/frlg_trade_host.py")]
    [InlineData("frlg", PokeldnRole.Join, "bin/frlg_trade_join.py")]
    [InlineData("lgpe", PokeldnRole.Host, "bin/lgpe_host.py")]
    [InlineData("lgpe", PokeldnRole.Join, "bin/lgpe_join.py")]
    [InlineData("bdsp", PokeldnRole.Host, "bin/bdsp_host.py")]
    [InlineData("bdsp", PokeldnRole.Join, "bin/bdsp_connect.py")]
    [InlineData("pla", PokeldnRole.Host, "bin/pla_host.py")]
    [InlineData("pla", PokeldnRole.Join, "bin/pla_join.py")]
    [InlineData("sv", PokeldnRole.Host, "bin/sv_host.py")]
    [InlineData("sv", PokeldnRole.Join, "bin/sv_join.py")]
    [InlineData("za", PokeldnRole.Host, "bin/za_host.py")]
    [InlineData("za", PokeldnRole.Join, "bin/za_join.py")]
    public void Every_game_runs_its_own_script_with_the_keys_and_the_shown_folder(string game, PokeldnRole role, string script)
    {
        var args = PokeldnGames.Arguments(game, role, ["a", "b"], "rx", "shown", "prod.keys");
        Assert.Equal(["--run", script], args.Take(2));
        Assert.Equal("prod.keys", After(args, "--keys"));
        Assert.Equal("shown", After(args, "--save-shown"));
        Assert.Contains("a", args);
        Assert.Contains("b", args);
        Assert.All(args.Where(a => a.StartsWith("rx", StringComparison.Ordinal)), a => Assert.StartsWith(Path.Combine("rx", game), a));
        Assert.Equal(4, PokeldnGames.Steps(game, role).Count);
    }

    [Theory]
    [InlineData("bdsp", "bin/bdsp_host.py", "--offer")]
    [InlineData("pla", "bin/pla_host.py", "--trade-box-record")]
    [InlineData("sv", "bin/sv_host.py", "--trade-offer")]
    [InlineData("za", "bin/za_host.py", "--trade-offer")]
    public void A_live_trade_hosts_online_in_its_own_room_with_no_offer_of_its_own(string game, string script, string offerFlag)
    {
        var args = PokeldnGames.OnlineHost(game, "rx", "shown", "prod.keys", "12345678", "room42");
        Assert.Equal(["--run", script], args.Take(2));
        Assert.Contains("--online", args);
        Assert.Equal("room42", After(args, "--online-code"));
        Assert.Equal("prod.keys", After(args, "--keys"));
        Assert.DoesNotContain(offerFlag, args);
    }

    [Theory]
    [InlineData("frlg")]
    [InlineData("lgpe")]
    [InlineData("swsh")]
    public void A_live_trade_is_not_played_with_the_other_games(string game) =>
        Assert.Throws<ArgumentException>(() => PokeldnGames.OnlineHost(game, "rx", "shown", "k", "", "room"));

    [Fact]
    public void FireRed_takes_its_party_as_files_at_the_end_and_counts_the_trades()
    {
        var args = PokeldnGames.Arguments("frlg", PokeldnRole.Host, ["a.pk3", "b.pk3"], "rx", "shown", "k", version: "leafgreen");
        Assert.Equal(["a.pk3", "b.pk3"], args.TakeLast(2));
        Assert.Equal("2", After(args, "--trades"));
        Assert.Equal("leafgreen", After(args, "--version"));
        Assert.Equal(Path.Combine("rx", "frlg.pk3"), After(args, "--out"));
    }

    [Fact]
    public void Lets_Go_offers_the_first_then_the_next_and_its_code_is_three_pickers()
    {
        var args = PokeldnGames.Arguments("lgpe", PokeldnRole.Host, ["a", "b"], "rx", "shown", "k", "12345678");
        Assert.Equal("a", After(args, "--offer"));
        Assert.Equal("b", After(args, "--next-offer"));
        Assert.Equal("eevee,bulbasaur,charmander", After(args, "--code"));
        Assert.Equal(["Pikachu", "Pikachu", "Pikachu"], PokeldnGames.LetsGoCode(""));
    }

    [Fact]
    public void Legends_games_always_have_a_code_and_Scarlet_without_one_hosts_the_open_search()
    {
        Assert.Equal("00000000", After(PokeldnGames.Arguments("pla", PokeldnRole.Host, ["a"], "rx", "s", "k"), "--code"));
        Assert.Equal("00000000", After(PokeldnGames.Arguments("za", PokeldnRole.Join, ["a"], "rx", "s", "k"), "--code"));
        var open = PokeldnGames.Arguments("sv", PokeldnRole.Host, ["a"], "rx", "s", "k");
        Assert.DoesNotContain("--code", open);
        Assert.Contains("--game-data", open);
        Assert.Equal("12345678", After(PokeldnGames.Arguments("sv", PokeldnRole.Host, ["a"], "rx", "s", "k", "12345678"), "--code"));
        Assert.Equal("12345678", After(PokeldnGames.Arguments("bdsp", PokeldnRole.Host, ["a"], "rx", "s", "k", "12345678"), "--password"));
    }

    [Fact]
    public void Sword_Shield_and_unknown_games_are_not_traded_here()
    {
        Assert.Throws<ArgumentException>(() => PokeldnGames.Arguments("swsh", PokeldnRole.Host, ["a"], "rx", "s", "k"));
        Assert.Throws<ArgumentException>(() => PokeldnGames.Arguments("pla", PokeldnRole.Host, ["a"], "rx", "s", ""));
    }

    [Fact]
    public void A_live_trade_can_keep_a_capture()
    {
        var args = PokeldnGames.OnlineHost("sv", "got", "shown", "prod.keys", "12345678", "room", "capture.jsonl");
        var at = args.ToList().IndexOf("--capture");
        Assert.True(at > 0);
        Assert.Equal("capture.jsonl", args[at + 1]);
        Assert.DoesNotContain("--capture", PokeldnGames.OnlineHost("sv", "got", "shown", "prod.keys", "12345678", "room"));
    }

    [Fact]
    public void A_live_trade_from_a_save_trades_as_its_trainer()
    {
        static string Name(IReadOnlyList<string> args) => args[args.ToList().IndexOf("--trainer-name") + 1];
        Assert.Equal("Archie", Name(PokeldnGames.OnlineHost("sv", "got", "shown", "prod.keys", "12345678", "room", trainer: "Archie")));
        Assert.Equal(PokeldnTrade.PlayerName, Name(PokeldnGames.OnlineHost("sv", "got", "shown", "prod.keys", "12345678", "room")));
        Assert.Equal(PokeldnTrade.PlayerName, Name(PokeldnGames.OnlineHost("za", "got", "shown", "prod.keys", "12345678", "room", trainer: " ")));
        Assert.Equal("Archie", Name(PokeldnTrade.OnlineHost(PokeldnLink.Lan, "", "room", "got.pk8", trainer: "Archie")));
    }
}
