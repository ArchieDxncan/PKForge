using System.Security.Cryptography;
using System.Text;
using PKForge.Domain;
using PKForge.Engine;

namespace PKForge.App.Services;

/// <summary>
/// Not in HOME, as the Bank screen reads a bank: every Pokémon in your games and the Bank the last
/// HOME check found no HOME Pokémon for, as it is there now. Each game has its own boxes, named
/// after it. It is read only: it fills itself from the last check, and every write here is refused.
/// </summary>
public sealed class NotInHomeView : IBankService
{
    private readonly HomeTrackerService _home;
    private readonly ISaveEngine _engine;
    private readonly Dictionary<Guid, (HomeMissing Missing, HomeGameSlot Copy, BankEntryInfo Info)> _items = [];
    private IReadOnlyList<BankEntry> _entries = [];
    private IReadOnlyList<string> _boxNames = ["Not in HOME"];

    public NotInHomeView(HomeTrackerService home, ISaveEngine engine)
    {
        _home = home;
        _engine = engine;
    }

    /// <summary>How many there were that are no longer where the check found them.</summary>
    public int Gone { get; private set; }

    /// <summary>Reads the Pokémon from their saves (each save once).</summary>
    public async Task ReloadAsync(IProgress<HomeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var missing = _home.NotInHome;
        var copies = await _home.ReadCopiesAsync(missing.Select(m => (m.DocumentId, m.Soul)), progress, cancellationToken).ConfigureAwait(false);
        var found = new List<(HomeMissing, HomeGameSlot, BankEntryInfo)>();
        var gone = 0;
        foreach (var mon in missing)
        {
            if (copies.TryGetValue((mon.DocumentId, mon.Soul), out var copy)
                && _engine.TryDescribeEntity(copy.Data, mon.GameLabel, copy.Format) is { } info)
                found.Add((mon, copy, info with { SourceName = mon.GameLabel }));
            else gone++;
        }
        Gone = gone;
        Lay(found);
        if (Changed is { } changed) ThreadPool.QueueUserWorkItem(_ => changed());
    }

    /// <summary>Takes a Pokémon out (left out of the list), closing up its game's boxes.</summary>
    public void Drop(Guid id)
    {
        Lay([.. _items.Where(i => i.Key != id).Select(i => i.Value)]);
        if (Changed is { } changed) ThreadPool.QueueUserWorkItem(_ => changed());
    }

    /// <summary>The list entry behind a Bank-screen entry.</summary>
    public HomeMissing? MissingOf(Guid id) => _items.TryGetValue(id, out var item) ? item.Missing : null;

    // Each game's Pokémon fill boxes of their own, named after it ("Scarlet 2" past the first), in
    // the order the games were checked; the Bank's come last.
    private void Lay(IReadOnlyList<(HomeMissing Missing, HomeGameSlot Copy, BankEntryInfo Info)> found)
    {
        _items.Clear();
        var entries = new List<BankEntry>();
        var names = new List<string>();
        var order = found.Select(f => f.Missing.GameLabel).Distinct().ToList();
        foreach (var game in found.GroupBy(f => f.Missing.GameLabel)
                     .OrderBy(g => g.First().Missing.DocumentId == HomeLink.BankDocument).ThenBy(g => order.IndexOf(g.Key)))
        {
            var mons = game.OrderBy(f => f.Missing.Box).ThenBy(f => f.Missing.Slot).ToList();
            for (var i = 0; i < mons.Count; i++)
            {
                var id = IdOf(mons[i].Missing.Key);
                _items[id] = mons[i];
                entries.Add(new BankEntry(id, names.Count + i / IBankService.SlotsPerBox, i % IBankService.SlotsPerBox, mons[i].Info, DateTimeOffset.UtcNow));
            }
            var boxes = (mons.Count + IBankService.SlotsPerBox - 1) / IBankService.SlotsPerBox;
            for (var b = 0; b < boxes; b++) names.Add(b == 0 ? game.Key : $"{game.Key} {b + 1}");
        }
        _entries = entries;
        _boxNames = names.Count > 0 ? names : ["Not in HOME"];
    }

    private static Guid IdOf(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("NOTINHOME|" + key)).AsSpan(0, 16));

    public event Action? Changed;

    public string BoxName(int box) => (uint)box < (uint)_boxNames.Count ? _boxNames[box] : $"Box {box + 1}";

    public IReadOnlyList<BankEntry> GetAll() => _entries;
    public int Count => _entries.Count;
    public int BoxCount => Math.Max(1, _boxNames.Count);

    public byte[] GetData(Guid id) =>
        _items.TryGetValue(id, out var item) ? item.Copy.Data.ToArray()
            : throw new KeyNotFoundException("That Pokémon is not in the list any more.");

    public IReadOnlySet<int> LockedBoxes { get; } = new HashSet<int>();
    public IReadOnlyList<BankBoxGroup> BoxGroups => [];
    public int MigrationVersion => int.MaxValue; // nothing to migrate: read fresh from the saves

    public int UpdateInfo(IReadOnlyList<(Guid Id, BankEntryInfo Info)> updates) => 0;
    public int CompleteMigration(int version, IReadOnlyList<(Guid Id, BankEntryInfo Expected, BankEntryInfo Info)> updates) => 0;

    private static InvalidOperationException ReadOnly() => new("Not in HOME is read only: it fills itself from HOME's last check.");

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
