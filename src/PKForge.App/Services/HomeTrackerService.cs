using System.Text.Json;
using PKForge.App.ViewModels;
using PKForge.Domain;
using PKForge.Engine.Cobblemon;
using PKForge.Engine.Home;
using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>A game Pokémon a check read: where it is and its bytes.</summary>
public sealed record HomeGameSlot(string DocumentId, string GameLabel, int Box, int Slot, byte[] Data, string? Format, string Soul);

/// <summary>
/// The app side of Pokémon HOME tracking. HOME is read only, from the HOME-Live-Plugin's dump
/// folder or straight off the Switch over sys-botbase. PKForge keeps its own copy of every HOME
/// Pokémon (<see cref="HomeStore"/>), copies them into old games on request, ties each game copy
/// to its HOME Pokémon, and checks the games for what those copies did since: the Pokémon whose
/// HOME copy is behind. It never writes HOME, and never changes a game except to copy into it.
/// </summary>
public sealed class HomeTrackerService(
    HomeStore store, IFolderPicker folders, IFolderFileAccess files, TransferService transfer,
    ISaveEngine engine, IBankService bank)
{
    private const string DumpTreeKey = "home.dump.tree";
    private const string DumpNameKey = "home.dump.name";
    private const string HostKey = "home.switch.host";
    private const string StatusFile = "status.json";
    private const string SeenKey = "home.notice.seen";
    private const string MissingFile = "missing.json";
    private const string LeftOutKey = "home.missing.leftout";

    private static readonly JsonSerializerOptions Json = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<HomeLinkStatus>? _statuses;
    private IReadOnlyList<HomeMissing>? _missing;

    public HomeStore Store => store;

    /// <summary>Raised on the main thread when statuses change (the Home card's badge listens).</summary>
    public event Action? Changed;

    // ── Sources ──────────────────────────────────────────────────────────────

    public string? DumpFolderName => Preferences.Default.Get(DumpNameKey, "") is { Length: > 0 } name ? name : null;

    public string SwitchHost
    {
        get => Preferences.Default.Get(HostKey, "");
        set => Preferences.Default.Set(HostKey, value.Trim());
    }

    /// <summary>Asks for the plugin's dump folder and remembers it. False when cancelled.</summary>
    public async Task<bool> LinkDumpFolderAsync()
    {
        var folder = await folders.PickFolderAsync().ConfigureAwait(false);
        if (folder is null) return false;
        Preferences.Default.Set(DumpTreeKey, folder.TreeId);
        Preferences.Default.Set(DumpNameKey, folder.DisplayName);
        return true;
    }

    public void UnlinkDumpFolder()
    {
        Preferences.Default.Remove(DumpTreeKey);
        Preferences.Default.Remove(DumpNameKey);
    }

    /// <summary>
    /// Reads every HOME file in the dump folder and its box folders. Returns (read, new or changed,
    /// unreadable). With <paramref name="wholeHome"/> (the player says the folder is a
    /// dump of all of HOME), a HOME Pokémon not in it is marked as no longer in HOME, as a full read off
    /// the Switch does; never when some file could not be read. The same Pokémon dumped more than once
    /// (an older dump left in the folder) is taken from its newest file.
    /// </summary>
    public async Task<(int Read, int Changed, int Unreadable)> ImportDumpFolderAsync(bool wholeHome, IProgress<HomeProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var tree = Preferences.Default.Get(DumpTreeKey, "");
        if (tree.Length == 0) throw new InvalidOperationException("Link the HOME dump folder first.");
        if (files is not IFolderTreeAccess access) throw new NotSupportedException("This device cannot read a whole folder.");
        var listing = await access.ListTreeAsync(tree, cancellationToken).ConfigureAwait(false);
        // Newest first: the store keeps the first copy of a Pokémon it reads in one import.
        var dumps = listing.Where(f => HomeTracker.IsDumpFile(f.Path)).OrderByDescending(f => f.Modified).ToArray();
        var read = new List<(HomeEntryInfo, byte[])>();
        var unreadable = 0;
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < dumps.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i % 20 == 0) progress?.Report(new($"Reading dump {i + 1} of {dumps.Length} · {read.Count} Pokémon so far", 0.9 * i / dumps.Length));
            var path = dumps[i].Path;
            var bytes = await access.ReadAsync(tree, path, cancellationToken).ConfigureAwait(false);
            if (HomeEntity.Read(bytes) is not { Tracker: not 0 } home) { unreadable++; continue; }
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var box = parts.Length > 1 ? HomeTracker.BoxFromFolder(parts[^2]) : null;
            read.Add((home.Describe(box, null, HomeSource.Dump, now), home.Decrypted));
        }
        var whole = wholeHome && unreadable == 0;
        progress?.Report(new($"Saving {read.Count} Pokémon", 0.95));
        var changed = await Task.Run(() => store.Import(read, whole), cancellationToken).ConfigureAwait(false);
        AppLog.Info("home", $"Imported {read.Count} HOME dumps ({changed} new or changed, {unreadable} unreadable{(whole ? ", as all of HOME" : "")})");
        return (read.Count, changed, unreadable);
    }

    /// <summary>
    /// Reads HOME's boxes off the Switch (sys-botbase over Wi-Fi), with their exact places. A read
    /// of every box also marks the HOME Pokémon that are no longer there, but only when every slot
    /// holding something could be read: a Pokémon in a slot PKForge cannot read (a record larger or
    /// newer than it knows) is still in HOME, and must not be taken for gone. Returns (read, new or
    /// changed, slots holding something that could not be read).
    /// </summary>
    public async Task<(int Read, int Changed, string HomeVersion, int Unreadable)> ReadSwitchAsync(string host, int firstBox, int lastBox,
        IProgress<HomeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        SwitchHost = host;
        await using var client = new SysBotbaseClient();
        progress?.Report(new($"Connecting to the Switch at {host}", 0));
        await client.ConnectAsync(host, cancellationToken: cancellationToken).ConfigureAwait(false);
        var read = new List<(HomeEntryInfo, byte[])>();
        var now = DateTimeOffset.UtcNow;
        var unreadable = 0;
        for (var box = firstBox; box <= lastBox; box++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new($"Reading HOME box {box + 1} of {lastBox + 1} · {read.Count} Pokémon so far", (double)(box - firstBox) / (lastBox - firstBox + 1)));
            var data = await client.ReadBoxAsync(box, cancellationToken).ConfigureAwait(false);
            for (var slot = 0; slot < HomeOffsets.SlotsPerBox; slot++)
            {
                var record = data.AsSpan(slot * HomeOffsets.SlotSize, HomeOffsets.SlotSize);
                if (HomeEntity.Read(record) is { Tracker: not 0 } home)
                    read.Add((home.Describe(box, slot, HomeSource.Switch, now), home.Decrypted));
                else if (!HomeEntity.IsEmptySlot(record))
                {
                    unreadable++;
                    AppLog.Warn("home", $"HOME box {box + 1} slot {slot + 1} holds a Pokémon PKForge cannot read (record version {BitConverter.ToUInt16(record[..2])}).");
                }
            }
        }
        var whole = firstBox == 0 && lastBox == HomeOffsets.BoxCount - 1 && unreadable == 0;
        var changed = await Task.Run(() => store.Import(read, whole), cancellationToken).ConfigureAwait(false);
        AppLog.Info("home", $"Read {read.Count} Pokémon off HOME {client.HomeVersion} (boxes {firstBox + 1}-{lastBox + 1}, {changed} new or changed, {unreadable} unreadable)");
        return (read.Count, changed, client.HomeVersion, unreadable);
    }

    public HomeEntity? Entity(ulong tracker) => store.Record(tracker) is { } bytes ? HomeEntity.Read(bytes) : null;

    // ── Checking the games ───────────────────────────────────────────────────

    /// <summary>The statuses from the last check (read from disk the first time); empty before any.</summary>
    public IReadOnlyList<HomeLinkStatus> Statuses
    {
        get
        {
            if (_statuses is not null) return _statuses;
            var path = Path.Combine(store.Root, StatusFile);
            try
            {
                _statuses = File.Exists(path)
                    ? JsonSerializer.Deserialize<List<HomeLinkStatus>>(File.ReadAllText(path), Json) ?? []
                    : [];
            }
            catch (Exception error) when (error is JsonException or IOException)
            {
                _statuses = [];
            }
            return _statuses;
        }
    }

    public int NeedingAttention => HomeTracker.NeedingAttention(Statuses);

    /// <summary>The games PKForge checks: every save on the shelf (not backup copies) and the Bank.</summary>
    /// <summary>
    /// The games HOME is checked against: the shelf's saves, and the Cobblemon saves and worlds' players
    /// (only their Pokémon from the games are followed: see <see cref="HomeTracking.TrackedSoulOf"/>).
    /// </summary>
    private static IReadOnlyList<DetectedSave> Games()
    {
        var services = IPlatformApplication.Current?.Services;
        var shelf = services?.GetService<SavePickerViewModel>()?.Saves.Where(s => !s.IsCopy) ?? [];
        var cobblemon = services?.GetService<CobblemonSaveStore>()?.Openable()
            .Select(e => new DetectedSave(e.DocumentId, CobblemonSaveStore.SyncName(e), CobblemonWorld.DisplayName(e), EmulatorKind.LinkedFile, false, null)) ?? [];
        return [.. shelf, .. cobblemon];
    }

    /// <summary>Every Pokémon in the shelf's games and the Bank, read fresh.</summary>
    public Task<IReadOnlyList<HomeGameSlot>> ReadGamesAsync(IProgress<HomeProgress>? progress, CancellationToken cancellationToken) =>
        ReadGamesAsync(progress, [], cancellationToken);

    /// <summary>Every Pokémon in the games and the Bank; <paramref name="read"/> gets each save that
    /// could be read ("bank" too), so a link is never dropped for a save that could not be.</summary>
    private async Task<IReadOnlyList<HomeGameSlot>> ReadGamesAsync(IProgress<HomeProgress>? progress, HashSet<string> read, CancellationToken cancellationToken)
    {
        var slots = new List<HomeGameSlot>();
        var games = Games();
        for (var i = 0; i < games.Count; i++)
        {
            var save = games[i];
            progress?.Report(new($"Reading {save.GameLabel} ({i + 1} of {games.Count})", 0.85 * i / Math.Max(1, games.Count)));
            try
            {
                using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
                foreach (var slot in session.Snapshot.Slots.Where(s => s.Species is > 0 && !s.IsEgg))
                {
                    var export = session.ExportSlot(slot.Box, slot.Slot);
                    if (HomeTracking.TrackedSoulOf(export.Data, export.Format) is { } soul)
                        slots.Add(new(save.DocumentId, save.GameLabel, slot.Box, slot.Slot, export.Data, export.Format, soul));
                }
                read.Add(save.DocumentId);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AppLog.Warn("home", $"{save.GameLabel} could not be read for the HOME check: {error.Message}");
            }
        }
        progress?.Report(new("Reading the Bank", 0.85));
        read.Add(HomeLink.BankDocument);
        foreach (var entry in bank.GetAll())
        {
            var data = bank.GetData(entry.Id);
            if (HomeTracking.TrackedSoulOf(data, entry.Info.Format) is { } soul)
                slots.Add(new(HomeLink.BankDocument, "Bank", entry.Box, entry.Slot, data, entry.Info.Format, soul));
        }
        return slots;
    }

    /// <summary>
    /// Reads the games, finds the HOME Pokémon among them (new links are made for exact matches
    /// and offered for likely ones), and works out every link's state. Returns the statuses.
    /// </summary>
    public Task<IReadOnlyList<HomeLinkStatus>> CheckAsync(IProgress<HomeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        // A check already running (the quiet one Home starts) is joined, not queued behind: its
        // result is this one's, and the loading screen says why it has no steps of its own.
        lock (_checkLock)
        {
            if (_checking is { IsCompleted: false } running)
            {
                progress?.Report(new("Finishing the check already running", 0.5));
                return running.WaitAsync(cancellationToken);
            }
            _checking = CheckCoreAsync(progress, cancellationToken);
            return _checking;
        }
    }

    private readonly Lock _checkLock = new();
    private Task<IReadOnlyList<HomeLinkStatus>>? _checking;

    private async Task<IReadOnlyList<HomeLinkStatus>> CheckCoreAsync(IProgress<HomeProgress>? progress, CancellationToken cancellationToken)
    {
        await Task.Yield();
        // Another HOME task (an import, a refresh) holds the HOME copy: say so rather than nothing.
        progress?.Report(new(_gate.CurrentCount == 0 ? "Waiting for HOME's last task to finish" : "Reading your games", 0));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = store.Entries();
            if (entries.Count == 0) return Publish([]);
            var read = new HashSet<string>(StringComparer.Ordinal);
            var slots = await ReadGamesAsync(progress, read, cancellationToken).ConfigureAwait(false);
            progress?.Report(new($"Comparing {slots.Count} Pokémon with HOME", 0.92));
            var statuses = await Task.Run(() => Compare(entries, slots, read), cancellationToken).ConfigureAwait(false);
            var linkedSouls = statuses.Select(st => (st.Link.DocumentId, st.Link.Soul)).ToHashSet();
            SaveMissing([.. slots
                .Where(slot => !linkedSouls.Contains((slot.DocumentId, slot.Soul)))
                .DistinctBy(slot => (slot.DocumentId, slot.Soul))
                .Select(Missing).OfType<HomeMissing>()]);
            return Publish(statuses);
        }
        finally
        {
            _gate.Release();
        }
    }

    private List<HomeLinkStatus> Compare(IReadOnlyList<HomeEntryInfo> entries, IReadOnlyList<HomeGameSlot> slots, IReadOnlySet<string> read)
    {
        var now = DateTimeOffset.UtcNow;
        // Only Pokémon in HOME now are matched: one that left HOME has no link, and its game copy is
        // listed as needing importing.
        var inHome = entries.Where(e => e.InLatestImport).Select(e => e.Tracker).ToHashSet();
        var homes = entries.Where(e => inHome.Contains(e.Tracker)).Select(e => (Info: e, Entity: Entity(e.Tracker)))
            .Where(h => h.Entity is not null).ToList();
        var bySoul = slots.GroupBy(s => (s.DocumentId, s.Soul)).ToDictionary(g => g.Key, g => g.First());

        // Where this check finds each HOME Pokémon: identity matches, then the trails of conversions.
        var found = new List<HomeLinkCandidate>();
        var matches = HomeTracking.FindMatches([.. homes.Select(h => h.Entity!)], [.. slots.Select(s => (s.Data, s.Format))]);
        // A Game Boy match is only made when it is the only one either way: two un-nicknamed Pidgey
        // of one trainer (or two such in HOME) cannot be told apart, so neither is linked.
        var gameBoy = matches.Where(m => slots[m.Slot].Format?.ToUpperInvariant() is "PK1" or "PK2").ToList();
        var ambiguous = gameBoy.GroupBy(m => (m.Home, slots[m.Slot].DocumentId)).Where(g => g.Count() > 1).SelectMany(g => g)
            .Concat(gameBoy.GroupBy(m => m.Slot).Where(g => g.Count() > 1).SelectMany(g => g))
            .ToHashSet();
        foreach (var (h, i, kind) in matches.Where(m => !ambiguous.Contains(m)))
        {
            var slot = slots[i];
            found.Add(new(new HomeLink(homes[h].Info.Tracker, slot.DocumentId, slot.GameLabel, slot.Soul, slot.Box, slot.Slot, kind, now,
                Confirmed: kind != HomeMatchKind.Likely, Baseline: HomeTracking.BaselineOf(slot.Data, slot.Format),
                HomeAtLink: HomeTracking.HomeBaselineOf(homes[h].Entity!))));
        }
        var byTracker = homes.ToDictionary(h => h.Info.Tracker);
        var before = store.Links();
        // Pokémon History, read once for the whole check: looking each Pokémon up in the store reads every record.
        var history = PokemonHistorySetting.Active();
        var known = HistoryIndex(history);
        found.AddRange(Trails(before, slots, byTracker, now, known));

        // One link per HOME Pokémon, where it is now; none for one gone from the games or from HOME.
        var links = HomeLinking.Resolve(before, found, (document, soul) => bySoul.ContainsKey((document, soul)), read, inHome.Contains);
        var beforeSet = before.ToHashSet();
        foreach (var link in links.Where(l => !beforeSet.Contains(l)))
        {
            if (byTracker.TryGetValue(link.Tracker, out var home)) RememberHomeCopy(history, known, home.Entity!, link.Soul);
            if (before.FirstOrDefault(b => b.Tracker == link.Tracker) is { } was && (was.DocumentId, was.Soul) != (link.DocumentId, link.Soul))
                AppLog.Info("home", $"{Name(link.Tracker)} moved: linked in {link.GameLabel}, box {link.Box + 1} slot {link.Slot + 1}");
        }
        var linked = links.Select(l => l.Tracker).ToHashSet();
        foreach (var gone in before.Where(b => !linked.Contains(b.Tracker)).DistinctBy(b => b.Tracker))
            AppLog.Info("home", inHome.Contains(gone.Tracker)
                ? $"{Name(gone.Tracker)} was not found in any game or the Bank: its link is removed"
                : $"{Name(gone.Tracker)} is no longer in HOME: its link is removed");

        var statuses = new List<HomeLinkStatus>();
        var updated = new List<HomeLink>();
        var entryOf = entries.DistinctBy(e => e.Tracker).ToDictionary(e => e.Tracker);
        foreach (var link in links)
        {
            bySoul.TryGetValue((link.DocumentId, link.Soul), out var slot);
            var status = StatusOf(link, entryOf.GetValueOrDefault(link.Tracker), slot,
                byTracker.TryGetValue(link.Tracker, out var home) ? home.Entity : null, now);
            updated.Add(status.Link);
            statuses.Add(status);
        }
        store.UpdateLinks(_ => updated);
        return statuses;
    }

    /// <summary>One link's state from its copy as read now (<paramref name="slot"/>, null when it was not
    /// found) and HOME's copy. The status carries the link as it should be kept: where the copy is now.</summary>
    private static HomeLinkStatus StatusOf(HomeLink link, HomeEntryInfo? entry, HomeGameSlot? slot, HomeEntity? home, DateTimeOffset now)
    {
        var current = slot is null ? link : link with { Box = slot.Box, Slot = slot.Slot, GameLabel = slot.GameLabel };
        IReadOnlyList<HomeChange> changes = [];
        IReadOnlyList<HomeChange> homeChanges = [];
        if (slot is not null && home is not null)
        {
            changes = HomeTracking.Changes(home, slot.Data, slot.Format, link.Baseline, link.HomeAtLink);
            homeChanges = HomeTracking.HomeChanges(home, slot.Data, slot.Format, link.HomeAtLink, link.Baseline);
            // A link from before HOME's own changes were followed starts following them now.
            current = current with { HomeAtLink = current.HomeAtLink ?? HomeTracking.HomeBaselineOf(home) };
        }
        // A built update that HOME's copy now differs from is no longer waited on.
        if (current.UpdateHash is { } waiting && entry is not null && waiting != entry.Hash) current = current with { UpdateHash = null };
        return new(current, HomeTracker.StateOf(current, entry, slot is not null, changes.Count, homeChanges.Count), changes, now, homeChanges);
    }

    /// <summary>
    /// Works out one HOME Pokémon's links again at once, after something changed them (a copy made,
    /// an update from HOME, a link confirmed): only its own copies are read (the Bank, or the one save
    /// each link points at), not every game, so its badges and its card say so straight away.
    /// </summary>
    public async Task RefreshAsync(ulong tracker, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entry = store.Entries().FirstOrDefault(e => e.Tracker == tracker);
            var home = Entity(tracker);
            var now = DateTimeOffset.UtcNow;
            var fresh = new List<HomeLinkStatus>();
            foreach (var link in store.Links().Where(l => l.Tracker == tracker))
            {
                HomeGameSlot? slot = null;
                try { slot = await FindCopyAsync(link, cancellationToken).ConfigureAwait(false); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    AppLog.Warn("home", $"{link.GameLabel} could not be read for {Name(tracker)}: {error.Message}");
                }
                var status = StatusOf(link, entry, slot, home, now);
                store.SaveLink(status.Link);
                fresh.Add(status);
            }
            Publish([.. Statuses.Where(s => s.Link.Tracker != tracker), .. fresh]);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The next check works it out: a refresh never stops what it follows.
            AppLog.Warn("home", $"{Name(tracker)}'s sync could not be refreshed: {error.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The links no identity check can make: a Pokémon PKForge converted from a linked one, or
    /// from HOME's own copy (out of HOME into the Bank, then back to Emerald), which a conversion
    /// gave a new identity. Its trail of identities (<see cref="IdentityTrails"/>, and Pokémon
    /// History's records when that is on) leads to the HOME Pokémon. When the Pokémon moved rather
    /// than was copied, the link it left behind (its copy no longer found) goes with it.
    /// </summary>
    private IEnumerable<HomeLinkCandidate> Trails(IReadOnlyList<HomeLink> links, IReadOnlyList<HomeGameSlot> slots,
        Dictionary<ulong, (HomeEntryInfo Info, HomeEntity? Entity)> homes, DateTimeOffset now, PokemonHistoryIndex? history)
    {
        var trackerOf = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var link in links) trackerOf.TryAdd(link.Soul, link.Tracker);
        foreach (var (tracker, home) in homes)
            if (HomeTracking.GameCopy(home.Entity!) is { } copy && HomeTracking.TrackedSoulOf(copy.Data, copy.Format) is { } soul)
                trackerOf.TryAdd(soul, tracker);
        var trail = IdentityTrails.Shared;
        var found = new List<HomeLinkCandidate>();
        foreach (var slot in slots)
        {
            var group = new HashSet<string>(trail.Group(slot.Soul), StringComparer.Ordinal);
            if (history?.Find([slot.Soul]) is { } record) group.UnionWith(record.Souls);
            if (group.Count < 2) continue;
            var tracked = group.Where(s => s != slot.Soul).Select(s => trackerOf.TryGetValue(s, out var t) ? t : (ulong?)null)
                .FirstOrDefault(t => t is not null);
            if (tracked is not { } tracker || !homes.TryGetValue(tracker, out var home)) continue;
            found.Add(new(new HomeLink(tracker, slot.DocumentId, slot.GameLabel, slot.Soul, slot.Box, slot.Slot, HomeMatchKind.Followed, now,
                Baseline: HomeTracking.BaselineOf(slot.Data, slot.Format), HomeAtLink: HomeTracking.HomeBaselineOf(home.Entity!))));
        }
        return found;
    }

    /// <summary>
    /// With Pokémon History on, HOME's copy joins the Pokémon's history as the copy it had in
    /// HOME's game format (unless history already holds one): when it later goes back up to that
    /// format, it gets back what HOME had (its tracker, met data, ribbons, marks) with its play
    /// since on top, not a fresh conversion of the older game's copy.
    /// </summary>
    /// <summary>Pokémon History read once for a whole check (null when it is off or cannot be read).</summary>
    private static PokemonHistoryIndex? HistoryIndex(IPokemonHistoryStore? history)
    {
        if (history is null) return null;
        try { return new PokemonHistoryIndex(history.All()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("home", $"Pokémon History could not be read for the HOME check: {error.Message}");
            return null;
        }
    }

    private static void RememberHomeCopy(IPokemonHistoryStore? history, PokemonHistoryIndex? index, HomeEntity home, string gameSoul)
    {
        if (history is null || index is null || HomeTracking.GameCopy(home) is not { } copy || HomeTracking.TrackedSoulOf(copy.Data, copy.Format) is not { } homeSoul) return;
        try
        {
            string[] souls = [homeSoul, gameSoul];
            // Already kept (every check after the first): nothing is written.
            if (index.Find(souls) is { } known && known.DepartureFor(copy.Format) is not null && souls.All(known.Souls.Contains)) return;
            var saved = history.Update(souls, record =>
            {
                var current = record ?? PokemonHistoryRecord.Start(souls, home.Pokemon.Species);
                current = current with { Souls = [.. current.Souls.Concat(souls).Distinct(StringComparer.Ordinal)] };
                return current.DepartureFor(copy.Format) is not null
                    ? current
                    : current with { Departures = [.. current.Departures, HistoryCopy.Of(copy.Format, "Pokémon HOME", DateTimeOffset.Now, copy.Data)] };
            });
            index.Put(saved);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("home", $"HOME's copy could not join the Pokémon's history: {error.Message}");
        }
    }

    // ── Not in HOME yet ──────────────────────────────────────────────────────

    /// <summary>
    /// The game Pokémon the last check found no HOME Pokémon for: new catches, or ones never
    /// transferred. Those the player left out of the list are not in it.
    /// </summary>
    public IReadOnlyList<HomeMissing> NotInHome
    {
        get
        {
            if (_missing is null)
            {
                var path = Path.Combine(store.Root, MissingFile);
                try
                {
                    _missing = File.Exists(path) ? JsonSerializer.Deserialize<List<HomeMissing>>(File.ReadAllText(path), Json) ?? [] : [];
                }
                catch (Exception error) when (error is JsonException or IOException)
                {
                    _missing = [];
                }
            }
            var leftOut = LeftOut();
            return [.. _missing.Where(m => !leftOut.Contains(m.Key))];
        }
    }

    /// <summary>Leaves a Pokémon out of the Not in HOME list for good (it is not meant for HOME).</summary>
    public void LeaveOut(HomeMissing missing)
    {
        var keys = LeftOut();
        keys.Add(missing.Key);
        Preferences.Default.Set(LeftOutKey, string.Join("\n", keys));
        Changed?.Invoke();
    }

    private static HashSet<string> LeftOut() =>
        Preferences.Default.Get(LeftOutKey, "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    private HomeMissing? Missing(HomeGameSlot slot) =>
        engine.TryDescribeEntity(slot.Data, slot.GameLabel, slot.Format) is { } info
            ? new HomeMissing(slot.DocumentId, slot.GameLabel, slot.Box, slot.Slot, slot.Soul,
                info.Species, info.Form, info.Shiny, info.Nickname, info.Level, info.Generation)
            : null;

    private void SaveMissing(IReadOnlyList<HomeMissing> missing)
    {
        _missing = missing;
        try
        {
            Directory.CreateDirectory(store.Root);
            AtomicFile.WriteText(Path.Combine(store.Root, MissingFile), JsonSerializer.Serialize(missing, Json));
        }
        catch (IOException error)
        {
            AppLog.Warn("home", $"The Not in HOME list could not be kept: {error.Message}");
        }
    }

    private IReadOnlyList<HomeLinkStatus> Publish(IReadOnlyList<HomeLinkStatus> statuses)
    {
        _statuses = statuses;
        try
        {
            Directory.CreateDirectory(store.Root);
            AtomicFile.WriteText(Path.Combine(store.Root, StatusFile), JsonSerializer.Serialize(statuses, Json));
        }
        catch (IOException error)
        {
            AppLog.Warn("home", $"The HOME check could not be kept: {error.Message}");
        }
        MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
        return statuses;
    }

    /// <summary>A Home notice, once per new set of changes: null when there is nothing new to say.</summary>
    public string? TakeNotice()
    {
        var changed = Statuses.Where(s => s.State is HomeLinkState.ChangedInGame or HomeLinkState.HomeAhead or HomeLinkState.Diverged).ToArray();
        if (changed.Length == 0) return null;
        var signature = string.Join(";", changed.Select(s => $"{s.Link.Key}:{s.State}:{s.Changes.Count}:{s.HomeSide.Count}").Order(StringComparer.Ordinal));
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(signature)))[..16];
        if (Preferences.Default.Get(SeenKey, "") == hash) return null;
        Preferences.Default.Set(SeenKey, hash);
        var behindHome = changed.Count(s => s.State == HomeLinkState.ChangedInGame);
        var behindGame = changed.Count(s => s.State == HomeLinkState.HomeAhead);
        var both = changed.Count(s => s.State == HomeLinkState.Diverged);
        var parts = new List<string>();
        if (behindHome > 0) parts.Add($"{behindHome} HOME {(behindHome == 1 ? "copy is" : "copies are")} behind {(behindHome == 1 ? "its game" : "their games")}");
        if (behindGame > 0) parts.Add($"{behindGame} game {(behindGame == 1 ? "copy is" : "copies are")} behind HOME");
        if (both > 0) parts.Add($"{both} changed on both sides");
        return string.Join(", ", parts) + ". See HOME on Home.";
    }

    public string Name(ulong tracker) =>
        store.Entries().FirstOrDefault(e => e.Tracker == tracker) is { } entry ? entry.Nickname : HomeTracker.Key(tracker);

    // ── Copies and links ─────────────────────────────────────────────────────

    /// <summary>Copies a HOME Pokémon into a game (previewed and confirmed by the caller) and links the copy.</summary>
    public async Task<TransferOutcome> CopyToGameAsync(HomeEntryInfo entry, DetectedSave target, CancellationToken cancellationToken = default)
    {
        if (Entity(entry.Tracker) is not { } home || CopyFor(home, target) is not { } copy)
            return new TransferOutcome(false, "PKForge's copy of this HOME Pokémon could not be read.");
        var outcome = await transfer.SendToGameAsync(copy.Data, copy.Nickname, target, cancellationToken, copy.Format).ConfigureAwait(false);
        if (!outcome.Success || outcome.Box < 0) return outcome;
        using var session = await transfer.OpenGameAsync(target, cancellationToken).ConfigureAwait(false);
        var landed = session.ExportSlot(outcome.Box, outcome.Slot);
        if (HomeTracking.TrackedSoulOf(landed.Data, landed.Format) is { } soul)
            store.SaveLink(new HomeLink(entry.Tracker, target.DocumentId, target.GameLabel, soul, outcome.Box, outcome.Slot,
                HomeMatchKind.Copied, DateTimeOffset.UtcNow, Baseline: HomeTracking.BaselineOf(landed.Data, landed.Format),
                HomeAtLink: HomeTracking.HomeBaselineOf(home)));
        await RefreshAsync(entry.Tracker, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>A transfer preview of the HOME Pokémon going into <paramref name="target"/>.</summary>
    public async Task<TransferPreviewOutcome?> PreviewCopyAsync(HomeEntryInfo entry, DetectedSave target, CancellationToken cancellationToken = default) =>
        Entity(entry.Tracker) is { } home && CopyFor(home, target) is { } copy
            ? await transfer.PreviewAsync(copy.Data, copy.Nickname, target, cancellationToken, copy.Format).ConfigureAwait(false)
            : null;

    /// <summary>What HOME sends <paramref name="target"/>: a Switch game gets HOME's own data for that
    /// game (Let's Go its awakening values, size and Let's Go moves), any other game HOME's first copy.</summary>
    private static HomeGameCopy? CopyFor(HomeEntity home, DetectedSave target) =>
        HomeTracking.GameCopy(home, ShelfFilter.SwitchFormatOf(target.Generation, target.GameLabel));

    /// <summary>Copies a HOME Pokémon into the Bank and links it, keeping HOME's record beside it
    /// (<see cref="IBankService.HomeRecord"/>). Null when it could not be read.</summary>
    public BankEntry? CopyToBank(HomeEntryInfo entry)
    {
        if (Entity(entry.Tracker) is not { } home || HomeTracking.GameCopy(home) is not { } copy) return null;
        if (engine.TryDescribeEntity(copy.Data, "HOME", copy.Format) is not { } info) return null;
        var added = bank.Add(copy.Data, info);
        // HOME's whole record goes with it: each Switch game it is sent to gets HOME's data for that game.
        if (store.Record(entry.Tracker) is { } record)
        {
            try { bank.KeepHomeRecord(added.Id, record); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                AppLog.Warn("home", $"{entry.Nickname}'s HOME record could not be kept with it: {error.Message}");
            }
        }
        if (HomeTracking.TrackedSoulOf(copy.Data, copy.Format) is { } soul)
            store.SaveLink(new HomeLink(entry.Tracker, HomeLink.BankDocument, "Bank", soul, added.Box, added.Slot,
                HomeMatchKind.Copied, DateTimeOffset.UtcNow, Baseline: HomeTracking.BaselineOf(copy.Data, copy.Format),
                HomeAtLink: HomeTracking.HomeBaselineOf(home)));
        _ = RefreshAsync(entry.Tracker);
        return added;
    }

    /// <summary>
    /// Throws away what the game copy did since HOME, in its own slot (a save keeps a restore point
    /// first; the Bank's entry is replaced): HOME's Pokémon overwrites it, transferred backwards
    /// into an older game with the game copy's met data kept. Returns what to tell the player.
    /// </summary>
    public async Task<(bool Success, string Message)> DiscardChangesAsync(HomeLink link, CancellationToken cancellationToken = default)
    {
        if (Entity(link.Tracker) is not { } home) return (false, "PKForge's copy of this HOME Pokémon could not be read.");
        if (await FindCopyAsync(link, cancellationToken).ConfigureAwait(false) is not { } game)
            return (false, $"{Name(link.Tracker)} is not in {link.GameLabel} any more.");
        if (HomeTracking.RestoredCopy(home, game.Data, game.Format, out var refusal) is not { } copy) return (false, refusal!);
        var (success, message) = await UpdateGameFromHomeAsync(link, copy, game, cancellationToken).ConfigureAwait(false);
        return success ? (true, $"{Name(link.Tracker)} in {link.GameLabel} is back to HOME's copy.") : (false, message);
    }

    public void Confirm(HomeLink link)
    {
        store.SaveLink(link with { Confirmed = true });
    }

    public void Unlink(HomeLink link)
    {
        store.RemoveLink(link);
        _statuses = Statuses.Where(s => s.Link.Key != link.Key).ToList();
        Changed?.Invoke();
    }

    /// <summary>Links a game Pokémon to a HOME Pokémon by hand (the player's word).</summary>
    public void LinkManually(HomeEntryInfo entry, HomeGameSlot slot)
    {
        store.SaveLink(new HomeLink(entry.Tracker, slot.DocumentId, slot.GameLabel, slot.Soul, slot.Box, slot.Slot,
            HomeMatchKind.Manual, DateTimeOffset.UtcNow, Baseline: HomeTracking.BaselineOf(slot.Data, slot.Format),
            HomeAtLink: Entity(entry.Tracker) is { } home ? HomeTracking.HomeBaselineOf(home) : null));
    }

    /// <summary>The game copy a link points at, read fresh; null when it is not in its save any more.</summary>
    public async Task<HomeGameSlot?> FindCopyAsync(HomeLink link, CancellationToken cancellationToken = default)
    {
        if (link.DocumentId == HomeLink.BankDocument)
        {
            foreach (var entry in bank.GetAll())
            {
                var data = bank.GetData(entry.Id);
                if (HomeTracking.TrackedSoulOf(data, entry.Info.Format) == link.Soul)
                    return new(HomeLink.BankDocument, "Bank", entry.Box, entry.Slot, data, entry.Info.Format, link.Soul);
            }
            return null;
        }
        if (Games().FirstOrDefault(s => s.DocumentId == link.DocumentId) is not { } save) return null;
        using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
        foreach (var slot in session.Snapshot.Slots.Where(s => s.Species is > 0 && !s.IsEgg))
        {
            var export = session.ExportSlot(slot.Box, slot.Slot);
            if (HomeTracking.TrackedSoulOf(export.Data, export.Format) == link.Soul)
                return new(save.DocumentId, save.GameLabel, slot.Box, slot.Slot, export.Data, export.Format, link.Soul);
        }
        return null;
    }

    /// <summary>
    /// The game copies of <paramref name="links"/>, read fresh: each save they are in is opened once
    /// (the Bank read in place), so many links cost no more than the saves behind them. A copy not in
    /// its save any more is left out.
    /// </summary>
    public Task<IReadOnlyDictionary<(string Document, string Soul), HomeGameSlot>> ReadCopiesAsync(
        IEnumerable<HomeLink> links, IProgress<HomeProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ReadCopiesAsync(links.Select(l => (l.DocumentId, l.Soul)), progress, cancellationToken);

    /// <summary>The Pokémon with these identities in these saves (or the Bank), each save opened once.</summary>
    public async Task<IReadOnlyDictionary<(string Document, string Soul), HomeGameSlot>> ReadCopiesAsync(
        IEnumerable<(string DocumentId, string Soul)> pokemon, IProgress<HomeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var wanted = pokemon.ToHashSet();
        var documents = wanted.Select(w => w.DocumentId).ToHashSet();
        var found = new Dictionary<(string, string), HomeGameSlot>();
        var games = Games().Where(s => documents.Contains(s.DocumentId)).ToList();
        for (var i = 0; i < games.Count; i++)
        {
            var save = games[i];
            progress?.Report(new($"Reading {save.GameLabel} ({i + 1} of {games.Count})", 0.8 * i / Math.Max(1, games.Count)));
            try
            {
                using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
                foreach (var slot in session.Snapshot.Slots.Where(s => s.Species is > 0 && !s.IsEgg))
                {
                    var export = session.ExportSlot(slot.Box, slot.Slot);
                    if (HomeTracking.TrackedSoulOf(export.Data, export.Format) is { } soul && wanted.Contains((save.DocumentId, soul)))
                        found[(save.DocumentId, soul)] = new(save.DocumentId, save.GameLabel, slot.Box, slot.Slot, export.Data, export.Format, soul);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AppLog.Warn("home", $"{save.GameLabel} could not be read for HOME's boxes: {error.Message}");
            }
        }
        if (documents.Contains(HomeLink.BankDocument))
        {
            progress?.Report(new("Reading the Bank", 0.8));
            foreach (var entry in bank.GetAll())
            {
                var data = bank.GetData(entry.Id);
                if (HomeTracking.TrackedSoulOf(data, entry.Info.Format) is { } soul && wanted.Contains((HomeLink.BankDocument, soul)))
                    found[(HomeLink.BankDocument, soul)] = new(HomeLink.BankDocument, "Bank", entry.Box, entry.Slot, data, entry.Info.Format, soul);
            }
        }
        return found;
    }

    /// <summary>The Switch saves an updated copy for HOME can go into; with <paramref name="format"/>,
    /// only those holding that format ("PK9": Scarlet/Violet saves).</summary>
    public async Task<IReadOnlyList<DetectedSave>> HomeGamesAsync(CancellationToken cancellationToken = default) =>
        await HomeGamesAsync(null, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<DetectedSave>> HomeGamesAsync(string? format, CancellationToken cancellationToken = default)
    {
        var found = new List<DetectedSave>();
        // Never a Cobblemon save: HOME takes nothing from Cobblemon.
        foreach (var save in Games().Where(s => s.Generation >= 7 && !CobblemonSaveStore.IsEntry(s.DocumentId)))
        {
            try
            {
                using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
                if (HomeTracking.IsHomeGame(session) && (format is null || HomeTracking.FormatOf(session) == format)) found.Add(save);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AppLog.Warn("home", $"{save.GameLabel} could not be opened: {error.Message}");
            }
        }
        return found;
    }

    /// <summary>
    /// Builds the updated copy of a linked Pokémon for <paramref name="target"/> (a Switch save):
    /// the bytes and format to preview and send, or a refusal.
    /// </summary>
    public async Task<(HomeGameCopy? Copy, IReadOnlyList<string> Notes, string? Refusal)> BuildUpdateAsync(
        HomeLink link, DetectedSave target, CancellationToken cancellationToken = default)
    {
        if (Entity(link.Tracker) is not { } home) return (null, [], "PKForge's copy of this HOME Pokémon could not be read.");
        if (await FindCopyAsync(link, cancellationToken).ConfigureAwait(false) is not { } game)
            return (null, [], $"{Name(link.Tracker)} is not in {link.GameLabel} any more.");
        using var session = await transfer.OpenGameAsync(target, cancellationToken).ConfigureAwait(false);
        var copy = HomeTracking.UpdatedCopy(home, game.Data, game.Format, session, out var notes, out var refusal);
        return (copy, notes, refusal);
    }

    /// <summary>Sends a built update into its Switch save and marks the link as waiting for HOME.</summary>
    public async Task<TransferOutcome> SendUpdateAsync(HomeLink link, HomeGameCopy copy, DetectedSave target, CancellationToken cancellationToken = default)
    {
        var outcome = await transfer.SendToGameAsync(copy.Data, copy.Nickname, target, cancellationToken, copy.Format).ConfigureAwait(false);
        if (outcome.Success && store.Entries().FirstOrDefault(e => e.Tracker == link.Tracker) is { } entry)
        {
            store.SaveLink(link with { UpdateHash = entry.Hash });
            await RefreshAsync(link.Tracker, cancellationToken).ConfigureAwait(false);
        }
        return outcome;
    }

    /// <summary>
    /// Marks a Changed in game Pokémon's updated copy as sent some other way than a save (a LAN trade into
    /// Sword/Shield), as <see cref="SendUpdateAsync"/> does once its save is written: it now waits for HOME.
    /// </summary>
    public async Task MarkUpdateSentAsync(ulong tracker, CancellationToken cancellationToken = default)
    {
        if (Statuses.FirstOrDefault(s => s.Link.Tracker == tracker && s.State == HomeLinkState.ChangedInGame)?.Link is not { } link) return;
        if (store.Entries().FirstOrDefault(e => e.Tracker == tracker) is not { } entry) return;
        store.SaveLink(link with { UpdateHash = entry.Hash });
        await RefreshAsync(tracker, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What updating the game copy from HOME would bring and leave out, without writing anything.</summary>
    public async Task<(HomeGameCopy? Copy, HomeGameSlot? Game, IReadOnlyList<string> Applied, IReadOnlyList<string> LeftOut, string? Refusal)>
        PreviewGameUpdateAsync(HomeLink link, CancellationToken cancellationToken = default)
    {
        if (Entity(link.Tracker) is not { } home) return (null, null, [], [], "PKForge's copy of this HOME Pokémon could not be read.");
        if (await FindCopyAsync(link, cancellationToken).ConfigureAwait(false) is not { } game)
            return (null, null, [], [], $"{Name(link.Tracker)} is not in {link.GameLabel} any more.");
        var copy = HomeTracking.RefreshedGameCopy(home, game.Data, game.Format, out var applied, out var leftOut, out var refusal);
        return (copy, game, applied, leftOut, refusal);
    }

    /// <summary>
    /// Puts HOME's newer data into the game copy, in its own slot: a save goes through the safe
    /// writer (restore point first), the Bank replaces the entry. The link then starts afresh
    /// from both copies as they are now. Returns what to tell the player.
    /// </summary>
    public async Task<(bool Success, string Message)> UpdateGameFromHomeAsync(HomeLink link, HomeGameCopy copy, HomeGameSlot game,
        CancellationToken cancellationToken = default)
    {
        var name = Name(link.Tracker);
        if (link.DocumentId == HomeLink.BankDocument)
        {
            var entry = bank.GetAll().FirstOrDefault(e => e.Box == game.Box && e.Slot == game.Slot);
            if (entry is null || HomeTracking.TrackedSoulOf(bank.GetData(entry.Id), entry.Info.Format) != link.Soul)
                return (false, $"{name} moved in the Bank: check again first.");
            if (engine.TryDescribeEntity(copy.Data, entry.Info.SourceName, copy.Format) is not { } info)
                return (false, "The updated copy could not be read back.");
            bank.Replace(entry.Id, copy.Data, info);
        }
        else
        {
            if (Games().FirstOrDefault(s => s.DocumentId == link.DocumentId) is not { } save)
                return (false, $"{link.GameLabel} is not on Home any more.");
            using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
            var snapshot = session.Snapshot;
            var here = session.ExportSlot(game.Box, game.Slot);
            if (HomeTracking.TrackedSoulOf(here.Data, here.Format) != link.Soul)
                return (false, $"{name} moved in {save.GameLabel}: check again first.");
            // In its own slot: a party member is rewritten where it is, never added to the party.
            if (!HomeTracking.WriteInPlace(session, game.Box, game.Slot, copy, out var refusal))
                return (false, refusal ?? $"{save.GameLabel} would not take the updated {name}.");
            await transfer.WriteGameAsync(save, snapshot, session, $"Updated {name} from HOME", cancellationToken).ConfigureAwait(false);
        }
        if (Entity(link.Tracker) is { } home)
            store.SaveLink(link with
            {
                Soul = HomeTracking.TrackedSoulOf(copy.Data, copy.Format) ?? link.Soul,
                Baseline = HomeTracking.BaselineOf(copy.Data, copy.Format),
                HomeAtLink = HomeTracking.HomeBaselineOf(home),
            });
        AppLog.Info("home", $"Updated {name} in {link.GameLabel} from HOME");
        await RefreshAsync(link.Tracker, cancellationToken).ConfigureAwait(false);
        return (true, $"{name} in {link.GameLabel} is up to date with HOME.");
    }

    /// <summary>
    /// Merges HOME's newer data into the copy a link points at (a game's or the Bank's), as
    /// <see cref="PreviewGameUpdateAsync"/> shows it and <see cref="UpdateGameFromHomeAsync"/>
    /// writes it: the copy keeps what only it has (met date and place, PID, held item, ball).
    /// For a move that asks nothing (the storage screen's HOME → Bank drag). Returns what to tell the player.
    /// </summary>
    public async Task<(bool Success, string Message)> MergeFromHomeAsync(HomeLink link, CancellationToken cancellationToken = default)
    {
        var (copy, game, applied, _, refusal) = await PreviewGameUpdateAsync(link, cancellationToken).ConfigureAwait(false);
        if (copy is null || game is null) return (false, refusal ?? $"{Name(link.Tracker)} could not be updated from HOME.");
        var (success, message) = await UpdateGameFromHomeAsync(link, copy, game, cancellationToken).ConfigureAwait(false);
        return success && applied.Count > 0 ? (true, $"{message} It took HOME's {string.Join(", ", applied)}.") : (success, message);
    }

    public void Forget(ulong tracker)
    {
        store.Forget(tracker);
        _statuses = Statuses.Where(s => s.Link.Tracker != tracker).ToList();
        Changed?.Invoke();
    }
}

/// <summary>Where a HOME task is: what it is doing now, and 0–1 of the way.</summary>
public sealed record HomeProgress(string Text, double Fraction);
