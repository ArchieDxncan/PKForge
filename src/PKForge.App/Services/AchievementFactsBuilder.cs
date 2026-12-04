using PKForge.Domain;
using PKForge.Domain.Achievements;
using PKForge.Engine;
using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>
/// Builds the achievements' facts (<see cref="AchievementFacts"/>) from what PKForge already keeps:
/// the National Pokédex, the Bank and Pokémon HOME (their index and the byte facts cached by
/// <see cref="BankAchievementCache"/>; HOME's Pokémon count as the Bank's),
/// the shelf as the last scan saw it, the Item Bank, the park's stores and the ledger. Each source
/// is read again only after it changed (its store says so), so a warm build reads two small
/// preferences and the ledger. Called on the achievements' queue, never on the UI thread.
/// </summary>
public sealed class AchievementFactsBuilder
{
    private readonly NationalDexStore _dex;
    private readonly IBankService _bank;
    private readonly ItemBankStore _items;
    private readonly PokeparkTreasureStore _treasures;
    private readonly PokeparkWildsStore _wilds;
    private readonly BankAchievementCache _bankCache = new(FileSystem.CacheDirectory);
    private readonly HomeTrackerService _home;
    private readonly ISaveEngine _engine;
    private readonly BankAchievementCache _homeCache = new(Path.Combine(FileSystem.CacheDirectory, "achievement-home"));
    private HomeBankView? _homeView;
    // Each side as last read, so a change to one does not read the other again.
    private (IReadOnlyList<BankEntry> Entries, IReadOnlyDictionary<Guid, BankMonFacts> Facts) _bankRead = ([], new Dictionary<Guid, BankMonFacts>());
    private (IReadOnlyList<BankEntry> Entries, IReadOnlyDictionary<Guid, BankMonFacts> Facts) _homeRead = ([], new Dictionary<Guid, BankMonFacts>());

    private readonly Lock _gate = new();
    private AchievementFacts _base = AchievementFacts.Empty;
    private bool _dexDirty = true, _bankDirty = true, _homeDirty = true, _itemsDirty = true;
    private IReadOnlyList<DetectedSave>? _shelf;

    public AchievementFactsBuilder(NationalDexStore dex, IBankService bank, ItemBankStore items, PokeparkTreasureStore treasures, PokeparkWildsStore wilds,
        HomeTrackerService home, ISaveEngine engine)
    {
        _dex = dex; _bank = bank; _items = items; _treasures = treasures; _wilds = wilds; _home = home; _engine = engine;
        dex.Changed += () => { lock (_gate) _dexDirty = true; };
        bank.Changed += () => { lock (_gate) _bankDirty = true; };
        home.Changed += () => { lock (_gate) _homeDirty = true; };
        items.Changed += () => { lock (_gate) _itemsDirty = true; };
    }

    /// <summary>The saves on the shelf, as the scan just found them.</summary>
    public void ObserveShelf(IReadOnlyList<DetectedSave> saves)
    {
        lock (_gate) _shelf = saves;
    }

    /// <summary>The facts now, with <paramref name="ledger"/>'s activity.</summary>
    public AchievementFacts Build(ActivityLedger ledger)
    {
        bool dex, bank, home, items;
        IReadOnlyList<DetectedSave>? shelf;
        lock (_gate)
        {
            (dex, bank, home, items, shelf) = (_dexDirty, _bankDirty, _homeDirty, _itemsDirty, _shelf);
            (_dexDirty, _bankDirty, _homeDirty, _itemsDirty, _shelf) = (false, false, false, false, null);
        }
        var facts = _base;
        try
        {
            if (dex) facts = AchievementSources.WithDex(facts, _dex.Read());
            if (bank)
            {
                var entries = _bank.GetAll();
                _bankRead = (entries, _bankCache.Read(_bank, entries));
            }
            if (home)
            {
                // HOME as the Bank screen shows it; read only, and only ever read here, on the achievements' queue.
                if (_homeView is null) _homeView = new HomeBankView(_home, _engine);
                else _homeView.Reload();
                // "HOME" is where they are kept, not a game they came from.
                var entries = _homeView.GetAll().Select(e => e with { Info = e.Info with { SourceName = "" } }).ToList();
                _homeRead = (entries, _homeCache.Read(_homeView, entries));
            }
            if (bank || home)
            {
                var together = new Dictionary<Guid, BankMonFacts>(_bankRead.Facts);
                foreach (var (id, mon) in _homeRead.Facts) together[id] = mon;
                facts = AchievementSources.WithBank(facts, [.. _bankRead.Entries, .. _homeRead.Entries], together);
            }
            if (items) facts = AchievementSources.WithItems(facts, _items.Read());
            if (shelf is not null) facts = AchievementSources.WithShelf(facts, shelf);
        }
        catch
        {
            // Read again next time: what failed stays dirty.
            lock (_gate)
            {
                _dexDirty |= dex; _bankDirty |= bank; _homeDirty |= home; _itemsDirty |= items;
                _shelf ??= shelf;
            }
            throw;
        }
        _base = facts;
        // The park's stores are two small preferences, read every time.
        facts = AchievementSources.WithPark(facts, _treasures.Load().Keys, _wilds.Load());
        return AchievementRules.WithLedger(facts, ledger);
    }
}
