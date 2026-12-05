using PKForge.App.Services;
using PKForge.Infrastructure.GoogleDrive;

namespace PKForge.App.Views;

// Settings › Games and folders › Google Drive: signing in to the Drive that will hold PKForge's cloud copy.
public sealed partial class HomePage
{
    private const string DriveTitle = "Google Drive";

    private static GoogleDriveService? Drive => IPlatformApplication.Current?.Services.GetService<GoogleDriveService>();

    /// <summary>The Google Drive row, or null where Drive is not offered (Android for now).</summary>
    private (PadOption, Func<Task<bool>>)? GoogleDriveRow()
    {
        if (Drive is not { } drive) return null;
        var label = drive.IsSignedIn ? $"{DriveTitle}: {drive.Email ?? "signed in"}" : $"{DriveTitle}: Sign in…";
        var detail = drive.IsSignedIn ? "Cloud saves and settings (syncing comes next)." : "Keep your saves and settings in your Google Drive.";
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
            var choice = await PadMenu.ShowAsync(_hostGrid, DriveTitle,
                $"Signed in as {drive.Email ?? "your Google account"}. PKForge's cloud copy goes in the PKForge folder of your Drive.",
                new PadOption("Check connection", IconPath: "check", Detail: "Finds or makes the PKForge folder in your Drive."),
                new PadOption("Open in Drive", IconPath: "link", Detail: "The PKForge folder, in your browser."),
                new PadOption("Sign out", IconPath: "unlink", Detail: "Nothing in your Drive is deleted."));
            switch (choice)
            {
                case "Check connection":
                    await CheckDriveAsync(drive);
                    break;
                case "Open in Drive":
                    var id = drive.FolderId ?? await CheckDriveAsync(drive);
                    if (id is not null) await Launcher.OpenAsync(GoogleDriveService.FolderLink(id));
                    break;
                case "Sign out":
                    if (!await PadMenu.ConfirmAsync(_hostGrid, "Sign out of Google Drive?", "PKForge stops using your Drive. Nothing in it is deleted.", "Sign out")) break;
                    await drive.SignOutAsync();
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
            await CheckDriveAsync(drive);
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
