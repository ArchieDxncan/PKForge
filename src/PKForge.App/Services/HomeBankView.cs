using PKForge.Domain;
using PKForge.Engine.Home;

namespace PKForge.App.Services;

/// <summary>
/// Pokémon HOME as the Bank screen reads a bank: every HOME Pokémon PKForge kept, in its HOME
/// box and slot (those whose place a dump did not say go into the boxes after the last one), with
/// the game file HOME would make of it as its bytes. It is read only: the Bank screen opened on
/// it (<see cref="Views.BankPage.ForHome"/>) offers no move, release or edit, and every write here
/// is refused, so nothing can reach HOME's copy through the Bank's code.
/// </summary>
public sealed class HomeBankView : IBankService
{
    private readonly HomeTrackerService _home;
    private readonly ISaveEngine _engine;
    private readonly Dictionary<ulong, (string Hash, byte[] Data, BankEntryInfo Info)> _cache = [];
    private readonly Dictionary<Guid, ulong> _trackers = [];
    private IReadOnlyList<BankEntry> _entries = [];
    private int _boxCount = 1;

    public HomeBankView(HomeTrackerService home, ISaveEngine engine)
    {
        _home = home;
        _engine = engine;
        Reload();
    }

    /// <summary>Reads HOME's entries again (after an import or a check).</summary>
    public void Reload()
    {
        var entries = new List<BankEntry>();
        _trackers.Clear();
        // HOME as it is now: a Pokémon the last full read did not find has left HOME, so it is not
        // in its boxes (PKForge keeps its record only for its links to say so).
        var known = _home.Store.Entries().Where(e => e.InLatestImport).ToList();
        var placed = new HashSet<(int, int)>();
        // Known places first, then the rest from the first box after HOME's last used one.
        var sorted = known.OrderBy(e => e.Box is null).ThenBy(e => e.Box ?? 0).ThenBy(e => e.Slot ?? 99).ThenBy(e => e.Species).ToList();
        var lastBox = known.Where(e => e.Box is not null).Select(e => e.Box!.Value).DefaultIfEmpty(-1).Max();
        var next = (lastBox + 1) * IBankService.SlotsPerBox;
        foreach (var entry in sorted)
        {
            if (Describe(entry) is not { } facts) continue;
            int box, slot;
            if (entry.Box is { } b && entry.Slot is { } s && placed.Add((b, s))) (box, slot) = (b, s);
            else if (entry.Box is { } onlyBox && FirstFree(onlyBox, placed) is { } free) (box, slot) = (onlyBox, free);
            else
            {
                while (!placed.Add((next / IBankService.SlotsPerBox, next % IBankService.SlotsPerBox))) next++;
                (box, slot) = (next / IBankService.SlotsPerBox, next % IBankService.SlotsPerBox);
                next++;
            }
            var id = IdOf(entry.Tracker);
            _trackers[id] = entry.Tracker;
            entries.Add(new BankEntry(id, box, slot, facts.Info, entry.LastSeenUtc));
        }
        _entries = entries;
        _boxCount = Math.Max(1, entries.Select(e => e.Box).DefaultIfEmpty(0).Max() + 1);
        if (Changed is { } changed) ThreadPool.QueueUserWorkItem(_ => changed());
    }

    /// <summary>Raised after HOME's entries were read again (nothing is ever written here), on a pool thread.</summary>
    public event Action? Changed;

    private static int? FirstFree(int box, HashSet<(int, int)> placed)
    {
        for (var slot = 0; slot < IBankService.SlotsPerBox; slot++)
            if (placed.Add((box, slot))) return slot;
        return null;
    }

    /// <summary>The HOME Pokémon behind a Bank-screen entry.</summary>
    public ulong? TrackerOf(Guid id) => _trackers.TryGetValue(id, out var tracker) ? tracker : null;

    /// <summary>A stable id per HOME Pokémon: its tracker in the id's first eight bytes.</summary>
    private static Guid IdOf(ulong tracker)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, tracker);
        "HOME"u8.CopyTo(bytes[8..]);
        return new Guid(bytes);
    }

    private (string Hash, byte[] Data, BankEntryInfo Info)? Describe(HomeEntryInfo entry)
    {
        if (_cache.TryGetValue(entry.Tracker, out var cached) && cached.Hash == entry.Hash) return cached;
        if (_home.Entity(entry.Tracker) is not { } home || HomeTracking.GameCopy(home) is not { } copy) return null;
        if (_engine.TryDescribeEntity(copy.Data, "HOME", copy.Format) is not { } info) return null;
        var described = (entry.Hash, copy.Data, info with { SourceName = "HOME" });
        _cache[entry.Tracker] = described;
        return described;
    }

    public IReadOnlyList<BankEntry> GetAll() => _entries;
    public int Count => _entries.Count;
    public int BoxCount => _boxCount;

    public byte[] GetData(Guid id) =>
        _trackers.TryGetValue(id, out var tracker) && _cache.TryGetValue(tracker, out var cached)
            ? cached.Data.ToArray()
            : throw new KeyNotFoundException("That HOME Pokémon is not here any more.");

    public IReadOnlySet<int> LockedBoxes { get; } = new HashSet<int>();
    public IReadOnlyList<BankBoxGroup> BoxGroups => [];
    public int MigrationVersion => int.MaxValue; // nothing to migrate: HOME's copies are read as they are

    // Index upkeep the Bank screen does quietly: nothing to keep here.
    public int UpdateInfo(IReadOnlyList<(Guid Id, BankEntryInfo Info)> updates) => 0;
    public int CompleteMigration(int version, IReadOnlyList<(Guid Id, BankEntryInfo Expected, BankEntryInfo Info)> updates) => 0;

    private static InvalidOperationException ReadOnly() => new("HOME is read only: PKForge never changes it.");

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
