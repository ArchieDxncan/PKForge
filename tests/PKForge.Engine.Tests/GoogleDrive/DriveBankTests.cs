using PKForge.Domain;
using PKForge.Infrastructure;
using PKForge.Infrastructure.GoogleDrive;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests.GoogleDrive;

/// <summary>The Bank through Google Drive, with real entities: moving Pokémon never leaves copies behind.</summary>
public sealed class DriveBankTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pkforge-drive-bank-").FullName;
    private readonly FakeGoogle _google = new();
    private readonly HttpClient _http;
    private readonly SaveEngine _engine = new();

    public DriveBankTests() => _http = new HttpClient(_google);

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private GoogleDriveTreeAccess Drive() => new(_http, (force, _) => Task.FromResult(_google.ValidToken));

    private (FileBankService Bank, IMirrorSource Source) Device(string name)
    {
        var root = Path.Combine(_root, name);
        var bank = new FileBankService(Path.Combine(root, "bank"));
        var source = new BankMirrorSource(bank, new BankBoxNames(Path.Combine(root, "bank")),
            (bytes, file, format) => _engine.TryDescribeEntity(bytes, file, format),
            info => GameInfo.GetStrings("en").specieslist[info.Species], new RecentlyRemovedStore(Path.Combine(root, "removed")));
        return (bank, source);
    }

    private byte[] Mon(ushort species, uint pid)
    {
        var pk = new PK8 { Species = species, CurrentLevel = 30, PID = pid, EncryptionConstant = pid ^ 0x5555, Move1 = 33 };
        pk.RefreshChecksum();
        return pk.Data[..pk.SIZE_STORED].ToArray();
    }

    private IReadOnlyList<string> Live(string tree) =>
        [.. _google.Items.Where(i => !i.Trashed && i.Mime != GoogleDriveTreeAccess.FolderMime && !i.Name.StartsWith('.') && i.Name != "README.txt")
            .Select(i => i.Name).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(25)]
    [InlineData(80)]
    public async Task Moving_Pokemon_around_the_Bank_moves_their_files_in_Drive(int listLag)
    {
        // One access for the run, as the app keeps one per account: it remembers what it made and binned.
        var drive = Drive();
        var tree = await drive.EnsureFolderAsync();
        _google.ListLag = listLag;
        var (bank, source) = Device("pc");
        bank.AddMany([.. new (ushort, uint)[] { (25, 1), (4, 2), (7, 3) }.Select(m => Mon(m.Item1, m.Item2))
            .Select(bytes => new BankDeposit(bytes, _engine.TryDescribeEntity(bytes, "test", "PK8")!))]);
        MirrorState? state = null;
        async Task Sync()
        {
            var (report, next) = await FolderMirrorSync.SyncAsync(drive, tree, [source], state, DateTimeOffset.Now);
            Assert.Null(report.Error);
            state = next;
        }
        await Sync();
        Assert.Equal(3, Live(tree).Count);
        Assert.Equal(tree, await drive.EnsureFolderAsync(known: tree)); // never a second PKForge folder

        // Within a box, to another box, and two swapped: still three files, one per Pokémon.
        var all = bank.GetAll().OrderBy(e => e.Slot).ToList();
        bank.Move(all[0].Id, 0, 10);
        await Sync();
        Assert.Equal(3, Live(tree).Count);
        bank.Move(all[1].Id, 1, 0);
        await Sync();
        Assert.Equal(3, Live(tree).Count);
        bank.Move(all[2].Id, 0, 10);
        await Sync();
        Assert.Equal(3, Live(tree).Count);
        await Sync();
        Assert.Equal(3, Live(tree).Count);
        Assert.Equal(3, bank.GetAll().Count); // nothing brought back as a new Pokémon
        Assert.Equal(_google.Items.Count(i => i.Mime == GoogleDriveTreeAccess.FolderMime && !i.Trashed),
            _google.Items.Where(i => i.Mime == GoogleDriveTreeAccess.FolderMime && !i.Trashed).Select(i => (i.Parent, i.Name)).Distinct().Count()); // no folder twice

        // And another PC that takes the Bank from Drive sees each Pokémon once.
        _google.ListLag = 0;
        var (other, otherSource) = Device("laptop");
        await FolderMirrorSync.SyncAsync(Drive(), tree, [otherSource], null, DateTimeOffset.Now);
        Assert.Equal(3, other.GetAll().Count);
    }
}
