using PKForge.App.Services;
using PKForge.Infrastructure.GoogleDrive;

namespace PKForge.App.Views;

// Settings › Games and folders › Google Drive: signing in to the Drive that will hold PKForge's cloud copy.
public sealed partial class HomePage
{
    private const string DriveTitle = "Google Drive";

    private static GoogleDriveService? Drive => IPlatformApplication.Current?.Services.GetService<GoogleDriveService>();

    private static DriveMirror? DriveSync => IPlatformApplication.Current?.Services.GetService<DriveMirror>();

    /// <summary>The Google Drive row, or null where Drive is not offered (Android for now).</summary>
    private (PadOption, Func<Task<bool>>)? GoogleDriveRow()
    {
        if (Drive is not { } drive) return null;
        var label = drive.IsSignedIn ? $"{DriveTitle}: {drive.Email ?? "signed in"}" : $"{DriveTitle}: Sign in…";
        var detail = drive.IsSignedIn ? DriveSyncLine() : "A synced copy of your Bank, photos and saves in your Google Drive.";
        return (new PadOption(label, IconPath: "storage", Detail: detail), Stay(ShowGoogleDriveAsync));
    }

    private async Task ShowGoogleDriveAsync()
    {
        if (Drive is not { } drive) return;
        if (await drive.AuthAsync() is null)
        {
            await PadMenu.ShowAsync(_hostGrid, DriveTitle,
                $"This build of PKForge has no Google client. Put PKForge's {GoogleDriveService.ClientFile} in {FileSystem.AppDataDirectory} and open this again.", "OK");
            return;
        }
        if (!drive.IsSignedIn)
        {
            var go = await PadMenu.ShowAsync(_hostGrid, DriveTitle,
                "Sign in with Google in your browser. PKForge only sees the files it makes in your Drive (a PKForge folder), never your other files.",
                "Sign in", "Not now");
            if (go == "Sign in") await SignInToDriveAsync(drive);
            return;
        }

        while (true)
        {
            var options = new List<PadOption> { new("Sync now", IconPath: "refresh", Detail: DriveSyncLine()) };
            if (DriveSync?.LastReport is { } last && (last.Conflicts.Count > 0 || last.LeftAlone.Count > 0 || last.Error is not null))
                options.Add(new("Last sync details", IconPath: "report", Detail: $"{last.Conflicts.Count} conflict(s), {last.LeftAlone.Count} file(s) left alone"));
            options.Add(new("Open in Drive", IconPath: "link", Detail: "The PKForge folder, in your browser."));
            options.Add(new("Sign out", IconPath: "unlink", Detail: "Syncing stops. Nothing in your Drive is deleted."));
            var choice = await PadMenu.ShowAsync(_hostGrid, DriveTitle,
                $"Signed in as {drive.Email ?? "your Google account"}. Your Bank, photos, presets, Item Bank, Pokédex, achievements and pinned saves sync with the PKForge folder in your Drive.",
                [.. options]);
            switch (choice)
            {
                case "Sync now":
                    await SyncDriveAsync();
                    break;
                case "Last sync details":
                    if (DriveSync?.LastReport is { } report) await ShowSyncDetailsAsync(report, drive: true);
                    break;
                case "Open in Drive":
                    var id = drive.FolderId ?? await CheckDriveAsync(drive);
                    if (id is not null) await Launcher.OpenAsync(GoogleDriveService.FolderLink(id));
                    break;
                case "Sign out":
                    if (!await PadMenu.ConfirmAsync(_hostGrid, "Sign out of Google Drive?", "PKForge stops using your Drive. Nothing in it is deleted.", "Sign out")) break;
                    await drive.SignOutAsync();
                    DriveSync?.Forget();
                    _viewModel.Status = "Signed out of Google Drive.";
                    return;
                default:
                    return;
            }
        }
    }

    private async Task SignInToDriveAsync(GoogleDriveService drive)
    {
        // Five minutes in the browser, then the wait for its answer ends by itself.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _viewModel.Status = "Finish signing in to Google in your browser…";
        try
        {
            var account = await drive.SignInAsync(timeout.Token);
            _viewModel.Status = $"Signed in to Google Drive as {account.Email ?? "your account"}.";
            // The first sync is a union: what is here goes up, what is in Drive comes down, nothing is deleted.
            DriveSync?.Forget();
            DriveSync?.Start(syncNow: false);
            await SyncDriveAsync();
        }
        catch (OperationCanceledException)
        {
            _viewModel.Status = "Google sign-in timed out.";
        }
        catch (Exception error) when (error is GoogleAuthException or HttpRequestException or IOException)
        {
            AppLog.Error("google", "Google sign-in failed", error);
            _viewModel.Status = "";
            await PadMenu.ShowAsync(_hostGrid, DriveTitle, error.Message, "OK");
        }
    }

    private static string DriveSyncLine()
    {
        if (DriveSync is not { } mirror) return "";
        if (mirror.IsSyncing) return "Syncing…";
        return mirror.LastReport is { } last
            ? $"{(last.Error is null ? "Synced" : "Tried")} {last.FinishedUtc.ToLocalTime():MMM d, HH:mm}: {last.Summary}"
            : "Not synced yet";
    }

    private async Task SyncDriveAsync()
    {
        if (DriveSync is not { } mirror) return;
        var overlay = LoadingOverlay.Show(_hostGrid, "Syncing with Google Drive…", Drive?.Email ?? "");
        PkforgeFolder.Stored? report;
        try { report = await mirror.SyncNowAsync(); }
        finally { overlay.Close(); }
        if (report is null) return;
        _viewModel.Status = report.Summary;
        if (report.Error is not null || report.Conflicts.Count > 0 || report.LeftAlone.Count > 0)
            await ShowSyncDetailsAsync(report, drive: true);
    }

    /// <summary>Finds or makes the PKForge folder and says so; its id, or null when Drive could not be reached.</summary>
    private async Task<string?> CheckDriveAsync(GoogleDriveService drive)
    {
        _viewModel.Status = "Checking Google Drive…";
        try
        {
            var id = await drive.EnsureFolderAsync();
            _viewModel.Status = "Google Drive is connected: the PKForge folder is ready.";
            return id;
        }
        catch (Exception error) when (error is GoogleAuthException or HttpRequestException or IOException or TaskCanceledException)
        {
            AppLog.Error("google", "Google Drive check failed", error);
            _viewModel.Status = "";
            await PadMenu.ShowAsync(_hostGrid, DriveTitle, error is HttpRequestException or TaskCanceledException
                ? "Google Drive could not be reached. Check the internet connection and try again." : error.Message, "OK");
            return null;
        }
    }
}
