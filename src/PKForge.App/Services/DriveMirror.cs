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

    private static string StatePath => Path.Combine(PkforgeFolder.Root, "mirror-state-drive.json");
    private static string ItemBankCommonPath => Path.Combine(PkforgeFolder.Root, "mirror-item-bank-drive.json");

    public bool IsSyncing => _syncing;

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
        }
        catch (IOException error) { AppLog.Error("google", "Drive's sync state could not be cleared", error); }
        Preferences.Default.Remove(StateFolderKey);
        Preferences.Default.Remove(ReportKey);
        Changed?.Invoke();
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
            await SyncNowAsync().ConfigureAwait(false);
        });
    }

    /// <summary>Runs one sync now (waiting for any mirror sync already running). Never throws; null when signed out.</summary>
    public async Task<PkforgeFolder.Stored?> SyncNowAsync()
    {
        if (!_drive.IsSignedIn) return null;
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
                    report = await SyncAsync(tree, folder).ConfigureAwait(false);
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

    private async Task<MirrorReport> SyncAsync(GoogleDriveTreeAccess tree, string folder)
    {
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
        var result = await FolderMirrorSync.SyncAsync(tree, folder, PkforgeFolder.SourcesFor(_services, ItemBankCommonPath), previous, DateTimeOffset.Now).ConfigureAwait(false);
        result.State.Save(StatePath);
        Preferences.Default.Set(StateFolderKey, folder);
        AppLog.Info("google", $"Google Drive synced: {result.Report.Summary}");
        foreach (var line in result.Report.LeftAlone) AppLog.Info("google", $"Left alone: {line}");
        return result.Report;
    }
}
