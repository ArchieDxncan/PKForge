using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>pokeldn's Sword/Shield LAN launchers: the arguments its catalog uses, its received-file names,
/// and the log lines the waiting screen reads.</summary>
public sealed class PokeldnLanTests
{
    [Fact]
    public void The_host_runs_swsh_host_in_LAN_mode_with_every_offer_queued_in_order()
    {
        var args = PokeldnLan.Arguments(PokeldnRole.Host, ["a.pk8", "b.pk8"], "got.pk8");

        Assert.Equal(["--run", "bin/swsh_host.py", "--lan"], args.Take(3));
        Assert.Equal("got.pk8", After(args, "--received"));
        Assert.Equal("900", After(args, "--seconds"));
        Assert.Equal(["--offer-file", "a.pk8", "--offer-file", "b.pk8"], args.TakeLast(4));
        Assert.DoesNotContain("--fresh-pid", args);
    }

    [Fact]
    public void The_joiner_browses_every_local_network_and_saves_what_it_is_offered()
    {
        var args = PokeldnLan.Arguments(PokeldnRole.Join, ["a.pk8"], "got.pk8");

        Assert.Equal(["--run", "bin/swsh_connect.py", "--lan", "auto"], args.Take(4));
        Assert.Equal("trade", After(args, "--preset"));
        Assert.Equal("got.pk8", After(args, "--save-offered"));
        Assert.Equal("900", After(args, "--hold"));
        Assert.Equal("a.pk8", After(args, "--offer-file"));
    }

    [Fact]
    public void Nothing_to_offer_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PokeldnLan.Arguments(PokeldnRole.Host, [], "got.pk8"));

    [Fact]
    public void Later_trades_write_beside_the_first_with_their_number()
    {
        var first = Path.Combine("out", "swsh-1.pk8");
        Assert.Equal(first, PokeldnLan.ReceivedPath(first, 1));
        Assert.Equal(Path.Combine("out", "swsh-1-2.pk8"), PokeldnLan.ReceivedPath(first, 2));
        Assert.Equal(Path.Combine("out", "swsh-1-6.pk8"), PokeldnLan.ReceivedPath(first, 6));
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
    public void Log_lines_become_a_stage(string line, PokeldnStage stage, int? trade)
    {
        var status = PokeldnLan.Read(line);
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
    public void Other_lines_say_nothing(string line) => Assert.Null(PokeldnLan.Read(line));

    [Fact]
    public void Both_roles_have_console_steps_that_start_with_LAN_mode()
    {
        foreach (var role in new[] { PokeldnRole.Host, PokeldnRole.Join })
            Assert.Contains("LAN mode", PokeldnLan.Steps(role)[0], StringComparison.Ordinal);
    }

    private static string After(IReadOnlyList<string> args, string flag) => args[args.ToList().IndexOf(flag) + 1];
}
