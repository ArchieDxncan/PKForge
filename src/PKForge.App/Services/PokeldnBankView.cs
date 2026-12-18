using System.Security.Cryptography;
using System.Text;
using PKForge.Domain;
using PKForge.Engine;

namespace PKForge.App.Services;

/// <summary>
/// The PokeLDN bank, as the Bank screen reads a bank: pokeldn's own Bank (<see cref="Pokeldn.BankFolder"/>), the same
/// Pokémon pokeldn's Bank page shows: each record with pokeldn's .json beside it (<see cref="PokeldnBankRecord"/>);
/// one PKForge puts there gets one too, so pokeldn sees it. Each where it was put (<see cref="LayoutFile"/>), new ones in the first free
/// slots, oldest first; one empty box past the last used. Pokémon move in and out of it as a bank's do. In a trade, the
/// Transfer Bank's boxes after them (<see cref="AttachTransfer"/>), so going left from the first box reaches them. A Pokémon
/// traded away from it leaves it, what came over taking its slot (<see cref="SwapInAsync"/>).
/// </summary>
public sealed class PokeldnBankView : IBankService
{
    private readonly ISaveEngine _engine;
    private readonly Dictionary<Guid, (string Path, byte[] Data)> _items = [];
    private IReadOnlyList<BankEntry> _entries = [];
    private IReadOnlyList<string> _boxNames = ["PokeLDN"];
    private IReadOnlyList<(string Path, byte[] Data, BankEntryInfo Info, string Game)> _found = [];
    private TransferBankView? _transfer;

    public PokeldnBankView(ISaveEngine engine) => _engine = engine;

    public string Folder { get; } = Pokeldn.BankFolder;

    /// <summary>
    /// For a trade: the Transfer Bank's updated HOME copies join as boxes after the PokeLDN bank's, read in the background.
    /// One traded away stays in the Transfer Bank.
    /// </summary>
    public void AttachTransfer(HomeTrackerService tracking, ISaveEngine engine)
    {
        if (_transfer is not null || TransferBankView.Waiting(tracking) == 0) return;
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
        // A Transfer Bank Pokémon stays in the Transfer Bank: what came over joins the PokeLDN bank.
        if (_transfer?.ItemOf(sent) is not null)
        {
            await ReloadAsync().ConfigureAwait(false);
            return;
        }
        // What came over takes the sent Pokémon's place.
        if (receivedPath is not null && _entries.FirstOrDefault(e => e.Id == sent) is { } at)
            SaveLayout(new Dictionary<string, (int, int)>(CurrentPlaces(), StringComparer.OrdinalIgnoreCase)
            {
                [Path.GetFileName(receivedPath)] = (at.Box, at.Slot),
            });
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
            // Traded, not released: pokeldn's import ledger keeps it, as pokeldn's own trades do.
            File.Delete(Path.ChangeExtension(path, ".json"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("pokeldn", $"A traded-away Pokémon's file could not be moved out of the PokeLDN bank: {error.Message}");
        }
        await ReloadAsync().ConfigureAwait(false);
    }

    /// <summary>Releases a Pokémon: it and its .json are deleted from pokeldn's Bank, for good.</summary>
    public async Task ReleaseAsync(Guid id)
    {
        if (PathOf(id) is { } path) await Task.Run(() => Delete(path)).ConfigureAwait(false);
        await ReloadAsync().ConfigureAwait(false);
    }

    /// <summary>Keeps a Pokémon that came over in a trade (<paramref name="origin"/>: pokeldn's file of it), as pokeldn
    /// banks one: once, by its bytes. Returns its record's path in the bank.</summary>
    public string Keep(byte[] data, string extension, string origin) => Write(data, extension.TrimStart('.'), origin);

    /// <summary>
    /// Writes a record into the bank with pokeldn's .json, unless the bank already holds those exact bytes (then that
    /// record's path). <paramref name="format"/> must be one the bank keeps (<see cref="PokeldnBankRecord.Keeps"/>).
    /// </summary>
    private string Write(byte[] data, string format, string origin)
    {
        format = format.ToUpperInvariant();
        if (!PokeldnBankRecord.Keeps(format)) throw new InvalidOperationException($"pokeldn's Bank doesn't keep {format} records.");
        var digest = PokeldnBankRecord.Digest(data);
        if (Directory.Exists(Folder))
            foreach (var json in Directory.EnumerateFiles(Folder, "*.json"))
                if (Meta(json)?["sha256"]?.ToString() is { } held && string.Equals(held, digest, StringComparison.OrdinalIgnoreCase)
                    && Directory.EnumerateFiles(Folder, Path.GetFileNameWithoutExtension(json) + ".*").FirstOrDefault(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) is { } same)
                    return same;
        var meta = PokeldnBankRecord.Meta(data, format, Legal(data, format), origin, DateTimeOffset.Now)
            ?? throw new InvalidOperationException("PKHeX can't read this Pokémon.");
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, PokeldnBankRecord.FileName(meta["species"]!.GetValue<string>(), format, DateTime.Now));
        File.WriteAllBytes(path, data);
        var tmp = Path.ChangeExtension(path, ".tmp");
        File.WriteAllText(tmp, meta.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, Path.ChangeExtension(path, ".json"), overwrite: true);
        return path;
    }

    /// <summary>PKHeX's verdict, as pokeldn's .json keeps it; true when it can't be checked here.</summary>
    private bool Legal(byte[] data, string format)
    {
        if (IPlatformApplication.Current?.Services.GetService<ILegalityService>() is not { } legality) return true;
        try
        {
            using var session = _engine.OpenEntitySession(data, null, format);
            return session is null || legality.Analyze(session, 0, 0).Valid;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>When a record was banked (its .json's "created", Unix seconds); 0 when unknown.</summary>
    private static double Created(string json) =>
        Meta(json)?["created"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<double>(out var seconds) ? seconds : 0;

    private static System.Text.Json.Nodes.JsonObject? Meta(string json)
    {
        try { return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json)) as System.Text.Json.Nodes.JsonObject; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// Takes a record out of the bank for good (released, or moved to PKForge's Bank): it and its .json are deleted, and
    /// pokeldn's import ledger lets it be imported again, as pokeldn's own Remove does.
    /// </summary>
    private void Delete(string path)
    {
        var json = Path.ChangeExtension(path, ".json");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Meta(json) is { } meta)
        {
            if (meta["sha256"]?.ToString() is { Length: > 0 } digest) keys.Add(digest);
            if (meta["imported"] is System.Text.Json.Nodes.JsonObject imported && imported["key"]?.ToString() is { Length: > 0 } key) keys.Add(key);
        }
        File.Delete(path);
        File.Delete(json);
        var ledger = Path.Combine(Folder, ".imported");
        if (keys.Count == 0 || !File.Exists(ledger)) return;
        var lines = File.ReadAllText(ledger).Split((char[])['\n', '\r', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var kept = lines.Where(k => !keys.Contains(k)).ToList();
        if (kept.Count != lines.Length) File.WriteAllText(ledger, string.Concat(kept.Select(k => k + "\n")));
    }

    /// <summary>Copies a Pokémon in to trade it: its file in the folder, named after it, in its own format.</summary>
    public async Task DepositAsync(byte[] data, string format)
    {
        await Task.Run(() => Write(data, format, "PKForge")).ConfigureAwait(false);
        await ReloadAsync().ConfigureAwait(false);
    }

    /// <summary>Where the PokeLDN bank's Pokémon were put: file name to box and slot. PKForge's own, out of pokeldn's folder.</summary>
    public static string LayoutFile => Path.Combine(FileSystem.AppDataDirectory, "pokeldn", "bank-layout.json");

    private static Dictionary<string, (int Box, int Slot)> LoadLayout()
    {
        try
        {
            if (!File.Exists(LayoutFile)) return new(StringComparer.OrdinalIgnoreCase);
            var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(LayoutFile)) ?? [];
            return saved.Where(p => p.Value is { Length: 2 }).ToDictionary(p => p.Key, p => (p.Value[0], p.Value[1]), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppLog.Warn("pokeldn", $"The PokeLDN bank's layout could not be read: {error.Message}");
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveLayout(IReadOnlyDictionary<string, (int Box, int Slot)> places)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutFile)!);
            File.WriteAllText(LayoutFile, System.Text.Json.JsonSerializer.Serialize(places.ToDictionary(p => p.Key, p => new[] { p.Value.Box, p.Value.Slot })));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("pokeldn", $"The PokeLDN bank's layout could not be saved: {error.Message}");
        }
    }

    /// <summary>Where each of the PokeLDN bank's own Pokémon is now, by file name.</summary>
    private Dictionary<string, (int Box, int Slot)> CurrentPlaces()
    {
        var places = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _entries)
            if (PathOf(entry.Id) is { } path) places[Path.GetFileName(path)] = (entry.Box, entry.Slot);
        return places;
    }

    /// <summary>How many boxes are the PokeLDN bank's own (the Transfer Bank's, in a trade, come after them).</summary>
    public int OwnBoxCount { get; private set; } = 1;

    private List<(string Path, byte[] Data, BankEntryInfo Info, string Game)> Read()
    {
        var found = new List<(string, byte[], BankEntryInfo, string)>();
        if (!Directory.Exists(Folder)) return found;
        // pokeldn's records: one the bank keeps, with its .json beside it; oldest first, by when it was banked.
        List<(string Path, double Created)> files;
        try
        {
            files = [.. Directory.EnumerateFiles(Folder)
                .Where(path => PokeldnBankRecord.Keeps(Path.GetExtension(path).TrimStart('.')) && File.Exists(Path.ChangeExtension(path, ".json")))
                .Select(path => (path, Created(Path.ChangeExtension(path, ".json"))))
                .OrderBy(f => f.Item2).ThenBy(f => f.path, StringComparer.Ordinal)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return found; }
        foreach (var (path, _) in files)
        {
            var format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            try
            {
                var bytes = File.ReadAllBytes(path);
                var game = TradeGames.All.FirstOrDefault(g => g.Format == format)?.Name ?? "Other games";
                if (_engine.TryDescribeEntity(bytes, $"PokeLDN ({game})", format) is { } info) found.Add((path, bytes, info, game));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                AppLog.Warn("pokeldn", $"{Path.GetFileName(path)} in pokeldn's Bank could not be read: {error.Message}");
            }
        }
        return found;
    }

    // The Pokémon fill the boxes in order, oldest first, as a bank does ("Box 1", "Box 2"); then the Transfer Bank's,
    // when attached.
    private void Lay(IReadOnlyList<(string Path, byte[] Data, BankEntryInfo Info, string Game)> found)
    {
        _found = found;
        var items = new Dictionary<Guid, (string, byte[])>();
        var entries = new List<BankEntry>();
        var names = new List<string>();
        // Each where it was put; the rest, oldest first, in the first free slots.
        var saved = LoadLayout();
        var places = new (int Box, int Slot)?[found.Count];
        var taken = new HashSet<(int, int)>();
        for (var i = 0; i < found.Count; i++)
            if (saved.TryGetValue(Path.GetFileName(found[i].Path), out var place) && place.Box >= 0 && place.Slot is >= 0 and < IBankService.SlotsPerBox
                && taken.Add(place))
                places[i] = place;
        var next = 0;
        for (var i = 0; i < found.Count; i++)
        {
            if (places[i] is not null) continue;
            while (taken.Contains((next / IBankService.SlotsPerBox, next % IBankService.SlotsPerBox))) next++;
            places[i] = (next / IBankService.SlotsPerBox, next % IBankService.SlotsPerBox);
            taken.Add(places[i]!.Value);
        }
        for (var i = 0; i < found.Count; i++)
        {
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("POKELDN|" + found[i].Path)).AsSpan(0, 16));
            items[id] = (found[i].Path, found[i].Data);
            entries.Add(new BankEntry(id, places[i]!.Value.Box, places[i]!.Value.Slot, found[i].Info,
                new DateTimeOffset(File.GetLastWriteTimeUtc(found[i].Path))));
        }
        // Every box up to the last used, and an empty one past it to move into (not in a trade).
        var used = places.Length == 0 ? 0 : places.Max(p => p!.Value.Box) + 1;
        var ownBoxes = Math.Max(1, _transfer is null ? used + 1 : used);
        for (var b = 0; b < ownBoxes; b++) names.Add($"Box {b + 1}");
        lock (_items)
        {
            _items.Clear();
            foreach (var (id, item) in items) _items[id] = item;
        }
        OwnBoxCount = ownBoxes;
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

    private static InvalidOperationException ReadOnly() => new("The PokeLDN bank can't do that.");

    /// <summary>A Pokémon moved in: its file written to the folder, in the first free slot.</summary>
    public BankEntry Add(byte[] data, BankEntryInfo info)
    {
        var path = Write(data, info.Format ?? "", "PKForge");
        Lay(Read());
        Changed?.Invoke();
        return _entries.First(e => PathOf(e.Id) == path);
    }

    public void Move(Guid id, int box, int slot) => Place([(id, box, slot)]);

    /// <summary>A Pokémon moved out: its file deleted from the folder.</summary>
    public void Remove(Guid id)
    {
        if (PathOf(id) is not { } path) throw ReadOnly();
        Delete(path);
        Lay(Read());
        Changed?.Invoke();
    }

    /// <summary>Puts the PokeLDN bank's own Pokémon where asked (the Transfer Bank's stay); the rest keep their places.</summary>
    public int Place(IReadOnlyList<(Guid Id, int Box, int Slot)> placements)
    {
        var places = CurrentPlaces();
        var placed = 0;
        foreach (var (id, box, slot) in placements)
            if (PathOf(id) is { } path && box >= 0 && box < OwnBoxCount && slot is >= 0 and < IBankService.SlotsPerBox)
            {
                places[Path.GetFileName(path)] = (box, slot);
                placed++;
            }
        SaveLayout(places);
        Lay(_found);
        Changed?.Invoke();
        return placed;
    }

    public IReadOnlyList<BankEntry> AddMany(IReadOnlyList<BankDeposit> deposits) => throw ReadOnly();
    public int RemoveMany(IReadOnlyList<Guid> ids) => throw ReadOnly();
    public void Replace(Guid id, byte[] data, BankEntryInfo info) => throw ReadOnly();
    public void AddBox() => throw ReadOnly();
    public void RemapBoxes(BankBoxRemap remap) => throw ReadOnly();
    public void SetBoxLocked(int box, bool locked) => throw ReadOnly();
    public void SetBoxGroups(IReadOnlyList<BankBoxGroup> groups) => throw ReadOnly();
}
