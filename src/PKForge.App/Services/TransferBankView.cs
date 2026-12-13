using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Home;

namespace PKForge.App.Services;

/// <summary>
/// The Transfer Bank, as the Bank screen reads a bank: every HOME Pokémon that changed in a game,
/// as the updated copy to send back to HOME, in the Switch game it goes back through
/// (<see cref="TransferFormat"/>). Each game has its own boxes, named after it. It is read only:
/// it fills itself from the last HOME check, and every write here is refused.
/// </summary>
public sealed class TransferBankView : IBankService
{
    // The order the games' boxes come in: newest first, the two that only take their own last.
    private static readonly string[] GameOrder = ["PK9", "PK8", "PB8", "PA8", "PB7", "PA9"];

    private readonly HomeTrackerService _home;
    private readonly ISaveEngine _engine;
    private readonly Dictionary<Guid, (TransferBankItem Item, BankEntryInfo Info)> _items = [];
    private IReadOnlyList<BankEntry> _entries = [];
    private IReadOnlyList<string> _boxNames = ["Transfer Bank"];

    public TransferBankView(HomeTrackerService home, ISaveEngine engine)
    {
        _home = home;
        _engine = engine;
    }

    /// <summary>The Changed in game Pokémon that could not be built, with why.</summary>
    public IReadOnlyList<(string Name, string Reason)> Refused { get; private set; } = [];

    /// <summary>How many Pokémon are Changed in game now: what the HOME menu counts.</summary>
    public static int Waiting(HomeTrackerService home) =>
        home.Statuses.Where(s => s.State == HomeLinkState.ChangedInGame).Select(s => s.Link.Tracker).Distinct().Count();

    /// <summary>Reads the changed Pokémon's game copies (each save once) and builds their updated copies.</summary>
    public async Task ReloadAsync(IProgress<HomeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var links = _home.Statuses.Where(s => s.State == HomeLinkState.ChangedInGame)
            .Select(s => s.Link).DistinctBy(l => l.Tracker).ToList();
        var copies = await _home.ReadCopiesAsync(links, progress, cancellationToken).ConfigureAwait(false);
        progress?.Report(new("Building the updated copies", 0.9));
        var built = new List<(TransferBankItem Item, BankEntryInfo Info)>();
        var refused = new List<(string, string)>();
        await Task.Run(() =>
        {
            foreach (var link in links)
            {
                var name = _home.Store.Entries().FirstOrDefault(e => e.Tracker == link.Tracker)?.Nickname ?? "A Pokémon";
                if (_home.Entity(link.Tracker) is not { } home) { refused.Add((name, "PKForge's copy of it from HOME could not be read.")); continue; }
                if (!copies.TryGetValue((link.DocumentId, link.Soul), out var game)) { refused.Add((name, $"It isn't in {link.GameLabel} any more.")); continue; }
                if (TransferBankBuilder.Build(home, game.Data, game.Format, out var refusal) is not { } item) { refused.Add((name, refusal ?? "Its updated copy could not be made.")); continue; }
                if (_engine.TryDescribeEntity(item.Copy.Data, "Transfer Bank", item.Copy.Format) is not { } info) { refused.Add((name, "PKHeX can't read its updated copy.")); continue; }
                built.Add((item, info with { SourceName = item.GameName }));
            }
        }, cancellationToken).ConfigureAwait(false);
        Lay(built);
        Refused = refused;
        if (Changed is { } changed) ThreadPool.QueueUserWorkItem(_ => changed());
    }

    /// <summary>Takes a Pokémon out once its copy was sent (it now waits for HOME), closing up its game's boxes.</summary>
    public void Drop(ulong tracker)
    {
        Lay([.. _items.Values.Where(v => v.Item.Tracker != tracker)]);
        if (Changed is { } changed) ThreadPool.QueueUserWorkItem(_ => changed());
    }

    // Each game's Pokémon fill boxes of their own, named after it ("Scarlet/Violet 2" past the first).
    private void Lay(IReadOnlyList<(TransferBankItem Item, BankEntryInfo Info)> built)
    {
        _items.Clear();
        var entries = new List<BankEntry>();
        var names = new List<string>();
        foreach (var game in built.GroupBy(b => b.Item.Copy.Format).OrderBy(g => Array.IndexOf(GameOrder, g.Key) is var i and >= 0 ? i : GameOrder.Length))
        {
            var mons = game.OrderBy(b => b.Info.Species).ThenBy(b => b.Info.Nickname, StringComparer.Ordinal).ToList();
            var boxes = (mons.Count + IBankService.SlotsPerBox - 1) / IBankService.SlotsPerBox;
            for (var i = 0; i < mons.Count; i++)
            {
                var (item, info) = mons[i];
                var id = IdOf(item.Tracker);
                _items[id] = (item, info);
                entries.Add(new BankEntry(id, names.Count + i / IBankService.SlotsPerBox, i % IBankService.SlotsPerBox, info, DateTimeOffset.UtcNow));
            }
            var gameName = mons[0].Item.GameName;
            for (var b = 0; b < boxes; b++) names.Add(b == 0 ? gameName : $"{gameName} {b + 1}");
        }
        _entries = entries;
        _boxNames = names.Count > 0 ? names : ["Transfer Bank"];
    }

    public event Action? Changed;

    public string BoxName(int box) => (uint)box < (uint)_boxNames.Count ? _boxNames[box] : $"Box {box + 1}";

    /// <summary>The updated copy behind a Bank-screen entry.</summary>
    public TransferBankItem? ItemOf(Guid id) => _items.TryGetValue(id, out var item) ? item.Item : null;

    public ulong? TrackerOf(Guid id) => ItemOf(id)?.Tracker;

    /// <summary>HOME's record of it, so its summary's game switch works as HOME would.</summary>
    public byte[]? HomeRecord(Guid id) => TrackerOf(id) is { } tracker ? _home.Store.Record(tracker) : null;

    private static Guid IdOf(ulong tracker)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, tracker);
        "XFER"u8.CopyTo(bytes[8..]);
        return new Guid(bytes);
    }

    public IReadOnlyList<BankEntry> GetAll() => _entries;
    public int Count => _entries.Count;
    public int BoxCount => Math.Max(1, _boxNames.Count);

    public byte[] GetData(Guid id) =>
        _items.TryGetValue(id, out var item) ? item.Item.Copy.Data.ToArray()
            : throw new KeyNotFoundException("That Pokémon is not in the Transfer Bank any more.");

    public IReadOnlySet<int> LockedBoxes { get; } = new HashSet<int>();
    public IReadOnlyList<BankBoxGroup> BoxGroups => [];
    public int MigrationVersion => int.MaxValue; // nothing to migrate: the copies are made fresh

    public int UpdateInfo(IReadOnlyList<(Guid Id, BankEntryInfo Info)> updates) => 0;
    public int CompleteMigration(int version, IReadOnlyList<(Guid Id, BankEntryInfo Expected, BankEntryInfo Info)> updates) => 0;

    private static InvalidOperationException ReadOnly() => new("The Transfer Bank is read only: it fills itself from what changed in your games.");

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
