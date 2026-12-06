using System.Text.Json;
using PKForge.Domain;
using PKForge.Infrastructure;
using PKForge.Infrastructure.GoogleDrive;

namespace PKForge.App.Services;

/// <summary>
/// The PKForge folder in Google Drive, kept as a two-way mirror of PKForge's private data, exactly as the
/// PKForge folder is (the same sources, the same rules: a first sync is a union, changes on both sides
/// become conflict copies, deletes go to Drive's bin). Its own sync state, so the two mirrors never
/// confuse each other; one sync at a time across both. Syncs on launch, on resume, ~3 s after a data
/// write and on "Sync now", while signed in. A failure is reported and never touches the private data.
/// </summary>
public sealed class DriveMirror
{
    private const string ReportKey = "google-drive.report";
    private const string StateFolderKey = "google-drive.state-folder";
    private const string DeviceKey = "google-drive.device";
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(3);

    private readonly IServiceProvider _services;
    private readonly GoogleDriveService _drive;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _pending;
    private FileSystemWatcher? _watcher;
    private volatile bool _syncing;
    private bool _started;

    public DriveMirror(IServiceProvider services, GoogleDriveService drive)
    {
        _services = services;
        _drive = drive;
    }

    /// <summary>Raised (on any thread) when a sync starts or ends.</summary>
    public event Action? Changed;

    /// <summary>Raised (on any thread) when the cloud save open now has a newer copy in Drive: its document and name.</summary>
    public event Action<PickedDocument>? NewerCloudCopy;

    /// <summary>Raised (on any thread) after a sync that left a save changed both in its game and in Drive.</summary>
    public event Action? SaveConflictsFound;

    private static readonly TimeSpan LiveEvery = TimeSpan.FromSeconds(60);
    private string? _changesToken;
    private string? _gamesStamp;
    private string? _toldNewer;

    private static string StatePath => Path.Combine(PkforgeFolder.Root, "mirror-state-drive.json");
    private static string ItemBankCommonPath => Path.Combine(PkforgeFolder.Root, "mirror-item-bank-drive.json");
    private static string SettingsLedgerPath => Path.Combine(PkforgeFolder.Root, "settings-ledger.json");

    /// <summary>Which saves go to Drive, and the path each was given.</summary>
    public static CloudSaveChoices SaveChoices { get; } = new(Path.Combine(PkforgeFolder.Root, "cloud-saves.json"));

    /// <summary>This PC's name in Drive (Saves/&lt;name&gt;/), chosen once so a renamed PC keeps its folder.</summary>
    public static string DeviceName
    {
        get
        {
            var name = Preferences.Default.Get(DeviceKey, string.Empty);
            if (name.Length > 0) return name;
            name = PkFileExport.SafeFileName(DeviceInfo.Current.Name is { Length: > 0 } device ? device : Environment.MachineName);
            Preferences.Default.Set(DeviceKey, name);
            return name;
        }
    }

    private CloudSaveLibrary? _cloud;

    /// <summary>
    /// Cloud saves (game saves in Drive, opened and edited on other PCs, shown on their shelves) are shelved:
    /// off, and every screen for them hidden. The code stays; true brings them back. Cobblemon saves travel
    /// through the PKForge folder instead (see <see cref="PkforgeFolder"/>).
    /// </summary>
    public static bool CloudSavesOn => false;

    /// <summary>Other PCs' saves in Drive, to open and edit here; null when signed out.</summary>
    public CloudSaveLibrary? CloudSaves => !CloudSavesOn || !_drive.IsSignedIn ? null
        : _cloud ??= new CloudSaveLibrary(new SignedInDriveTree(_drive),
            async token => _drive.FolderId ?? await _drive.EnsureFolderAsync(token).ConfigureAwait(false),
            Path.Combine(FileSystem.CacheDirectory, "cloud-saves"), DeviceName);

    public bool IsSyncing => _syncing;

    private static string CloudShelfPath => Path.Combine(PkforgeFolder.Root, "cloud-shelf.json");
    private IReadOnlyList<CloudSave>? _cloudShelf;

    /// <summary>Raised (on any thread) when the other PCs' saves in Drive changed.</summary>
    public event Action? CloudShelfChanged;

    /// <summary>
    /// The other PCs' saves and Cobblemon worlds as last seen in Drive, for Home's shelf and the Cobblemon
    /// section. Kept on disk too, so they show at launch (and offline) before the first sync; none signed out.
    /// </summary>
    public IReadOnlyList<CloudSave> CloudShelf
    {
        get
        {
            if (!CloudSavesOn || !_drive.IsSignedIn) return [];
            if (_cloudShelf is { } known) return known;
            try { _cloudShelf = File.Exists(CloudShelfPath) ? JsonSerializer.Deserialize<List<CloudSave>>(File.ReadAllBytes(CloudShelfPath)) ?? [] : []; }
            catch (Exception error) when (error is IOException or JsonException) { _cloudShelf = []; }
            return _cloudShelf;
        }
    }

    /// <summary>Looks at the other PCs' saves in Drive again (after each sync); tells Home only when they changed.</summary>
    private async Task RefreshCloudShelfAsync()
    {
        if (CloudSaves is not { } cloud) return;
        try
        {
            var now = await cloud.ListAsync().ConfigureAwait(false);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(now);
            if (bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(CloudShelf))) return;
            _cloudShelf = now;
            AtomicFile.Write(CloudShelfPath, bytes);
            CloudShelfChanged?.Invoke();
        }
        catch (Exception error) when (error is IOException or HttpRequestException or TaskCanceledException or GoogleAuthException)
        {
            AppLog.Warn("google", $"The other PCs' saves could not be listed ({error.Message})");
        }
    }

    public PkforgeFolder.Stored? LastReport
    {
        get
        {
            try { return JsonSerializer.Deserialize<PkforgeFolder.Stored>(Preferences.Default.Get(ReportKey, string.Empty)); }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>Watches the private data for writes and syncs once now (at launch) and on every resume.</summary>
    public void Start(bool syncNow = true)
    {
        if (!_drive.IsSignedIn) return;
        if (!_started)
        {
            _started = true;
            _ = LiveAsync();
            App.Resumed += () => RequestSync(TimeSpan.Zero);
            try
            {
                _watcher = new FileSystemWatcher(PkforgeFolder.Root) { IncludeSubdirectories = true, EnableRaisingEvents = true };
                _watcher.Changed += OnWrite;
                _watcher.Created += OnWrite;
                _watcher.Deleted += OnWrite;
                _watcher.Renamed += OnWrite;
            }
            catch (Exception error) when (error is IOException or ArgumentException or PlatformNotSupportedException)
            {
                AppLog.Warn("google", $"Data writes cannot be watched; Drive syncs on launch, resume and Sync now ({error.Message})");
            }
        }
        if (syncNow) RequestSync(TimeSpan.Zero);
    }

    /// <summary>Forgets what was last agreed with Drive (on sign-out, or another account): the next sync
    /// is a first sync again, a union that deletes nothing.</summary>
    public void Forget()
    {
        lock (_gate) _pending?.Cancel();
        try
        {
            File.Delete(StatePath);
            File.Delete(ItemBankCommonPath);
            File.Delete(SettingsLedgerPath); // signed in again, Drive's settings win again
            File.Delete(CloudShelfPath); // another account's PCs are not this one's
        }
        catch (IOException error) { AppLog.Error("google", "Drive's sync state could not be cleared", error); }
        Preferences.Default.Remove(StateFolderKey);
        Preferences.Default.Remove(ReportKey);
        _cloudShelf = null;
        Changed?.Invoke();
        CloudShelfChanged?.Invoke();
    }

    private void OnWrite(object sender, FileSystemEventArgs change)
    {
        if (_syncing || !_drive.IsSignedIn) return;
        if (PkforgeFolder.IsMirroredWrite(change.FullPath)) RequestSync(Debounce);
    }

    /// <summary>Syncs after <paramref name="delay"/>; a newer request replaces a waiting one.</summary>
    public void RequestSync(TimeSpan delay)
    {
        if (!_drive.IsSignedIn) return;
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
            var shown = new Views.BackgroundSyncOverlay("Syncing with Google Drive…", _drive.Email);
            try { await SyncNowAsync(shown).ConfigureAwait(false); }
            finally { shown.Close(); }
        });
    }

    /// <summary>Runs one sync now (waiting for any mirror sync already running). Never throws; null when signed out.</summary>
    /// <param name="progress">What the sync is doing, file by file, for a progress bar.</param>
    public async Task<PkforgeFolder.Stored?> SyncNowAsync(IProgress<MirrorProgress>? progress = null)
    {
        if (!_drive.IsSignedIn) return null;
        if (PkforgeFolder.OneSyncAtATime.CurrentCount == 0) progress?.Report(new MirrorProgress("Waiting for the sync already running…", 0));
        await PkforgeFolder.OneSyncAtATime.WaitAsync().ConfigureAwait(false);
        _syncing = true;
        Changed?.Invoke();
        try
        {
            return await Task.Run(async () =>
            {
                MirrorReport report;
                try
                {
                    var tree = await _drive.TreeAsync().ConfigureAwait(false)
                        ?? throw new GoogleAuthException("Not signed in to Google.", signedOut: true);
                    // Looked up every time (one request): a PKForge folder binned in Drive is made again, and
                    // its new id starts a first sync, rather than reading as everything deleted.
                    var folder = await _drive.EnsureFolderAsync().ConfigureAwait(false);
                    report = await SyncAsync(tree, folder, progress).ConfigureAwait(false);
                    await RefreshCloudShelfAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    // Offline, signed out, a Drive error: the private data is untouched, the next sync retries.
                    AppLog.Error("google", "Syncing with Google Drive failed", error);
                    var message = error switch
                    {
                        GoogleAuthException { SignedOut: true } => "Signed out of Google. Sign in again in Settings.",
                        HttpRequestException or TaskCanceledException => "Google Drive could not be reached.",
                        _ => error.Message,
                    };
                    report = new MirrorReport(DateTimeOffset.Now, 0, 0, 0, 0, [], [], message);
                }
                var stored = new PkforgeFolder.Stored(report.FinishedUtc, report.Pushed, report.Pulled, report.DeletedRemote + report.MovedToRecentlyRemoved,
                    [.. report.Conflicts], [.. report.LeftAlone], report.Error, report.Summary);
                Preferences.Default.Set(ReportKey, JsonSerializer.Serialize(stored));
                return stored;
            }).ConfigureAwait(false);
        }
        finally
        {
            // Writes the sync itself made (pulled Pokémon, photos) must not schedule another.
            await Task.Delay(500).ConfigureAwait(false);
            _syncing = false;
            PkforgeFolder.OneSyncAtATime.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// While PKForge runs: once a minute, one small request asks Drive whether anything changed since the
    /// last sync, the game saves' files are looked at (an emulator saving touches nothing PKForge watches),
    /// and an open cloud save is checked for a newer copy. A sync runs only when something changed.
    /// </summary>
    private async Task LiveAsync()
    {
        while (true)
        {
            await Task.Delay(LiveEvery).ConfigureAwait(false);
            if (!_drive.IsSignedIn || _syncing) continue;
            try
            {
                var stamp = CloudSavesOn ? GamesStamp() : null;
                var gamesChanged = _gamesStamp is not null && stamp != _gamesStamp;
                _gamesStamp = stamp;
                var driveChanged = false;
                if (!gamesChanged && _changesToken is { } token && await _drive.TreeAsync().ConfigureAwait(false) is { } tree)
                    driveChanged = (await tree.ChangedSinceAsync(token).ConfigureAwait(false)).Changed;
                if (gamesChanged || driveChanged) RequestSync(TimeSpan.Zero);
                await CheckOpenCloudSaveAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Offline for a while, or signed out: the next minute tries again.
                AppLog.Warn("google", $"The live check failed: {error.Message}");
            }
        }
    }

    /// <summary>When each game save's file was last written (the saves that are files on this PC).</summary>
    private string GamesStamp()
    {
        var paths = new LibraryCloudSaveHost(_services).Saves().Select(s => s.DocumentId)
            .Concat(_services.GetService<PKForge.Engine.Cobblemon.CobblemonSaveStore>()?.Openable().SelectMany(e => new[] { e.PartyPath, e.PcPath }).OfType<string>() ?? []);
        var stamp = new System.Text.StringBuilder();
        foreach (var path in paths.Order(StringComparer.Ordinal))
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) stamp.Append(path).Append('|').Append(File.GetLastWriteTimeUtc(path).Ticks).Append('\n');
        return stamp.ToString();
    }

    private async Task CheckOpenCloudSaveAsync()
    {
        var open = _services.GetService<ISaveSessionService>()?.Current?.Document;
        if (open is null || !CloudSave.IsCloud(open.DocumentId) || CloudSaves is not { } cloud) { _toldNewer = null; return; }
        if (_toldNewer == open.DocumentId) return;
        if (!await cloud.IsNewerAsync(CloudSave.PathOf(open.DocumentId)).ConfigureAwait(false)) return;
        _toldNewer = open.DocumentId; // once per opening
        NewerCloudCopy?.Invoke(open);
    }

    /// <summary>Saves changed in their game and in Drive at once, waiting for the player to pick one.</summary>
    public async Task<IReadOnlyList<GameSaveConflict>> SaveConflictsAsync()
    {
        if (!_drive.IsSignedIn) return [];
        var folder = _drive.FolderId ?? await _drive.EnsureFolderAsync().ConfigureAwait(false);
        return await GameSaveConflicts.FindAsync(new SignedInDriveTree(_drive), folder, new LibraryCloudSaveHost(_services), SaveChoices, DeviceName).ConfigureAwait(false);
    }

    /// <summary>Keeps the game's copy, or puts Drive's into the game (a restore point first); null when done, else why not.</summary>
    public async Task<string?> SettleAsync(GameSaveConflict conflict, bool takeCloud)
    {
        var folder = _drive.FolderId ?? await _drive.EnsureFolderAsync().ConfigureAwait(false);
        await PkforgeFolder.OneSyncAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            return await GameSaveConflicts.SettleAsync(new SignedInDriveTree(_drive), folder, new LibraryCloudSaveHost(_services), conflict, takeCloud).ConfigureAwait(false);
        }
        finally
        {
            PkforgeFolder.OneSyncAtATime.Release();
            RequestSync(TimeSpan.FromSeconds(1));
        }
    }

    private async Task<MirrorReport> SyncAsync(GoogleDriveTreeAccess tree, string folder, IProgress<MirrorProgress>? progress)
    {
        // Where Drive's change feed stands before this sync: the live check asks from here, so a change
        // made while the sync runs is never missed (the sync's own writes cost one quiet sync more).
        string? token = null;
        try { token = await tree.ChangesTokenAsync().ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or HttpRequestException) { AppLog.Warn("google", $"No change token: {error.Message}"); }
        // State agreed with another PKForge folder (another account, or the folder was binned and made
        // again) says nothing about this one: start over from a first sync.
        if (Preferences.Default.Get(StateFolderKey, string.Empty) != folder)
        {
            try
            {
                File.Delete(StatePath);
                File.Delete(ItemBankCommonPath);
            }
            catch (IOException) { }
        }
        PkforgeFolder.RecentlyRemoved.Prune(DateTimeOffset.UtcNow);
        var previous = MirrorState.Load(StatePath);
        // Everything the PKForge folder holds, and the settings and game saves (only Drive carries
        // those: they are for PKForge on other PCs, and the folder is a place to see and drop files).
        List<IMirrorSource> sources =
        [
            .. PkforgeFolder.SourcesFor(_services, ItemBankCommonPath),
            new SettingsMirrorSource(new PreferencesSettingsAccess(), SettingsLedgerPath),
        ];
        // This PC's game saves: up when the game or PKForge changes them, back into the game when
        // another PC edited the cloud copy and the game's file is unchanged.
        if (CloudSavesOn) sources.Add(new GameSavesMirrorSource(new LibraryCloudSaveHost(_services), SaveChoices, DeviceName));
        var result = await FolderMirrorSync.SyncAsync(tree, folder, sources, previous, DateTimeOffset.Now, progress: progress).ConfigureAwait(false);
        result.State.Save(StatePath);
        Preferences.Default.Set(StateFolderKey, folder);
        _changesToken = token;
        _gamesStamp = CloudSavesOn ? GamesStamp() : null;
        if (result.Report.Conflicts.Any(path => path.StartsWith(GameSavesMirrorSource.Root, StringComparison.OrdinalIgnoreCase)))
            SaveConflictsFound?.Invoke();
        AppLog.Info("google", $"Google Drive synced: {result.Report.Summary}");
        foreach (var line in result.Report.LeftAlone) AppLog.Info("google", $"Left alone: {line}");
        return result.Report;
    }
}
