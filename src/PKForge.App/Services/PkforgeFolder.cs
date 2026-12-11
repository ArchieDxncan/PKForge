using System.Text.Json;
using PKForge.Domain;
using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>
/// The PKForge folder: a folder the player picks (Android SAF tree) kept as a two-way mirror of
/// PKForge's private data. PKForge keeps working on its private copy; this keeps the folder in
/// step on launch, on resume, ~3 s after any data write and on "Sync now". One sync at a time,
/// always off the UI thread; a failure is reported and never touches the private data.
/// </summary>
public sealed class PkforgeFolder
{
    private const string TreeKey = "pkforge-folder.tree";
    private const string NameKey = "pkforge-folder.name";
    private const string ReportKey = "pkforge-folder.report";
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(3);

    private readonly IServiceProvider _services;
    /// <summary>One mirror sync at a time, across the PKForge folder and Google Drive: both read and write the same private data.</summary>
    internal static SemaphoreSlim OneSyncAtATime { get; } = new(1, 1);
    private readonly Lock _gate = new();
    private CancellationTokenSource? _pending;
    private FileSystemWatcher? _watcher;
    private FileSystemWatcher? _folderWatcher;
    private string? _watchedFolder;
    private string? _worldsStamp;
    private static readonly TimeSpan LiveEvery = TimeSpan.FromSeconds(60);
    private volatile bool _syncing;
    private bool _started;

    public PkforgeFolder(IServiceProvider services) => _services = services;

    /// <summary>Raised (on any thread) when a sync starts or ends.</summary>
    public event Action? Changed;

    internal static string Root => FileSystem.AppDataDirectory;
    private static string StatePath => Path.Combine(Root, "mirror-state.json");
    public static RecentlyRemovedStore RecentlyRemoved { get; } = new(Path.Combine(Root, "mirror-removed"));

    public PickedFolder? Folder
    {
        get
        {
            var tree = Preferences.Default.Get(TreeKey, string.Empty);
            if (tree.Length == 0) return null;
            // SAF names a folder "primary:PKForge"; the player knows it as "PKForge".
            var name = Preferences.Default.Get(NameKey, "PKForge folder");
            return new PickedFolder(tree, name[(name.LastIndexOf(':') + 1)..] is { Length: > 0 } shown ? shown : name);
        }
    }

    public bool IsSyncing => _syncing;

    public record Stored(DateTimeOffset FinishedUtc, int Pushed, int Pulled, int Removed, List<string> Conflicts, List<string> LeftAlone, string? Error, string Summary);

    public Stored? LastReport
    {
        get
        {
            try { return JsonSerializer.Deserialize<Stored>(Preferences.Default.Get(ReportKey, string.Empty)); }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>Uses <paramref name="folder"/> from now on. A new folder starts from a first sync
    /// (a union: everything here is copied in, nothing in either place is deleted).</summary>
    public void Use(PickedFolder folder)
    {
        if (Folder?.TreeId != folder.TreeId)
        {
            try { File.Delete(StatePath); } catch (IOException) { }
        }
        Preferences.Default.Set(TreeKey, folder.TreeId);
        Preferences.Default.Set(NameKey, folder.DisplayName);
        Preferences.Default.Remove(ReportKey);
        Start(syncNow: false); // the caller runs the first sync itself, with its progress shown
    }

    /// <summary>Stops syncing. Both copies stay as they are.</summary>
    public void Stop()
    {
        Preferences.Default.Remove(TreeKey);
        Preferences.Default.Remove(NameKey);
        Preferences.Default.Remove(ReportKey);
        try { File.Delete(StatePath); } catch (IOException) { }
        lock (_gate) _pending?.Cancel();
        _folderWatcher?.Dispose();
        _folderWatcher = null;
        _watchedFolder = null;
        Changed?.Invoke();
    }

    /// <summary>Watches the private data for writes and syncs once at launch and on every resume.</summary>
    public void Start(bool syncNow = true)
    {
        if (Folder is not { } folder) return;
        WatchFolder(folder);
        if (!_started)
        {
            _started = true;
            _ = LiveAsync();
            App.Resumed += () => RequestSync(TimeSpan.Zero);
            try
            {
                _watcher = new FileSystemWatcher(Root) { IncludeSubdirectories = true, EnableRaisingEvents = true };
                _watcher.Changed += OnWrite;
                _watcher.Created += OnWrite;
                _watcher.Deleted += OnWrite;
                _watcher.Renamed += OnWrite;
            }
            catch (Exception error) when (error is IOException or ArgumentException or PlatformNotSupportedException)
            {
                AppLog.Warn("folder", $"Data writes cannot be watched; the folder syncs on launch, resume and Sync now ({error.Message})");
            }
        }
        if (syncNow) RequestSync(TimeSpan.Zero);
    }

    private void OnWrite(object sender, FileSystemEventArgs change)
    {
        if (_syncing || Folder is null) return;
        if (IsMirroredWrite(change.FullPath)) RequestSync(Debounce);
    }

    /// <summary>
    /// The picked folder itself, where it is a folder on this PC: what another PC (through OneDrive, Syncthing…)
    /// or the player puts there syncs in a few seconds. A phone's folder grant cannot be watched: it syncs on
    /// launch, resume and Sync now.
    /// </summary>
    private void WatchFolder(PickedFolder folder)
    {
        if (_watchedFolder == folder.TreeId) return;
        _folderWatcher?.Dispose();
        _folderWatcher = null;
        _watchedFolder = folder.TreeId;
        if (!Path.IsPathFullyQualified(folder.TreeId) || !Directory.Exists(folder.TreeId)) return;
        try
        {
            var watcher = new FileSystemWatcher(folder.TreeId) { IncludeSubdirectories = true };
            watcher.Changed += OnFolderChange;
            watcher.Created += OnFolderChange;
            watcher.Deleted += OnFolderChange;
            watcher.Renamed += OnFolderChange;
            watcher.EnableRaisingEvents = true;
            _folderWatcher = watcher;
        }
        catch (Exception error) when (error is IOException or ArgumentException or PlatformNotSupportedException)
        {
            AppLog.Warn("folder", $"The PKForge folder cannot be watched; it syncs on launch, resume and Sync now ({error.Message})");
        }
    }

    private void OnFolderChange(object sender, FileSystemEventArgs change)
    {
        if (_syncing || _watchedFolder is not { } root) return;
        // A sync tool's own partial and hidden files are not data yet.
        var path = Path.GetRelativePath(root, change.FullPath).Replace('\\', '/');
        if (path.Split('/').Any(part => part.StartsWith('.') || part.StartsWith('~')) || path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return;
        RequestSync(Debounce);
    }

    /// <summary>Once a minute: a Cobblemon world Minecraft saved (in its own folders, which no watcher here sees) syncs.</summary>
    private async Task LiveAsync()
    {
        while (true)
        {
            await Task.Delay(LiveEvery).ConfigureAwait(false);
            if (Folder is null || _syncing) continue;
            var stamp = WorldsStamp();
            if (_worldsStamp is not null && stamp != _worldsStamp) RequestSync(TimeSpan.Zero);
            _worldsStamp = stamp;
        }
    }

    /// <summary>When each Cobblemon world's Minecraft files were last written.</summary>
    private string WorldsStamp()
    {
        var stamp = new System.Text.StringBuilder();
        // A world's players stand in for the world: their party and PC files are what change.
        foreach (var entry in _services.GetService<PKForge.Engine.Cobblemon.CobblemonSaveStore>()?.Openable() ?? [])
            foreach (var path in new[] { entry.PartyPath, entry.PcPath, entry.FolderId }.OfType<string>())
            {
                try
                {
                    if (!Path.IsPathFullyQualified(path)) continue;
                    if (File.Exists(path)) stamp.Append(path).Append('|').Append(File.GetLastWriteTimeUtc(path).Ticks).Append('\n');
                    else if (Directory.Exists(path))
                        foreach (var file in Directory.EnumerateFiles(path, "*.json"))
                            stamp.Append(file).Append('|').Append(File.GetLastWriteTimeUtc(file).Ticks).Append('\n');
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* looked at again next minute */ }
            }
        return stamp.ToString();
    }

    /// <summary>True when a write to <paramref name="fullPath"/> (in PKForge's data folder) changes what the mirrors hold.</summary>
    internal static bool IsMirroredWrite(string fullPath)
    {
        var path = Path.GetRelativePath(Root, fullPath).Replace('\\', '/');
        return path.StartsWith("bank/") || path.StartsWith(BankShelf.ShelfFolder + "/") || path.StartsWith("pokepark-album/") || path.StartsWith("backups/") || path.StartsWith(CustomGameArt.Folder + "/") || path == "item-presets.json" || path == "item-bank/item-bank.json" || path == "mon-presets.json"
            || path == AchievementStore.Folder + "/" + AchievementStore.FileName
            || (path.StartsWith("cobblemon/originals/") && path.EndsWith(".nbt")) || path == "carried-forms.json" || path == FileIdentityTrail.FileName
            || path.StartsWith("home/entries/") || path == "home/index.json"
            || path.StartsWith("cobblemon/copies/") || path == "cobblemon-saves.json";
    }

    /// <summary>A write the watcher cannot see (a Cobblemon world, in Minecraft's folder): syncs a moment later, like any data write.</summary>
    public void RequestSyncAfterWrite()
    {
        if (!_syncing) RequestSync(Debounce);
    }

    /// <summary>Syncs after <paramref name="delay"/>; a newer request replaces a waiting one.</summary>
    public void RequestSync(TimeSpan delay)
    {
        if (Folder is null) return;
        CancellationTokenSource next;
        lock (_gate)
        {
            _pending?.Cancel();
            _pending = next = new CancellationTokenSource();
        }
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(delay, next.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            // Shown over whatever is in front, only once something comes in: a sync that finds nothing,
            // or only sends, stays out of sight.
            var shown = new Views.BackgroundSyncOverlay("Syncing the PKForge folder…", Folder?.DisplayName);
            try { await SyncNowAsync(shown).ConfigureAwait(false); }
            finally { shown.Close(); }
        });
    }

    /// <summary>Runs one sync now (waiting for one already running). Never throws.</summary>
    /// <param name="progress">What the sync is doing, file by file, for a progress bar.</param>
    public async Task<Stored?> SyncNowAsync(IProgress<MirrorProgress>? progress = null)
    {
        if (Folder is not { } folder) return null;
        if (OneSyncAtATime.CurrentCount == 0) progress?.Report(new MirrorProgress("Waiting for the sync already running…", 0));
        await OneSyncAtATime.WaitAsync().ConfigureAwait(false);
        _syncing = true;
        Changed?.Invoke();
        try
        {
            return await Task.Run(async () =>
            {
                MirrorReport report;
                try
                {
                    RecentlyRemoved.Prune(DateTimeOffset.UtcNow);
                    var access = (IFolderTreeAccess)_services.GetRequiredService<IFolderFileAccess>();
                    // The Cobblemon worlds go through the folder only (Drive does not carry saves).
                    IReadOnlyList<IMirrorSource> sources = [.. SourcesFor(_services, Path.Combine(Root, "mirror-item-bank.json")), CobblemonWorlds(_services)];
                    var (result, state) = await FolderMirrorSync.SyncAsync(access, folder.TreeId, sources, MirrorState.Load(StatePath), DateTimeOffset.Now, progress: progress).ConfigureAwait(false);
                    state.Save(StatePath);
                    report = result;
                    AppLog.Info("folder", $"PKForge folder synced: {report.Summary}");
                    foreach (var line in report.LeftAlone) AppLog.Info("folder", $"Left alone: {line}");
                }
                catch (Exception error)
                {
                    // A revoked grant, a provider error: the private data is untouched, the next sync retries.
                    AppLog.Error("folder", "Syncing the PKForge folder failed", error);
                    report = new MirrorReport(DateTimeOffset.Now, 0, 0, 0, 0, [], [], error.Message);
                }
                var stored = new Stored(report.FinishedUtc, report.Pushed, report.Pulled, report.DeletedRemote + report.MovedToRecentlyRemoved,
                    [.. report.Conflicts], [.. report.LeftAlone], report.Error, report.Summary);
                Preferences.Default.Set(ReportKey, JsonSerializer.Serialize(stored));
                return stored;
            }).ConfigureAwait(false);
        }
        finally
        {
            // Writes the sync itself made (pulled Pokémon, photos, worlds put back into Minecraft) must not schedule another.
            await Task.Delay(500).ConfigureAwait(false);
            _worldsStamp = WorldsStamp();
            _syncing = false;
            OneSyncAtATime.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>What a mirror holds: the same for the PKForge folder and Google Drive. Each mirror gives the
    /// Item Bank its own last-agreed copy (<paramref name="itemBankCommonPath"/>), the base of its merges.</summary>
    internal static IReadOnlyList<IMirrorSource> SourcesFor(IServiceProvider services, string itemBankCommonPath)
    {
        var engine = services.GetRequiredService<ISaveEngine>();
        // The main bank syncs as "Bank/" whichever is open; every other one as "Banks/its folder/".
        var shelf = services.GetRequiredService<BankShelf>();
        var species = PKHeX.Core.GameInfo.GetStrings("en").specieslist;
        BankMirrorSource BankSource(IBankService bank, string id, string root) =>
            new(bank, new BankBoxNames(shelf.RootOf(id)), (bytes, file, format) => engine.TryDescribeEntity(bytes, file, format),
                info => (uint)info.Species < (uint)species.Length ? species[info.Species] : $"Species {info.Species}", RecentlyRemoved, root: root);
        var home = services.GetRequiredService<HomeStore>();
        List<IMirrorSource> sources =
        [
            BankSource(shelf.Main, BankShelf.MainId, BankMirrorSource.Root),
            .. shelf.Banks.Where(b => b.Id != BankShelf.MainId && shelf.Open(b.Id) is not null)
                .Select(b => (IMirrorSource)BankSource(shelf.Open(b.Id)!, b.Id, $"Banks/{b.Folder}/")),
            // Which banks there are: merged bank by bank, so a bank made on one PC appears on the other.
            new MergingFileMirrorSource($"Banks/{BankShelf.ListFile}", shelf.ListBytes, BankShelf.IsList, shelf.MergeIn),
            new DirectoryMirrorSource("Album/", PokeparkAlbum.Folder, RecentlyRemoved),
            // History records merge by Pokémon, never side by side as conflict copies.
            new HistoryMirrorSource(PokemonHistorySetting.FileStore, RecentlyRemoved),
            FileCustomGameArtStore.MirrorSource(Path.Combine(Root, CustomGameArt.Folder), RecentlyRemoved),
            new FileMirrorSource("Items/item-presets.json", Path.Combine(Root, "item-presets.json"), RecentlyRemoved, ItemPresetStore.IsLibrary),
            new FileMirrorSource("Pokemon/mon-presets.json", Path.Combine(Root, "mon-presets.json"), RecentlyRemoved, MonPresetStore.IsLibrary),
            // The Item Bank merges item by item through its store (and its lock), never replaced whole.
            new ItemBankMirrorSource(services.GetRequiredService<ItemBankStore>(), itemBankCommonPath, RecentlyRemoved),
            // The National Pokédex is not synced: each PC keeps its own, read from the saves it sees.
            // The achievements too: every unlock and ledger entry of every device.
            new AchievementMirrorSource(services.GetRequiredService<AchievementStore>()),
            new FileMirrorSource("Walker/walk.json", PokewalkerStrolls.FilePath, RecentlyRemoved, IsJson),
            new PinnedSavesMirrorSource(services.GetRequiredService<IBackupService>()),
            // Cobblemon's own data for each Pokémon it sent to the games, one file each: equally good
            // from either PC, so one read on both keeps this PC's.
            new DirectoryMirrorSource(CobblemonOriginalsFolder, Path.Combine(Root, "cobblemon", "originals"), RecentlyRemoved,
                toFolder: name => KeyFile(name, ".nbt"), fromFolder: name => KeyFile(name, ".nbt"), keepOwnOnConflict: true),
            // Which identities are one Pokémon: only grows, every PC's pairs together.
            new MergingFileMirrorSource("Pokemon/identity-trail.json", IdentityTrails.Shared.ReadBytes, FileIdentityTrail.IsTrail, IdentityTrails.Shared.MergeIn),
            // The HOME dump: each Pokémon's record, and the index of what HOME holds. Links to the
            // games stay on each PC: they point at that PC's saves.
            new DirectoryMirrorSource("HOME/Pokemon/", home.EntriesFolder, RecentlyRemoved,
                toFolder: name => KeyFile(name, ".ph"), fromFolder: name => KeyFile(name, ".ph"), keepOwnOnConflict: true),
            new MergingFileMirrorSource("HOME/index.json", home.IndexBytes, HomeStore.IsIndex, home.TakeIndex, home.MergeIndex),
        ];
        // Forms a format could not hold, to give back later: only grows too.
        if (PKForge.Engine.CarriedForms.Store is PKForge.Engine.FileCarriedForms forms)
            sources.Add(new MergingFileMirrorSource("Pokemon/carried-forms.json", forms.ReadBytes, PKForge.Engine.FileCarriedForms.IsCarriedForms, forms.MergeIn));
        return sources;
    }

    private const string CobblemonOriginalsFolder = "Cobblemon/Originals/";

    /// <summary>Where the Cobblemon worlds go in the folder: one <c>&lt;name&gt;.cobblemon</c> file each.</summary>
    public const string CobblemonWorldsFolder = "Cobblemon/Saves/";

    /// <summary>
    /// The Cobblemon worlds, both ways, matched by name on every PC. A world changed here goes to the folder; a
    /// newer copy there goes back into Minecraft's files (a restore point first, never while it is open in
    /// PKForge). A world this PC does not have is kept as PKForge's own copy and added to the Cobblemon menu.
    /// Changed on both sides: the folder's copy stays beside it as a conflict copy, which comes in as its own world.
    /// A world taken off the list leaves the folder, and the other PCs' copies of it go.
    /// </summary>
    private static GameSavesMirrorSource CobblemonWorlds(IServiceProvider services)
    {
        var host = new LibraryCloudSaveHost(services, "the PKForge folder", cobblemonOnly: true);
        var store = services.GetService<PKForge.Engine.Cobblemon.CobblemonSaveStore>();
        return new GameSavesMirrorSource(host, CobblemonWorldsFolder, saves => GameSavesMirrorSource.PathsByName(saves, CobblemonWorldsFolder), host.AdoptCobblemonAsync)
        {
            // Taken off this PC's list: gone from the folder too, and from the other PCs' copies.
            Removed = relative => store?.WasRemoved(relative) == true,
            Dropped = host.DropCobblemonAsync,
        };
    }

    /// <summary>The name when it is a 16-hex-digit key file ("0123abcd0123abcd.nbt"), otherwise null: nothing else in those folders is PKForge's.</summary>
    private static string? KeyFile(string name, string extension) =>
        name.Length == 16 + extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && name[..16].All(char.IsAsciiHexDigit) ? name : null;

    /// <summary>A pulled walk is taken only when it is whole JSON; a half-synced file is left for the next pass.</summary>
    private static bool IsJson(byte[] bytes)
    {
        try { using var _ = System.Text.Json.JsonDocument.Parse(bytes); return true; }
        catch (System.Text.Json.JsonException) { return false; }
    }

    /// <summary>Writes files into the folder's Exports/ (never replacing one there); how many.</summary>
    public async Task<int> ExportAsync(IReadOnlyList<PkFile> files, string? subfolder = null)
    {
        if (Folder is not { } folder) throw new InvalidOperationException("No PKForge folder is set.");
        var access = (IFolderTreeAccess)_services.GetRequiredService<IFolderFileAccess>();
        var prefix = "Exports/" + (subfolder is null ? "" : PkFileExport.SafeFileName(subfolder) + "/");
        var taken = new HashSet<string>((await access.ListTreeAsync(folder.TreeId).ConfigureAwait(false))
            .Where(f => f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Path[prefix.Length..]), StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            await access.WriteAsync(folder.TreeId, prefix + PkFileExport.Unique(PkFileExport.SafeFileName(file.FileName), taken), file.Data).ConfigureAwait(false);
        return files.Count;
    }
}
