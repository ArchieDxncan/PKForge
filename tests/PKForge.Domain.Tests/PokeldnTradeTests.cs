using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>pokeldn's Sword/Shield LAN launchers: the arguments its catalog uses, its received-file names,
/// and the log lines the waiting screen reads.</summary>
public sealed class PokeldnTradeTests
{
    [Fact]
    public void The_host_runs_swsh_host_in_LAN_mode_with_every_offer_queued_in_order()
    {
        var args = PokeldnTrade.Arguments(PokeldnRole.Host, ["a.pk8", "b.pk8"], "got.pk8", "shown");

        Assert.Equal(["--run", "bin/swsh_host.py", "--lan"], args.Take(3));
        Assert.Equal("got.pk8", After(args, "--received"));
        Assert.Equal("900", After(args, "--seconds"));
        Assert.Equal("shown", After(args, "--save-shown"));
        Assert.Equal(["--offer-file", "a.pk8", "--offer-file", "b.pk8"], args.TakeLast(4));
        Assert.DoesNotContain("--fresh-pid", args);
    }

    [Fact]
    public void The_joiner_browses_every_local_network_and_saves_what_it_is_offered()
    {
        var args = PokeldnTrade.Arguments(PokeldnRole.Join, ["a.pk8"], "got.pk8", "shown");

        Assert.Equal(["--run", "bin/swsh_connect.py", "--lan", "auto"], args.Take(4));
        Assert.Equal("trade", After(args, "--preset"));
        Assert.Equal("got.pk8", After(args, "--save-offered"));
        Assert.Equal("900", After(args, "--hold"));
        Assert.Equal("shown", After(args, "--save-shown"));
        Assert.Equal("a.pk8", After(args, "--offer-file"));
    }

    [Fact]
    public void Over_local_wireless_the_host_drops_LAN_mode_and_passes_the_keys()
    {
        var args = PokeldnTrade.Arguments(PokeldnRole.Host, ["a.pk8"], "got.pk8", "shown", PokeldnLink.Wireless, "C:\\keys\\prod.keys");

        Assert.Equal(["--run", "bin/swsh_host.py", "--player-name"], args.Take(3));
        Assert.DoesNotContain("--lan", args);
        Assert.Equal("C:\\keys\\prod.keys", After(args, "--keys"));
        Assert.Equal("6", After(args, "--channel"));
        Assert.Equal("a.pk8", After(args, "--offer-file"));
    }

    [Fact]
    public void Over_local_wireless_the_joiner_scans_the_air_not_the_network()
    {
        var args = PokeldnTrade.Arguments(PokeldnRole.Join, ["a.pk8"], "got.pk8", "shown", PokeldnLink.Wireless, "prod.keys");

        Assert.DoesNotContain("--lan", args);
        Assert.DoesNotContain("--scans", args);
        Assert.DoesNotContain("--channel", args);
        Assert.Equal("trade", After(args, "--preset"));
        Assert.Equal("prod.keys", After(args, "--keys"));
    }

    [Fact]
    public void Local_wireless_without_keys_is_refused() =>
        Assert.Throws<ArgumentException>(() => PokeldnTrade.Arguments(PokeldnRole.Join, ["a.pk8"], "got.pk8", "shown", PokeldnLink.Wireless));

    [Theory]
    [InlineData(PokeldnLink.Lan)]
    [InlineData(PokeldnLink.Wireless)]
    public void Every_way_has_four_steps(PokeldnLink link)
    {
        Assert.Equal(4, PokeldnTrade.Steps(PokeldnRole.Host, link).Count);
        Assert.Equal(4, PokeldnTrade.Steps(PokeldnRole.Join, link).Count);
    }

    [Fact]
    public void Nothing_to_offer_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PokeldnTrade.Arguments(PokeldnRole.Host, [], "got.pk8", "shown"));

    [Fact]
    public void Later_trades_write_beside_the_first_with_their_number()
    {
        var first = Path.Combine("out", "swsh-1.pk8");
        Assert.Equal(first, PokeldnTrade.ReceivedPath(first, 1));
        Assert.Equal(Path.Combine("out", "swsh-1-2.pk8"), PokeldnTrade.ReceivedPath(first, 2));
        Assert.Equal(Path.Combine("out", "swsh-1-6.pk8"), PokeldnTrade.ReceivedPath(first, 6));
    }

    [Theory]
    [InlineData("[sw] up at 192.168.1.20; waiting for a console", PokeldnStage.Waiting, null)]
    [InlineData("[sw] 192.168.1.31 seated at LDN node 1 ('MiniDuncan')", PokeldnStage.Connected, null)]
    [InlineData("[sw] 192.168.1.31: trade 2 starts", PokeldnStage.Trading, 2)]
    [InlineData("[sw] trade 1 complete; 1 queued", PokeldnStage.Traded, 1)]
    [InlineData("[sw] trade 12 complete", PokeldnStage.Traded, 12)]
    [InlineData("[sw] the network did not come up: no address", PokeldnStage.Failed, null)]
    [InlineData("[sw] no console browsed on any of this computer's networks", PokeldnStage.Failed, null)]
    [InlineData("[cx] lan: browsing every local /24 for scene 60001", PokeldnStage.Waiting, null)]
    [InlineData("[cx] lan: session 0x1234abcd host 192.168.1.31:49152", PokeldnStage.Connected, null)]
    [InlineData("[cx] no LAN session answered at auto - is the console in LAN mode (Options, ...)", PokeldnStage.Failed, null)]
    [InlineData("[rx]     saved to C:\\x\\swsh-1.pk8", PokeldnStage.Traded, null)]
    [InlineData("[tx] *** THE LADDER STALLED FOR 15.0 s - ABORTING SO THE CONSOLE SEES A DROPPED LINK, NOT A FAILED TRADE *** last step at t=41.20, 6 distinct steps", PokeldnStage.Dropped, null)]
    [InlineData("[sw] advertising comm id 0x0100abf008968000 scene 1 on channel 6", PokeldnStage.Waiting, null)]
    [InlineData("[cx] saw comm_id=0x0100abf008968000 ch=6 scene=1", PokeldnStage.Waiting, null)]
    [InlineData("[cx] target ssid=00112233 ch=6 scene=1 app_version=7", PokeldnStage.Connected, null)]
    [InlineData("[cx] *** ASSOCIATED *** us=169.254.1.2 (001122334455)", PokeldnStage.Connected, null)]
    [InlineData("[cx] no matching search on the air - is the console on Y-Comm -> Link Trade?", PokeldnStage.Failed, null)]
    [InlineData("[cx] the session is FULL, no seat to take", PokeldnStage.Failed, null)]
    public void Log_lines_become_a_stage(string line, PokeldnStage stage, int? trade)
    {
        var status = PokeldnTrade.Read(line);
        Assert.NotNull(status);
        Assert.Equal(stage, status.Stage);
        Assert.Equal(trade, status.Trade);
        Assert.False(string.IsNullOrWhiteSpace(status.Text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[sw] <- 192.168.1.31 mesh 0102")]
    [InlineData("[sw] 192.168.1.31: trade 1 offers a.pk8")]
    [InlineData("[rx] *** THE LADDER IS FINISHED - phase 9 ***")]
    public void Other_lines_say_nothing(string line) => Assert.Null(PokeldnTrade.Read(line));

    [Fact]
    public void Both_roles_have_console_steps_that_start_with_LAN_mode()
    {
        foreach (var role in new[] { PokeldnRole.Host, PokeldnRole.Join })
            Assert.Contains("LAN mode", PokeldnTrade.Steps(role)[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[sw] 192.168.1.31 seated at LDN node 1 ('MiniDuncan')", "MiniDuncan")]
    [InlineData("[sw] 192.168.1.31 seated at LDN node 1 (\"O'Neil\")", "O'Neil")]
    [InlineData("[sw] 192.168.1.31 seated at LDN node 1", null)]
    public void The_host_names_the_Switch_trainer_that_joined(string line, string? trainer) =>
        Assert.Equal(trainer, PokeldnTrade.Read(line)?.Trainer);

    [Fact]
    public void A_Pokemon_the_Switch_puts_up_comes_with_its_file()
    {
        var status = PokeldnTrade.Read("[pokemon] saved the Pokemon the console showed, C:\\t\\shown\\swsh-0a1b2c3d.pk8");
        Assert.NotNull(status);
        Assert.Equal(PokeldnStage.Shown, status.Stage);
        Assert.Equal("C:\\t\\shown\\swsh-0a1b2c3d.pk8", status.Path);
    }

    private static string After(IReadOnlyList<string> args, string flag) => args[args.ToList().IndexOf(flag) + 1];
}

/// <summary>A trade PKForge plays itself, through pokeldn's online mode.</summary>
public sealed class PokeldnOnlineHostTests
{
    [Fact]
    public void It_reads_the_console_trainer_line()
    {
        var status = PokeldnTrade.Read("[trainer] {\"game\": \"sv\", \"ot\": \"Archie\", \"sid\": 1, \"source\": \"session\", \"tid\": 2}");
        Assert.NotNull(status);
        Assert.Equal(PokeldnStage.Connected, status.Stage);
        Assert.Equal("Archie", status.Trainer);
        Assert.Null(PokeldnTrade.Read("[trainer] not json"));
    }

    [Theory]
    [InlineData("[sw] the console left after the trade; closing")]
    [InlineData("[pla] the console left after the trade; closing")]
    [InlineData("[pla] -> 192.168.0.2: session leave response (type 4); the console is leaving")]
    [InlineData("[sv] 192.168.0.2: left the lobby")]
    public void It_reads_the_Switch_leaving(string line)
    {
        var status = PokeldnTrade.Read(line);
        Assert.NotNull(status);
        Assert.Equal(PokeldnStage.Waiting, status.Stage);
        Assert.Equal(PokeldnTrade.SwitchLeft, status.Text);
    }

    [Fact]
    public void Over_LAN_it_hosts_online_in_its_own_room_with_the_link_code()
    {
        var args = PokeldnTrade.OnlineHost(PokeldnLink.Lan, "1234 5678", "room", "got.pk8");
        Assert.Equal(["--run", "bin/swsh_host.py", "--lan"], args.Take(3));
        Assert.Contains("--online", args);
        Assert.Equal("room", args[args.ToList().IndexOf("--online-code") + 1]);
        Assert.Equal("12345678", args[args.ToList().IndexOf("--code") + 1]);
        Assert.DoesNotContain("--offer-file", args);
        Assert.DoesNotContain("--keys", args);
        Assert.DoesNotContain("--channel", args);
    }

    [Fact]
    public void Without_a_code_none_is_passed_and_wireless_takes_the_keys()
    {
        var args = PokeldnTrade.OnlineHost(PokeldnLink.Wireless, "", "room", "got.pk8", "prod.keys");
        Assert.DoesNotContain("--code", args);
        Assert.DoesNotContain("--lan", args);
        Assert.Equal("prod.keys", args[args.ToList().IndexOf("--keys") + 1]);
        Assert.Equal("6", args[args.ToList().IndexOf("--channel") + 1]);
        Assert.Throws<ArgumentException>(() => PokeldnTrade.OnlineHost(PokeldnLink.Wireless, "", "room", "got.pk8"));
    }

    [Theory]
    [InlineData("12345678", "12345678")]
    [InlineData("1234-5678", "12345678")]
    [InlineData("", "")]
    [InlineData("1234", null)]
    [InlineData("1234567a", null)]
    public void A_link_code_is_eight_digits_or_none(string typed, string? code) => Assert.Equal(code, PokeldnTrade.LinkCode(typed));

    [Theory]
    [InlineData("[bh] t=   4.20 *** CONSOLE ASSOCIATED *** ip=169.254.1.2 mac=aabbccddeeff", PokeldnStage.Connected)]
    [InlineData("[bh] t=  60.00 the console left its seat", PokeldnStage.Waiting)]
    [InlineData("[pla] -> 169.254.1.2: session join response (type 2, status 1, station 1)", PokeldnStage.Connected)]
    [InlineData("[sv] -> 169.254.1.2: session join response (type 2)", PokeldnStage.Connected)]
    [InlineData("[sv] 169.254.1.2: left the lobby; seat 1 is free", PokeldnStage.Waiting)]
    [InlineData("[za-host] a console is seated at 169.254.1.2", PokeldnStage.Connected)]
    [InlineData("[za-host] the console at 169.254.1.2 left; 2 offer(s), 4 step(s)", PokeldnStage.Waiting)]
    public void The_other_games_hosts_say_when_the_Switch_joins_and_leaves(string line, PokeldnStage stage) =>
        Assert.Equal(stage, PokeldnTrade.Read(line)?.Stage);

    [Theory]
    [InlineData("[pla] -> 169.254.1.2: session join-request-ack (type 1)")]
    [InlineData("[sv] 169.254.1.2: join request did not parse")]
    [InlineData("[online] connected to PKForge")]
    public void Lines_before_the_Switch_is_in_say_nothing(string line) => Assert.Null(PokeldnTrade.Read(line));

    [Theory]
    [InlineData("[sw] 192.168.1.5 seated at LDN node 1 (b'Archie')", "Archie")]
    [InlineData("[sw] 192.168.1.5 seated at LDN node 1 (b'Archie\\x00\\x00')", "Archie")]
    [InlineData("[sw] 192.168.1.5 seated at LDN node 1 (b'Jos\\xc3\\xa9')", "José")]
    [InlineData("[sw] 192.168.1.5 seated at LDN node 1 ('Archie')", "Archie")]
    public void The_Switchs_name_is_read_from_pythons_bytes(string line, string name) =>
        Assert.Equal(name, PokeldnTrade.Read(line)?.Trainer);

    [Fact]
    public void It_reads_pokeldns_event_lines()
    {
        Assert.Equal(PokeldnStage.Connected, PokeldnTrade.Read("[event] {\"event\": \"joined\", \"game\": \"sv\", \"ip\": \"169.254.6.2\"}")?.Stage);
        var left = PokeldnTrade.Read("[event] {\"event\": \"left\", \"game\": \"pla\"}");
        Assert.Equal((PokeldnStage.Waiting, PokeldnTrade.SwitchLeft), (left?.Stage, left?.Text));
        var done = PokeldnTrade.Read("[event] {\"event\": \"done\", \"kind\": \"trade\", \"count\": 2}");
        Assert.Equal((PokeldnStage.Traded, (int?)2), (done?.Stage, done?.Trade));
        Assert.Null(PokeldnTrade.Read("[event] {\"event\": \"confirm\", \"game\": \"sv\", \"round\": 1}"));
        Assert.Null(PokeldnTrade.Read("[event] {\"event\": \"done\", \"kind\": \"raid\", \"count\": 1}"));
        Assert.Null(PokeldnTrade.Read("[event] not json"));
    }
}
