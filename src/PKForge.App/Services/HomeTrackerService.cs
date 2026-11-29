using System.Text.Json;
using PKForge.App.ViewModels;
using PKForge.Domain;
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
    /// Reads every HOME file in the dump folder and its box folders. A dump folder keeps files of
    /// Pokémon since moved out of HOME, so it never marks anything gone: only a whole read off the
    /// Switch can. Returns (read, new or changed, unreadable).
    /// </summary>
    public async Task<(int Read, int Changed, int Unreadable)> ImportDumpFolderAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var tree = Preferences.Default.Get(DumpTreeKey, "");
        if (tree.Length == 0) throw new InvalidOperationException("Link the HOME dump folder first.");
        if (files is not IFolderTreeAccess access) throw new NotSupportedException("This device cannot read a whole folder.");
        var listing = await access.ListTreeAsync(tree, cancellationToken).ConfigureAwait(false);
        var dumps = listing.Where(f => HomeTracker.IsDumpFile(f.Path)).ToArray();
        var read = new List<(HomeEntryInfo, byte[])>();
        var unreadable = 0;
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < dumps.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i % 20 == 0) progress?.Report($"Reading HOME dumps · {i}/{dumps.Length}");
            var path = dumps[i].Path;
            var bytes = await access.ReadAsync(tree, path, cancellationToken).ConfigureAwait(false);
            if (HomeEntity.Read(bytes) is not { Tracker: not 0 } home) { unreadable++; continue; }
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var box = parts.Length > 1 ? HomeTracker.BoxFromFolder(parts[^2]) : null;
            read.Add((home.Describe(box, null, HomeSource.Dump, now), home.Decrypted));
        }
        var changed = await Task.Run(() => store.Import(read, wholeHome: false), cancellationToken).ConfigureAwait(false);
        AppLog.Info("home", $"Imported {read.Count} HOME dumps ({changed} new or changed, {unreadable} unreadable)");
        return (read.Count, changed, unreadable);
    }

    /// <summary>
    /// Reads HOME's boxes off the Switch (sys-botbase over Wi-Fi), with their exact places. A read
    /// of every box also marks the HOME Pokémon that are no longer there. Returns (read, new or changed).
    /// </summary>
    public async Task<(int Read, int Changed, string HomeVersion)> ReadSwitchAsync(string host, int firstBox, int lastBox,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        SwitchHost = host;
        await using var client = new SysBotbaseClient();
        progress?.Report($"Connecting to {host}…");
        await client.ConnectAsync(host, cancellationToken: cancellationToken).ConfigureAwait(false);
        var read = new List<(HomeEntryInfo, byte[])>();
        var now = DateTimeOffset.UtcNow;
        for (var box = firstBox; box <= lastBox; box++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Reading HOME box {box + 1} of {lastBox + 1}…");
            var data = await client.ReadBoxAsync(box, cancellationToken).ConfigureAwait(false);
            for (var slot = 0; slot < HomeOffsets.SlotsPerBox; slot++)
            {
                var record = data.AsSpan(slot * HomeOffsets.SlotSize, HomeOffsets.SlotSize);
                if (HomeEntity.Read(record) is { Tracker: not 0 } home)
                    read.Add((home.Describe(box, slot, HomeSource.Switch, now), home.Decrypted));
            }
        }
        var whole = firstBox == 0 && lastBox == HomeOffsets.BoxCount - 1;
        var changed = await Task.Run(() => store.Import(read, whole), cancellationToken).ConfigureAwait(false);
        AppLog.Info("home", $"Read {read.Count} Pokémon off HOME {client.HomeVersion} (boxes {firstBox + 1}-{lastBox + 1}, {changed} new or changed)");
        return (read.Count, changed, client.HomeVersion);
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
    private static IReadOnlyList<DetectedSave> Games() =>
        IPlatformApplication.Current?.Services.GetService<SavePickerViewModel>()?.Saves.Where(s => !s.IsCopy).ToArray() ?? [];

    /// <summary>Every Pokémon in the shelf's games and the Bank, read fresh.</summary>
    public async Task<IReadOnlyList<HomeGameSlot>> ReadGamesAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var slots = new List<HomeGameSlot>();
        var games = Games();
        for (var i = 0; i < games.Count; i++)
        {
            var save = games[i];
            progress?.Report($"Checking {save.GameLabel} ({i + 1}/{games.Count})…");
            try
            {
                using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
                foreach (var slot in session.Snapshot.Slots.Where(s => s.Species is > 0 && !s.IsEgg))
                {
                    var export = session.ExportSlot(slot.Box, slot.Slot);
                    if (HomeTracking.SoulOf(export.Data, export.Format) is { } soul)
                        slots.Add(new(save.DocumentId, save.GameLabel, slot.Box, slot.Slot, export.Data, export.Format, soul));
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AppLog.Warn("home", $"{save.GameLabel} could not be read for the HOME check: {error.Message}");
            }
        }
        progress?.Report("Checking the Bank…");
        foreach (var entry in bank.GetAll())
        {
            var data = bank.GetData(entry.Id);
            if (HomeTracking.SoulOf(data, entry.Info.Format) is { } soul)
                slots.Add(new(HomeLink.BankDocument, "Bank", entry.Box, entry.Slot, data, entry.Info.Format, soul));
        }
        return slots;
    }

    /// <summary>
    /// Reads the games, finds the HOME Pokémon among them (new links are made for exact matches
    /// and offered for likely ones), and works out every link's state. Returns the statuses.
    /// </summary>
    public async Task<IReadOnlyList<HomeLinkStatus>> CheckAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = store.Entries();
            if (entries.Count == 0) return Publish([]);
            var slots = await ReadGamesAsync(progress, cancellationToken).ConfigureAwait(false);
            progress?.Report("Comparing with HOME…");
            var statuses = await Task.Run(() => Compare(entries, slots), cancellationToken).ConfigureAwait(false);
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

    private List<HomeLinkStatus> Compare(IReadOnlyList<HomeEntryInfo> entries, IReadOnlyList<HomeGameSlot> slots)
    {
        var now = DateTimeOffset.UtcNow;
        var homes = entries.Select(e => (Info: e, Entity: Entity(e.Tracker))).Where(h => h.Entity is not null).ToList();
        var bySoul = slots.GroupBy(s => (s.DocumentId, s.Soul)).ToDictionary(g => g.Key, g => g.First());

        // New links: every game Pokémon that is a HOME Pokémon and not linked yet in its save.
        var links = store.Links().ToList();
        var linked = links.Select(l => l.Key).ToHashSet(StringComparer.Ordinal);
        var matches = HomeTracking.FindMatches([.. homes.Select(h => h.Entity!)], [.. slots.Select(s => (s.Data, s.Format))]);
        // A Gen 1–2 likely match is only offered when it is the only one in its save: two Pidgey
        // of one trainer cannot be told apart, and the player links the right one by hand.
        var ambiguous = matches.Where(m => m.Kind == HomeMatchKind.Likely)
            .GroupBy(m => (m.Home, slots[m.Slot].DocumentId)).Where(g => g.Count() > 1)
            .SelectMany(g => g).ToHashSet();
        foreach (var (h, i, kind) in matches.Where(m => !ambiguous.Contains(m)))
        {
            var info = homes[h].Info;
            var slot = slots[i];
            var key = $"{HomeTracker.Key(info.Tracker)}|{slot.DocumentId}";
            if (!linked.Add(key)) continue;
            links.Add(new HomeLink(info.Tracker, slot.DocumentId, slot.GameLabel, slot.Soul, slot.Box, slot.Slot, kind, now,
                Confirmed: kind != HomeMatchKind.Likely, Baseline: HomeTracking.BaselineOf(slot.Data, slot.Format),
                HomeAtLink: HomeTracking.HomeBaselineOf(homes[h].Entity!)));
        }

        var statuses = new List<HomeLinkStatus>();
        var updated = new List<HomeLink>();
        var byTracker = homes.ToDictionary(h => h.Info.Tracker);
        foreach (var link in links)
        {
            var entry = entries.FirstOrDefault(e => e.Tracker == link.Tracker);
            bySoul.TryGetValue((link.DocumentId, link.Soul), out var slot);
            var current = slot is null ? link : link with { Box = slot.Box, Slot = slot.Slot, GameLabel = slot.GameLabel };
            IReadOnlyList<HomeChange> changes = [];
            IReadOnlyList<HomeChange> homeChanges = [];
            if (slot is not null && byTracker.TryGetValue(link.Tracker, out var home))
            {
                changes = HomeTracking.Changes(home.Entity!, slot.Data, slot.Format, link.Baseline);
                homeChanges = HomeTracking.HomeChanges(home.Entity!, slot.Data, slot.Format, link.HomeAtLink);
                // A link from before HOME's own changes were followed starts following them now.
                current = current with { HomeAtLink = current.HomeAtLink ?? HomeTracking.HomeBaselineOf(home.Entity!) };
            }
            // A built update that HOME's copy now differs from is no longer waited on.
            if (current.UpdateHash is { } waiting && entry is not null && waiting != entry.Hash) current = current with { UpdateHash = null };
            updated.Add(current);
            statuses.Add(new(current, HomeTracker.StateOf(current, entry, slot is not null, changes.Count, homeChanges.Count), changes, now, homeChanges));
        }
        store.UpdateLinks(_ => updated);
        return statuses;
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
        if (Entity(entry.Tracker) is not { } home || HomeTracking.GameCopy(home) is not { } copy)
            return new TransferOutcome(false, "PKForge's copy of this HOME Pokémon could not be read.");
        var outcome = await transfer.SendToGameAsync(copy.Data, copy.Nickname, target, cancellationToken, copy.Format).ConfigureAwait(false);
        if (!outcome.Success || outcome.Box < 0) return outcome;
        using var session = await transfer.OpenGameAsync(target, cancellationToken).ConfigureAwait(false);
        var landed = session.ExportSlot(outcome.Box, outcome.Slot);
        if (HomeTracking.SoulOf(landed.Data, landed.Format) is { } soul)
            store.SaveLink(new HomeLink(entry.Tracker, target.DocumentId, target.GameLabel, soul, outcome.Box, outcome.Slot,
                HomeMatchKind.Copied, DateTimeOffset.UtcNow, Baseline: HomeTracking.BaselineOf(landed.Data, landed.Format),
                HomeAtLink: HomeTracking.HomeBaselineOf(home)));
        return outcome;
    }

    /// <summary>A transfer preview of the HOME Pokémon going into <paramref name="target"/>.</summary>
    public async Task<TransferPreviewOutcome?> PreviewCopyAsync(HomeEntryInfo entry, DetectedSave target, CancellationToken cancellationToken = default) =>
        Entity(entry.Tracker) is { } home && HomeTracking.GameCopy(home) is { } copy
            ? await transfer.PreviewAsync(copy.Data, copy.Nickname, target, cancellationToken, copy.Format).ConfigureAwait(false)
            : null;

    /// <summary>Copies a HOME Pokémon into the Bank and links it. Null when it could not be read.</summary>
    public BankEntry? CopyToBank(HomeEntryInfo entry)
    {
        if (Entity(entry.Tracker) is not { } home || HomeTracking.GameCopy(home) is not { } copy) return null;
        if (engine.TryDescribeEntity(copy.Data, "HOME", copy.Format) is not { } info) return null;
        var added = bank.Add(copy.Data, info);
        if (HomeTracking.SoulOf(copy.Data, copy.Format) is { } soul)
            store.SaveLink(new HomeLink(entry.Tracker, HomeLink.BankDocument, "Bank", soul, added.Box, added.Slot,
                HomeMatchKind.Copied, DateTimeOffset.UtcNow, Baseline: HomeTracking.BaselineOf(copy.Data, copy.Format),
                HomeAtLink: HomeTracking.HomeBaselineOf(home)));
        return added;
    }

    public void Confirm(HomeLink link) => store.SaveLink(link with { Confirmed = true });

    public void Unlink(HomeLink link)
    {
        store.RemoveLink(link);
        _statuses = Statuses.Where(s => s.Link.Key != link.Key).ToList();
        Changed?.Invoke();
    }

    /// <summary>Links a game Pokémon to a HOME Pokémon by hand (the player's word).</summary>
    public void LinkManually(HomeEntryInfo entry, HomeGameSlot slot) =>
        store.SaveLink(new HomeLink(entry.Tracker, slot.DocumentId, slot.GameLabel, slot.Soul, slot.Box, slot.Slot,
            HomeMatchKind.Manual, DateTimeOffset.UtcNow, Baseline: HomeTracking.BaselineOf(slot.Data, slot.Format),
            HomeAtLink: Entity(entry.Tracker) is { } home ? HomeTracking.HomeBaselineOf(home) : null));

    /// <summary>The game copy a link points at, read fresh; null when it is not in its save any more.</summary>
    public async Task<HomeGameSlot?> FindCopyAsync(HomeLink link, CancellationToken cancellationToken = default)
    {
        if (link.DocumentId == HomeLink.BankDocument)
        {
            foreach (var entry in bank.GetAll())
            {
                var data = bank.GetData(entry.Id);
                if (HomeTracking.SoulOf(data, entry.Info.Format) == link.Soul)
                    return new(HomeLink.BankDocument, "Bank", entry.Box, entry.Slot, data, entry.Info.Format, link.Soul);
            }
            return null;
        }
        if (Games().FirstOrDefault(s => s.DocumentId == link.DocumentId) is not { } save) return null;
        using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
        foreach (var slot in session.Snapshot.Slots.Where(s => s.Species is > 0 && !s.IsEgg))
        {
            var export = session.ExportSlot(slot.Box, slot.Slot);
            if (HomeTracking.SoulOf(export.Data, export.Format) == link.Soul)
                return new(save.DocumentId, save.GameLabel, slot.Box, slot.Slot, export.Data, export.Format, link.Soul);
        }
        return null;
    }

    /// <summary>The Switch saves an updated copy for HOME can go into.</summary>
    public async Task<IReadOnlyList<DetectedSave>> HomeGamesAsync(CancellationToken cancellationToken = default)
    {
        var found = new List<DetectedSave>();
        foreach (var save in Games().Where(s => s.Generation >= 7))
        {
            try
            {
                using var session = await transfer.OpenGameAsync(save, cancellationToken).ConfigureAwait(false);
                if (HomeTracking.IsHomeGame(session)) found.Add(save);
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
            store.SaveLink(link with { UpdateHash = entry.Hash });
        return outcome;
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
            if (entry is null || HomeTracking.SoulOf(bank.GetData(entry.Id), entry.Info.Format) != link.Soul)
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
            if (HomeTracking.SoulOf(here.Data, here.Format) != link.Soul)
                return (false, $"{name} moved in {save.GameLabel}: check again first.");
            if (!TransferService.TryImport(session, game.Box, game.Slot, copy.Data, out var refusal, copy.Format))
                return (false, refusal ?? $"{save.GameLabel} would not take the updated {name}.");
            await transfer.WriteGameAsync(save, snapshot, session, $"Updated {name} from HOME", cancellationToken).ConfigureAwait(false);
        }
        if (Entity(link.Tracker) is { } home)
            store.SaveLink(link with
            {
                Baseline = HomeTracking.BaselineOf(copy.Data, copy.Format),
                HomeAtLink = HomeTracking.HomeBaselineOf(home),
            });
        AppLog.Info("home", $"Updated {name} in {link.GameLabel} from HOME");
        return (true, $"{name} in {link.GameLabel} is up to date with HOME.");
    }

    /// <summary>
    /// The Bank entry a link points at becomes HOME's copy, whole: nothing of the Bank's version
    /// is kept, and it keeps its place in the Bank. The link then starts afresh from both copies
    /// as they are now. Returns what to tell the player.
    /// </summary>
    public async Task<(bool Success, string Message)> OverwriteBankFromHomeAsync(HomeLink link, CancellationToken cancellationToken = default)
    {
        var name = Name(link.Tracker);
        if (link.DocumentId != HomeLink.BankDocument) return (false, "Only the Bank's copy is overwritten from HOME.");
        if (Entity(link.Tracker) is not { } home || HomeTracking.GameCopy(home) is not { } copy)
            return (false, "PKForge's copy of this HOME Pokémon could not be read.");
        if (await FindCopyAsync(link, cancellationToken).ConfigureAwait(false) is not { } found)
            return (false, $"{name} is not in the Bank any more.");
        var entry = bank.GetAll().FirstOrDefault(e => e.Box == found.Box && e.Slot == found.Slot);
        if (entry is null) return (false, $"{name} moved in the Bank: check again first.");
        if (engine.TryDescribeEntity(copy.Data, entry.Info.SourceName, copy.Format) is not { } info)
            return (false, "HOME's copy could not be read back.");
        bank.Replace(entry.Id, copy.Data, info);
        store.SaveLink(link with
        {
            Soul = HomeTracking.SoulOf(copy.Data, copy.Format) ?? link.Soul,
            Box = entry.Box,
            Slot = entry.Slot,
            Baseline = HomeTracking.BaselineOf(copy.Data, copy.Format),
            HomeAtLink = HomeTracking.HomeBaselineOf(home),
        });
        AppLog.Info("home", $"Overwrote the Bank's {name} with HOME's copy");
        return (true, $"{name} in the Bank is now HOME's copy.");
    }

    public void Forget(ulong tracker)
    {
        store.Forget(tracker);
        _statuses = Statuses.Where(s => s.Link.Tracker != tracker).ToList();
        Changed?.Invoke();
    }
}
