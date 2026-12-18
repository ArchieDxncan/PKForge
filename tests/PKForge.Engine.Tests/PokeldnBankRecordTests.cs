using PKForge.Engine;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

public class PokeldnBankRecordTests
{
    private static PK8 Pikachu()
    {
        var pk = new PK8 { Species = (ushort)Species.Pikachu, CurrentLevel = 25, Nature = Nature.Timid, Ball = (byte)Ball.Poke, Ability = (int)PKHeX.Core.Ability.Static, PID = 0x12345678 };
        pk.Nickname = "Sparky";
        pk.IsNicknamed = true;
        pk.RefreshChecksum();
        return pk;
    }

    [Fact]
    public void The_json_holds_what_pokeldns_bank_page_reads()
    {
        var data = Pikachu().Data.ToArray();
        var meta = PokeldnBankRecord.Meta(data, "PK8", legal: true, "PKForge", DateTimeOffset.FromUnixTimeSeconds(1_700_000_000))!;
        Assert.Equal("swsh", (string)meta["game"]!);
        Assert.Equal("Pikachu", (string)meta["species"]!);
        Assert.Equal(25, (int)meta["species_id"]!);
        Assert.True((bool)meta["legal"]!);
        Assert.Equal(1_700_000_000d, (double)meta["created"]!);
        Assert.Equal(PokeldnBankRecord.Digest(data), (string)meta["sha256"]!);
        Assert.True(ulong.Parse((string)meta["tracker"]!, System.Globalization.CultureInfo.InvariantCulture) is > 0 and < 1UL << 63);
        Assert.Equal("Pikachu · level 25 · 'Sparky' · Timid · Static · Poké Ball", (string)meta["summary"]!);
    }

    [Theory]
    [InlineData("PK8", true)]
    [InlineData("PK3", true)]
    [InlineData("PA9", true)]
    [InlineData("PK7", false)]
    [InlineData("PKH", false)]
    public void Only_the_seven_games_formats_are_kept_as_they_are(string format, bool kept) =>
        Assert.Equal(kept, PokeldnBankRecord.Keeps(format));

    [Fact]
    public void A_file_is_named_after_its_species_then_the_time()
    {
        var name = PokeldnBankRecord.FileName("Mr. Mime", "PK8", new DateTime(2026, 12, 18, 9, 5, 7));
        Assert.Matches(@"^MrMime-20261218-090507-[0-9a-f]{8}\.pk8$", name);
    }
}
