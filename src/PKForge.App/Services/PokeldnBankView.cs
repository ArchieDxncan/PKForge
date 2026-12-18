using System.Security.Cryptography;
using System.Text;
using PKForge.Domain;
using PKForge.Engine;

namespace PKForge.App.Services;

/// <summary>
/// The PokeLDN bank, as the Bank screen reads a bank: every Pokémon file in pokeldn's Received folder
/// (<see cref="Pokeldn.ReceivedFolder"/>), each game's in boxes of its own named after it, oldest first; in a trade, the
/// Transfer Bank's boxes after them (<see cref="AttachTransfer"/>), so going left from the first box reaches them. Read only
/// here: trades fill the folder, and a Pokémon traded away from it leaves it, what came over taking its slot (<see cref="SwapInAsync"/>).
/// </summary>
public sealed class PokeldnBankView : IBankService
{
    private readonly ISaveEngine _engine;
    private readonly Dictionary<Guid, (string Path, byte[] Data)> _items = [];
    private IReadOnlyList<BankEntry> _entries = [];
    private IReadOnlyList<string> _boxNames = ["PokeLDN"];
    private IReadOnlyList<(string Path, byte[] Data, BankEntryInfo Info, string Game)> _found = [];
    private TransferBankView? _transfer;
    private HomeTrackerService? _tracking;

    public PokeldnBankView(ISaveEngine engine) => _engine = engine;

    public string Folder { get; } = Pokeldn.ReceivedFolder;

    /// <summary>
    /// For a trade: the Transfer Bank's updated HOME copies join as boxes after the PokeLDN bank's, read in the background.
    /// One traded away is marked sent, as a Transfer Bank trade marks it, and leaves.
    /// </summary>
    public void AttachTransfer(HomeTrackerService tracking, ISaveEngine engine)
    {
        if (_transfer is not null || TransferBankView.Waiting(tracking) == 0) return;
        _tracking = tracking;
        _transfer = new TransferBankView(tracking, engine);
        _transfer.Changed += () =>
        {
            Lay(_found);
            Changed?.Invoke();
        };
        _ = LoadTransferAsync(_transfer);
    }

    private static async Task LoadTransferAsync(TransferBankView transfer)
    {
        try { await transfer.ReloadAsync().ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            AppLog.Warn("pokeldn", $"The Transfer Bank could not be read for the trade: {error.Message}");
        }
    }

    /// <summary>Where traded-away Pokémon's files go: kept, out of the bank.</summary>
    public static string TradedAwayFolder => Path.Combine(FileSystem.AppDataDirectory, "pokeldn", "traded away");

    /// <summary>Reads the folder again (off the main thread).</summary>
    public async Task ReloadAsync()
    {
        var found = await Task.Run(Read).ConfigureAwait(false);
        Lay(found);
        if (Changed is { } changed) ThreadPool.QueueUserWorkItem(_ => changed());
    }

    /// <summary>The file behind a bank entry.</summary>
    public string? PathOf(Guid id)
    {
        lock (_items) return _items.TryGetValue(id, out var item) ? item.Path : null;
    }

    /// <summary>
    /// A trade done: <paramref name="sent"/> leaves the bank and <paramref name="receivedPath"/> (kept already, by
    /// <see cref="Keep"/>) takes its slot. The bank lays each game's Pokémon out by file time, so the new file takes
    /// the old one's; it lands in the same slot when both are of one game (a Sword/Shield Pokémon for a Sword/Shield one).
    /// </summary>
    public async Task SwapInAsync(Guid sent, string? receivedPath)
    {
        if (_transfer?.TrackerOf(sent) is { } tracker)
        {
            if (_tracking is not null) await _tracking.MarkUpdateSentAsync(tracker).ConfigureAwait(false);
            _transfer.Drop(tracker);
            await ReloadAsync().ConfigureAwait(false);
            return;
        }
        if (receivedPath is not null && PathOf(sent) is { } sentPath)
        {
            try { File.SetLastWriteTimeUtc(receivedPath, File.GetLastWriteTimeUtc(sentPath)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("pokeldn", $"What came over keeps its own place in the PokeLDN bank: {error.Message}");
            }
        }
        await TakeOutAsync(sent).ConfigureAwait(false);
    }

    /// <summary>A Pokémon traded away: its file leaves the folder for <see cref="TradedAwayFolder"/>, and the bank closes up.</summary>
    public async Task TakeOutAsync(Guid id)
    {
        if (PathOf(id) is not { } path) return;
        try
        {
            Directory.CreateDirectory(TradedAwayFolder);
            var target = Path.Combine(TradedAwayFolder, Path.GetFileName(path));
            if (File.Exists(target)) target = Path.Combine(TradedAwayFolder, $"{Path.GetFileNameWithoutExtension(path)}-{DateTime.Now:yyyyMMddHHmmss}{Path.GetExtension(path)}");
            File.Move(path, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("pokeldn", $"A traded-away Pokémon's file could not be moved out of the PokeLDN bank: {error.Message}");
        }
        await ReloadAsync().ConfigureAwait(false);
    }

    /// <summary>Releases a Pokémon: its file is deleted from the Received folder, for good.</summary>
    public async Task ReleaseAsync(Guid id)
    {
        if (PathOf(id) is { } path) await Task.Run(() => File.Delete(path)).ConfigureAwait(false);
        await ReloadAsync().ConfigureAwait(false);
    }

    /// <summary>Keeps a Pokémon that came over in a trade: a file in the folder, named as pokeldn names its own
    /// (<paramref name="game"/>, the TradeGames key, then the time).</summary>
    public string Keep(byte[] data, string extension, string game = "swsh")
    {
        Directory.CreateDirectory(Folder);
        var stem = $"{game}-{DateTime.Now:yyyyMMdd-HHmmss}";
        var path = Path.Combine(Folder, stem + extension);
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(Folder, $"{stem}-{n}{extension}");
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>Copies a Pokémon in to trade it: its file in the folder, named after it, in its own format.</summary>
    public async Task DepositAsync(byte[] data, BankEntryInfo info)
    {
        Directory.CreateDirectory(Folder);
        var name = PkFileExport.FileNameFor(info.Species, info.Nickname, BankEntryFiles.ExtensionFor(info));
        var path = Path.Combine(Folder, name);
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(Folder, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        await File.WriteAllBytesAsync(path, data).ConfigureAwait(false);
        await ReloadAsync().ConfigureAwait(false);
    }

    private List<(string Path, byte[] Data, BankEntryInfo Info, string Game)> Read()
    {
        var found = new List<(string, byte[], BankEntryInfo, string)>();
        if (!Directory.Exists(Folder)) return found;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(Folder).OrderBy(File.GetLastWriteTimeUtc).ToList(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return found; }
        foreach (var path in files)
        {
            var format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            if (format.Length != 3 || !(format.StartsWith("PK", StringComparison.Ordinal) || format.StartsWith("PB", StringComparison.Ordinal) || format.StartsWith("PA", StringComparison.Ordinal)))
                continue;
            try
            {
                var bytes = File.ReadAllBytes(path);
                var game = TradeGames.All.FirstOrDefault(g => g.Format == format)?.Name ?? "Other games";
                if (_engine.TryDescribeEntity(bytes, $"PokeLDN ({game})", format) is { } info) found.Add((path, bytes, info, game));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                AppLog.Warn("pokeldn", $"{Path.GetFileName(path)} in the Received folder could not be read: {error.Message}");
            }
        }
        return found;
    }

    // Each game's Pokémon fill boxes of their own ("Sword/Shield 2" past the first), in release order; then the
    // Transfer Bank's, when attached.
    private void Lay(IReadOnlyList<(string Path, byte[] Data, BankEntryInfo Info, string Game)> found)
    {
        _found = found;
        var items = new Dictionary<Guid, (string, byte[])>();
        var entries = new List<BankEntry>();
        var names = new List<string>();
        var order = TradeGames.All.Select(g => g.Name).ToList();
        foreach (var game in found.GroupBy(f => f.Game).OrderBy(g => order.IndexOf(g.Key) is var i and >= 0 ? i : int.MaxValue))
        {
            var mons = game.ToList();
            for (var i = 0; i < mons.Count; i++)
            {
                var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("POKELDN|" + mons[i].Path)).AsSpan(0, 16));
                items[id] = (mons[i].Path, mons[i].Data);
                entries.Add(new BankEntry(id, names.Count + i / IBankService.SlotsPerBox, i % IBankService.SlotsPerBox, mons[i].Info,
                    new DateTimeOffset(File.GetLastWriteTimeUtc(mons[i].Path))));
            }
            var boxes = (mons.Count + IBankService.SlotsPerBox - 1) / IBankService.SlotsPerBox;
            for (var b = 0; b < boxes; b++) names.Add(b == 0 ? game.Key : $"{game.Key} {b + 1}");
        }
        lock (_items)
        {
            _items.Clear();
            foreach (var (id, item) in items) _items[id] = item;
        }
        if (names.Count == 0) names.Add("PokeLDN");
        var ownBoxes = names.Count;
        if (_transfer is { Count: > 0 } transfer)
        {
            foreach (var entry in transfer.GetAll()) entries.Add(entry with { Box = entry.Box + ownBoxes });
            for (var b = 0; b < transfer.BoxCount; b++) names.Add($"Transfer Bank · {transfer.BoxName(b)}");
        }
        _entries = entries;
        _boxNames = names;
    }

    public event Action? Changed;

    public string BoxName(int box) => (uint)box < (uint)_boxNames.Count ? _boxNames[box] : $"Box {box + 1}";

    public IReadOnlyList<BankEntry> GetAll() => _entries;
    public int Count => _entries.Count;
    public int BoxCount => Math.Max(1, _boxNames.Count);

    public byte[] GetData(Guid id)
    {
        if (_transfer?.ItemOf(id) is not null) return _transfer.GetData(id);
        lock (_items)
            return _items.TryGetValue(id, out var item) ? item.Data.ToArray()
                : throw new KeyNotFoundException("That Pokémon is not in the PokeLDN bank any more.");
    }

    public IReadOnlySet<int> LockedBoxes { get; } = new HashSet<int>();
    public IReadOnlyList<BankBoxGroup> BoxGroups => [];
    public int MigrationVersion => int.MaxValue; // nothing to migrate: read fresh from the folder

    public int UpdateInfo(IReadOnlyList<(Guid Id, BankEntryInfo Info)> updates) => 0;
    public int CompleteMigration(int version, IReadOnlyList<(Guid Id, BankEntryInfo Expected, BankEntryInfo Info)> updates) => 0;

    private static InvalidOperationException ReadOnly() => new("The PokeLDN bank is read only: trades fill it.");

    public BankEntry Add(byte[] data, BankEntryInfo info) => throw ReadOnly();
    public IReadOnlyList<BankEntry> AddMany(IReadOnlyList<BankDeposit> deposits) => throw ReadOnly();
    public void Move(Guid id, int box, int slot) => throw ReadOnly();
    public void Remove(Guid id) => throw ReadOnly();
    public int RemoveMany(IReadOnlyList<Guid> ids) => throw ReadOnly();
    public void Replace(Guid id, byte[] data, BankEntryInfo info) => throw ReadOnly();
    public void AddBox() => throw ReadOnly();
    public void RemapBoxes(BankBoxRemap remap) => throw ReadOnly();
    public int Place(IReadOnlyList<(Guid Id, int Box, int Slot)> placements) => throw ReadOnly();
    public void SetBoxLocked(int box, bool locked) => throw ReadOnly();
    public void SetBoxGroups(IReadOnlyList<BankBoxGroup> groups) => throw ReadOnly();
}
