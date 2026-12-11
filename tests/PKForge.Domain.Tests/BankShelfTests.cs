using PKForge.Infrastructure;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>Several banks: one active at a time, each with its own folder and its own place in the mirrors.</summary>
public sealed class BankShelfTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pkforge-shelf-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string? _saved;

    private BankShelf Shelf(string device = "a", string? active = null) =>
        new(Path.Combine(_root, device), 3, active, id => _saved = id);

    private static BankEntryInfo Info(int species) => new(species, 0, false, $"Mon{species}", 5, 7, "t", "PK7");

    [Fact]
    public void The_main_bank_is_where_the_Bank_always_was()
    {
        var shelf = Shelf();
        shelf.Add([25, 0xAA], Info(25));

        Assert.Equal(BankShelf.MainId, shelf.Active.Id);
        Assert.Equal("Bank", shelf.Active.Name);
        Assert.Single(new FileBankService(Path.Combine(_root, "a", "bank")).GetAll());
    }

    [Fact]
    public void A_switched_bank_is_the_Bank_until_another_is_picked()
    {
        var shelf = Shelf();
        shelf.Add([25, 0xAA], Info(25));
        var shinies = shelf.Create("Shinies");

        shelf.Switch(shinies.Id);
        shelf.Add([133, 0xAA], Info(133));

        Assert.Equal(133, Assert.Single(shelf.GetAll()).Info.Species);
        Assert.Equal(25, Assert.Single(shelf.Main.GetAll()).Info.Species);
        Assert.Equal(shinies.Id, _saved);
        shelf.Switch(BankShelf.MainId);
        Assert.Equal(25, Assert.Single(shelf.GetAll()).Info.Species);
    }

    [Fact]
    public void The_bank_open_last_opens_again()
    {
        var shinies = Shelf().Create("Shinies");

        Assert.Equal(shinies.Id, Shelf(active: shinies.Id).Active.Id);
        Assert.Equal(BankShelf.MainId, Shelf(active: "gone").Active.Id);
    }

    [Fact]
    public void Switching_tells_listeners_and_only_the_open_bank_s_changes_reach_them()
    {
        var shelf = Shelf();
        var other = shelf.Create("Other");
        var changes = 0;
        var switches = 0;
        shelf.Changed += () => Interlocked.Increment(ref changes);
        shelf.Switched += () => switches++;

        shelf.Open(other.Id)!.Add([1, 0xAA], Info(1)); // not the open bank
        Assert.Equal(0, Volatile.Read(ref changes));
        shelf.Switch(other.Id);

        Assert.Equal(1, switches);
        Assert.True(Volatile.Read(ref changes) >= 1);
    }

    [Fact]
    public void Only_an_empty_bank_other_than_the_main_and_open_one_can_be_deleted()
    {
        var shelf = Shelf();
        var full = shelf.Create("Full");
        var empty = shelf.Create("Empty");
        shelf.Open(full.Id)!.Add([1, 0xAA], Info(1));

        Assert.Throws<InvalidOperationException>(() => shelf.Delete(BankShelf.MainId));
        Assert.Throws<InvalidOperationException>(() => shelf.Delete(full.Id));
        shelf.Switch(empty.Id);
        Assert.Throws<InvalidOperationException>(() => shelf.Delete(empty.Id));
        shelf.Switch(BankShelf.MainId);
        shelf.Delete(empty.Id);

        Assert.DoesNotContain(shelf.Banks, b => b.Id == empty.Id);
        Assert.Contains(shelf.Banks, b => b.Id == full.Id);
    }

    [Fact]
    public void Names_are_unique_and_renaming_keeps_a_bank_s_folder()
    {
        var shelf = Shelf();
        var shinies = shelf.Create("Shinies");
        shelf.Open(shinies.Id)!.Add([1, 0xAA], Info(1));

        Assert.Throws<InvalidOperationException>(() => shelf.Create("shinies"));
        Assert.Throws<InvalidOperationException>(() => shelf.Create("Bank"));
        shelf.Rename(shinies.Id, "Sparkly");
        shelf.Rename(BankShelf.MainId, "Living dex");

        var reopened = Shelf();
        Assert.Equal(["Living dex", "Sparkly"], reopened.Banks.Select(b => b.Name));
        Assert.Single(reopened.Open(shinies.Id)!.GetAll());
    }

    [Fact]
    public void Another_PC_s_list_adds_its_banks_and_a_deletion_stands()
    {
        var a = Shelf("a");
        var b = Shelf("b");
        var shinies = a.Create("Shinies");
        var spare = b.Create("Spare");

        b.MergeIn(a.ListBytes()!);
        a.MergeIn(b.ListBytes()!);
        b.Delete(spare.Id);
        a.MergeIn(b.ListBytes()!);

        Assert.Contains(b.Banks, x => x.Id == shinies.Id);
        Assert.DoesNotContain(a.Banks, x => x.Id == spare.Id);
    }

    [Fact]
    public void A_list_naming_a_folder_outside_the_banks_is_not_followed()
    {
        var shelf = Shelf();
        var evil = """{"banks":[{"id":"x","name":"Evil","folder":"../../escape"}]}"""u8.ToArray();

        shelf.MergeIn(evil);

        Assert.DoesNotContain(shelf.Banks, b => b.Id == "x");
    }

    private static BankEntryInfo? Describe(byte[] bytes, string source, string? format) =>
        bytes.Length >= 2 && bytes[1] == 0xAA ? new BankEntryInfo(bytes[0], 0, false, $"Mon{bytes[0]}", 5, 7, source, format ?? "PK7") : null;

    /// <summary>The bank sources as the app builds them: the main bank as "Bank/", every other as "Banks/folder/", and the list.</summary>
    private IReadOnlyList<IMirrorSource> Sources(BankShelf shelf, string device)
    {
        var removed = new RecentlyRemovedStore(Path.Combine(_root, device, "removed"));
        BankMirrorSource Source(IBankService bank, string id, string root) =>
            new(bank, new BankBoxNames(shelf.RootOf(id)), Describe, info => $"Mon{info.Species}", removed, () => Now, root);
        return
        [
            Source(shelf.Main, BankShelf.MainId, BankMirrorSource.Root),
            .. shelf.Banks.Where(b => b.Id != BankShelf.MainId).Select(b => (IMirrorSource)Source(shelf.Open(b.Id)!, b.Id, $"Banks/{b.Folder}/")),
            new MergingFileMirrorSource($"Banks/{BankShelf.ListFile}", shelf.ListBytes, BankShelf.IsList, shelf.MergeIn),
        ];
    }

    [Fact]
    public async Task Each_bank_syncs_to_its_own_folder_and_reaches_another_PC()
    {
        var a = Shelf("a");
        a.Add([25, 0xAA, 0, 7], Info(25));
        var shinies = a.Create("Shinies");
        a.Switch(shinies.Id); // the open bank doesn't change what "Bank/" holds
        a.Add([133, 0xAA, 0, 7], Info(133));
        var folder = new MemoryFolder();

        var (_, stateA) = await FolderMirrorSync.SyncAsync(folder, "tree", Sources(a, "a"), null, Now);

        Assert.Contains(folder.Files.Keys, k => k.StartsWith("Bank/", StringComparison.Ordinal) && k.EndsWith("Mon25.pk7", StringComparison.Ordinal));
        Assert.DoesNotContain(folder.Files.Keys, k => k.StartsWith("Bank/", StringComparison.Ordinal) && k.Contains("Mon133", StringComparison.Ordinal));
        Assert.Contains(folder.Files.Keys, k => k.StartsWith("Banks/Shinies/", StringComparison.Ordinal) && k.EndsWith("Mon133.pk7", StringComparison.Ordinal));

        // The other PC learns of the bank on one sync and fills it on the next.
        var b = Shelf("b");
        var (_, stateB) = await FolderMirrorSync.SyncAsync(folder, "tree", Sources(b, "b"), null, Now);
        (_, stateB) = await FolderMirrorSync.SyncAsync(folder, "tree", Sources(b, "b"), stateB, Now);

        Assert.Equal(25, Assert.Single(b.Main.GetAll()).Info.Species);
        Assert.Equal(133, Assert.Single(b.Open(shinies.Id)!.GetAll()).Info.Species);

        // And A, syncing again with its other bank open, deletes nothing.
        a.Switch(BankShelf.MainId);
        await FolderMirrorSync.SyncAsync(folder, "tree", Sources(a, "a"), stateA, Now);
        Assert.Contains(folder.Files.Keys, k => k.StartsWith("Banks/Shinies/", StringComparison.Ordinal) && k.EndsWith("Mon133.pk7", StringComparison.Ordinal));
    }
}
