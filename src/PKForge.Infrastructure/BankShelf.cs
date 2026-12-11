using System.Text.Json;
using System.Text.Json.Serialization;
using PKForge.Domain;

namespace PKForge.Infrastructure;

/// <summary>One bank on the shelf: its id, the name the player gave it, and its folder (on disk and in
/// the mirrors). The folder is fixed when the bank is made, so renaming one never moves its files.</summary>
public sealed record BankShelfEntry(string Id, string Name, string Folder, bool Deleted = false);

/// <summary>
/// The player's banks. The main one lives where the Bank always has (<c>bank/</c>, mirrored as
/// <c>Bank/</c>); every other one has its own folder (<c>banks/folder/</c>, mirrored as
/// <c>Banks/folder/</c>) and is a whole bank of its own. The app works with one at a time, the active
/// bank: this is that bank to everything that asks for the Bank, and switching changes it for all of
/// them at once. The list of banks (<c>banks/banks.json</c>) travels with the mirrors and merges by
/// bank; which one is active is each PC's own.
/// </summary>
public sealed class BankShelf : IBankService
{
    public const string MainId = "main";
    public const string MainFolder = "bank";
    public const string ShelfFolder = "banks";
    public const string ListFile = "banks.json";
    /// <summary>The longest bank name.</summary>
    public const int MaxName = 24;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private readonly string _dataRoot;
    private readonly int _minimumBoxes;
    private readonly Action<string> _saveActive;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FileBankService> _open = new(StringComparer.Ordinal);
    private List<BankShelfEntry> _list;
    private FileBankService _current;
    private string _activeId;

    /// <param name="dataRoot">PKForge's data folder (the main bank is <c>bank/</c> in it).</param>
    /// <param name="activeId">The bank this PC had open last; the main one when it is gone.</param>
    /// <param name="saveActive">Keeps the active bank's id for next time.</param>
    public BankShelf(string dataRoot, int minimumBoxes, string? activeId, Action<string> saveActive)
    {
        _dataRoot = dataRoot;
        _minimumBoxes = minimumBoxes;
        _saveActive = saveActive;
        _list = ReadList();
        Main = OpenCore(MainId);
        _activeId = activeId is not null && Live(activeId) is not null ? activeId : MainId;
        _current = OpenCore(_activeId);
    }

    /// <summary>The main bank, whichever is active: what the Bank mirror (<c>Bank/</c>) syncs.</summary>
    public FileBankService Main { get; }

    /// <summary>Raised after the active bank changed (on the caller's thread), after <see cref="Changed"/>.</summary>
    public event Action? Switched;

    /// <summary>Raised when a bank's own data changes (the active one's), and when another bank becomes active.</summary>
    public event Action? Changed;

    /// <summary>Every bank, the main one first, then the others in the order they were made.</summary>
    public IReadOnlyList<BankShelfEntry> Banks
    {
        get
        {
            lock (_gate) return [MainEntry, .. _list.Where(b => !b.Deleted && b.Id != MainId)];
        }
    }

    public BankShelfEntry Active
    {
        get
        {
            lock (_gate) return Live(_activeId) ?? MainEntry;
        }
    }

    /// <summary>The active bank's folder on disk (its box names and wallpapers sit beside its index).</summary>
    public string ActiveRoot
    {
        get
        {
            lock (_gate) return RootOf(_activeId);
        }
    }

    /// <summary>The bank with this id, opened once and kept open; null when there is none.</summary>
    public IBankService? Open(string id)
    {
        lock (_gate) return Live(id) is null ? null : OpenCore(id);
    }

    /// <summary>The folder a bank keeps its files in.</summary>
    public string RootOf(string id)
    {
        lock (_gate)
            return id == MainId ? Path.Combine(_dataRoot, MainFolder)
                : Path.Combine(_dataRoot, ShelfFolder, Live(id)?.Folder ?? throw new ArgumentException($"No bank {id}.", nameof(id)));
    }

    /// <summary>Makes an empty bank called <paramref name="name"/> (not yet active).</summary>
    public BankShelfEntry Create(string name)
    {
        name = Clean(name);
        BankShelfEntry entry;
        lock (_gate)
        {
            NameFree(name, except: null);
            var taken = _list.Select(b => b.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stem = FolderName(name);
            var folder = stem;
            for (var n = 2; taken.Contains(folder) || Directory.Exists(Path.Combine(_dataRoot, ShelfFolder, folder)); n++) folder = $"{stem} {n}";
            entry = new BankShelfEntry(Guid.NewGuid().ToString("N"), name, folder);
            _list.Add(entry);
            WriteList();
        }
        Changed?.Invoke();
        return entry;
    }

    /// <summary>Renames a bank (its files stay where they are).</summary>
    public void Rename(string id, string name)
    {
        name = Clean(name);
        lock (_gate)
        {
            NameFree(name, except: id);
            var at = _list.FindIndex(b => b.Id == id);
            if (at >= 0) _list[at] = _list[at] with { Name = name };
            else if (id == MainId) _list.Insert(0, MainEntry with { Name = name });
            else throw new ArgumentException($"No bank {id}.", nameof(id));
            WriteList();
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Deletes an empty bank: never the main one, never the active one, never one holding a Pokémon.
    /// Throws <see cref="InvalidOperationException"/> saying why it can't.
    /// </summary>
    public void Delete(string id)
    {
        lock (_gate)
        {
            if (id == MainId) throw new InvalidOperationException("The main bank can't be deleted.");
            if (id == _activeId) throw new InvalidOperationException("Switch to another bank first.");
            if (Live(id) is not { } entry) return;
            if (OpenCore(id).Count > 0) throw new InvalidOperationException($"{entry.Name} still holds Pokémon. Move them out first.");
            var at = _list.FindIndex(b => b.Id == id);
            // Kept as deleted, so another PC's list doesn't bring it back when the lists merge.
            _list[at] = entry with { Deleted = true };
            WriteList();
            _open.Remove(id);
            try { Directory.Delete(Path.Combine(_dataRoot, ShelfFolder, entry.Folder), recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* an empty folder left behind holds nothing */ }
        }
    }

    /// <summary>Makes <paramref name="id"/> the bank everything works with.</summary>
    public void Switch(string id)
    {
        lock (_gate)
        {
            if (id == _activeId) return;
            if (Live(id) is null) throw new ArgumentException($"No bank {id}.", nameof(id));
            _current = OpenCore(id);
            _activeId = id;
        }
        _saveActive(id);
        Changed?.Invoke();
        Switched?.Invoke();
    }

    // ── The list, as the mirrors carry it ────────────────────────────────────

    /// <summary>The list's bytes as written (null before any bank but the main one was made or renamed).</summary>
    public byte[]? ListBytes()
    {
        lock (_gate)
        {
            var path = ListPath;
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }

    /// <summary>True when <paramref name="bytes"/> are a bank list.</summary>
    public static bool IsList(byte[] bytes) => Parse(bytes) is not null;

    /// <summary>
    /// Takes in another PC's list: banks it has that this one doesn't are added, a deletion on
    /// either side stands, and a bank's name is the other PC's when it differs (the latest sync wins).
    /// </summary>
    public void MergeIn(byte[] bytes)
    {
        if (Parse(bytes) is not { } theirs) throw new InvalidDataException("Not a bank list.");
        lock (_gate)
        {
            foreach (var bank in theirs)
            {
                if (!SafeFolder(bank.Folder) && bank.Id != MainId) continue;
                var at = _list.FindIndex(b => b.Id == bank.Id);
                if (at < 0) _list.Add(bank);
                else _list[at] = _list[at] with { Name = bank.Name, Deleted = _list[at].Deleted || bank.Deleted };
            }
            // The active bank deleted elsewhere: back to the main one.
            if (Live(_activeId) is null)
            {
                _activeId = MainId;
                _current = Main;
            }
            WriteList();
        }
        Changed?.Invoke();
    }

    // ── IBankService: the active bank ────────────────────────────────────────

    private IBankService Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    public IReadOnlyList<BankEntry> GetAll() => Current.GetAll();
    public int Count => Current.Count;
    public int BoxCount => Current.BoxCount;
    public BankEntry Add(byte[] data, BankEntryInfo info) => Current.Add(data, info);
    public IReadOnlyList<BankEntry> AddMany(IReadOnlyList<BankDeposit> deposits) => Current.AddMany(deposits);
    public byte[] GetData(Guid id) => Current.GetData(id);
    public byte[]? HomeRecord(Guid id) => Current.HomeRecord(id);
    public void KeepHomeRecord(Guid id, byte[] record) => Current.KeepHomeRecord(id, record);
    public void Move(Guid id, int box, int slot) => Current.Move(id, box, slot);
    public void Remove(Guid id) => Current.Remove(id);
    public int RemoveMany(IReadOnlyList<Guid> ids) => Current.RemoveMany(ids);
    public void Replace(Guid id, byte[] data, BankEntryInfo info) => Current.Replace(id, data, info);
    public void AddBox() => Current.AddBox();
    public void RemapBoxes(BankBoxRemap remap) => Current.RemapBoxes(remap);
    public int UpdateInfo(IReadOnlyList<(Guid Id, BankEntryInfo Info)> updates) => Current.UpdateInfo(updates);
    public int MigrationVersion => Current.MigrationVersion;
    public int CompleteMigration(int version, IReadOnlyList<(Guid Id, BankEntryInfo Expected, BankEntryInfo Info)> updates) =>
        Current.CompleteMigration(version, updates);
    public int Place(IReadOnlyList<(Guid Id, int Box, int Slot)> placements) => Current.Place(placements);
    public IReadOnlySet<int> LockedBoxes => Current.LockedBoxes;
    public void SetBoxLocked(int box, bool locked) => Current.SetBoxLocked(box, locked);
    public IReadOnlyList<BankBoxGroup> BoxGroups => Current.BoxGroups;
    public void SetBoxGroups(IReadOnlyList<BankBoxGroup> groups) => Current.SetBoxGroups(groups);

    // ── Plumbing (under _gate) ───────────────────────────────────────────────

    private string ListPath => Path.Combine(_dataRoot, ShelfFolder, ListFile);

    private BankShelfEntry MainEntry =>
        _list.FirstOrDefault(b => b.Id == MainId) ?? new BankShelfEntry(MainId, "Bank", MainFolder);

    private BankShelfEntry? Live(string id) =>
        id == MainId ? MainEntry : _list.FirstOrDefault(b => b.Id == id && !b.Deleted);

    private FileBankService OpenCore(string id)
    {
        if (_open.TryGetValue(id, out var open)) return open;
        // Only the main bank starts with its full run of boxes; a new one grows as it fills.
        var bank = new FileBankService(id == MainId ? Path.Combine(_dataRoot, MainFolder) : Path.Combine(_dataRoot, ShelfFolder, Live(id)!.Folder),
            id == MainId ? _minimumBoxes : Math.Min(_minimumBoxes, 30));
        bank.Changed += () =>
        {
            bool active;
            lock (_gate) active = ReferenceEquals(bank, _current);
            if (active) Changed?.Invoke();
        };
        _open[id] = bank;
        return bank;
    }

    private List<BankShelfEntry> ReadList()
    {
        try
        {
            var path = Path.Combine(_dataRoot, ShelfFolder, ListFile);
            return File.Exists(path) && Parse(File.ReadAllBytes(path)) is { } list
                ? [.. list.Where(b => b.Id == MainId || SafeFolder(b.Folder))] : [];
        }
        catch (IOException) { return []; }
    }

    private void WriteList()
    {
        Directory.CreateDirectory(Path.Combine(_dataRoot, ShelfFolder));
        var temp = ListPath + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new ShelfFile(_list), Json));
        File.Move(temp, ListPath, overwrite: true);
    }

    private static IReadOnlyList<BankShelfEntry>? Parse(byte[] bytes)
    {
        try { return JsonSerializer.Deserialize<ShelfFile>(bytes, Json)?.Banks is { } banks && banks.All(b => b.Id is { Length: > 0 } && b.Folder is not null && b.Name is not null) ? banks : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Two banks never share a name: the player tells them apart by it.</summary>
    private void NameFree(string name, string? except)
    {
        if (Banks().Any(b => b.Id != except && string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"There's already a bank called {name}.");
        IEnumerable<BankShelfEntry> Banks() => [MainEntry, .. _list.Where(b => !b.Deleted && b.Id != MainId)];
    }

    private static string Clean(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A bank needs a name.", nameof(name));
        return name.Length > MaxName ? name[..MaxName] : name;
    }

    /// <summary>A folder name from a bank's name: letters, digits, spaces and dashes only.</summary>
    private static string FolderName(string name)
    {
        var safe = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '-')]).Trim(' ', '.', '-');
        return safe.Length > 0 ? safe : "Bank";
    }

    /// <summary>A folder from another PC's list never reaches outside <c>banks/</c>.</summary>
    private static bool SafeFolder(string folder) =>
        folder.Length > 0 && folder == FolderName(folder) && folder is not ("." or "..");

    private sealed record ShelfFile(List<BankShelfEntry> Banks);
}
