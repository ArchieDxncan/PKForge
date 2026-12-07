using PKForge.Domain;
using PKForge.Infrastructure;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>The HOME record a Bank entry keeps beside it, and when it lets it go.</summary>
public sealed class BankHomeRecordTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pkforge-tests", Guid.NewGuid().ToString("N"));
    private static readonly BankEntryInfo Info = new(144, 0, false, "Articuno", 50, 7, "HOME", "PK8");

    [Fact]
    public void An_entry_keeps_its_HOME_record()
    {
        var bank = new FileBankService(_root);
        var entry = bank.Add([1, 2, 3], Info);
        Assert.Null(bank.HomeRecord(entry.Id));

        bank.KeepHomeRecord(entry.Id, [9, 8, 7]);

        Assert.Equal([9, 8, 7], bank.HomeRecord(entry.Id));
        Assert.Equal([9, 8, 7], new FileBankService(_root).HomeRecord(entry.Id)); // kept on disk
    }

    [Fact]
    public void An_edit_lets_the_record_go_but_writing_the_same_bytes_does_not()
    {
        var bank = new FileBankService(_root);
        var entry = bank.Add([1, 2, 3], Info);
        bank.KeepHomeRecord(entry.Id, [9, 8, 7]);

        bank.Replace(entry.Id, [1, 2, 3], Info);
        Assert.NotNull(bank.HomeRecord(entry.Id));

        bank.Replace(entry.Id, [1, 2, 4], Info);
        Assert.Null(bank.HomeRecord(entry.Id));
    }

    [Fact]
    public void A_release_lets_the_record_go()
    {
        var bank = new FileBankService(_root);
        var one = bank.Add([1], Info);
        var two = bank.Add([2], Info);
        bank.KeepHomeRecord(one.Id, [9]);
        bank.KeepHomeRecord(two.Id, [8]);

        bank.Remove(one.Id);
        bank.RemoveMany([two.Id]);

        Assert.Null(bank.HomeRecord(one.Id));
        Assert.Null(bank.HomeRecord(two.Id));
        Assert.Empty(Directory.GetFiles(_root, "*.home"));
    }

    [Fact]
    public void Only_a_Switch_game_label_names_a_format()
    {
        Assert.Equal("PB7", ShelfFilter.SwitchFormatOf(7, "Pokémon Let's Go, Eevee!"));
        Assert.Null(ShelfFilter.SwitchFormatOf(7, "Pokémon Ultra Sun"));
        Assert.Equal("PK8", ShelfFilter.SwitchFormatOf(8, "Pokémon Shield"));
        Assert.Equal("PB8", ShelfFilter.SwitchFormatOf(8, "Pokémon Brilliant Diamond"));
        Assert.Equal("PA8", ShelfFilter.SwitchFormatOf(8, "Pokémon Legends: Arceus"));
        Assert.Equal("PK9", ShelfFilter.SwitchFormatOf(9, "Pokémon Violet"));
        Assert.Equal("PA9", ShelfFilter.SwitchFormatOf(9, "Pokémon Legends: Z-A"));
        Assert.Null(ShelfFilter.SwitchFormatOf(8, "My save"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
