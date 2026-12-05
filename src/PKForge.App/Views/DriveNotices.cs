using PKForge.App.Services;
using PKForge.App.ViewModels;
using PKForge.Domain;

namespace PKForge.App.Views;

/// <summary>
/// What the Google Drive sync asks of the player, over whatever screen is in front: reloading a cloud
/// save that has a newer copy, and picking which copy a game keeps when it changed in both places.
/// Nothing is ever swapped or overwritten without the player's say.
/// </summary>
internal static class DriveNotices
{
    private static bool _attached, _asking;

    public static void Attach(DriveMirror mirror)
    {
        if (_attached) return;
        _attached = true;
        mirror.NewerCloudCopy += document => MainThread.BeginInvokeOnMainThread(() => _ = OfferReloadAsync(document));
        mirror.SaveConflictsFound += () => MainThread.BeginInvokeOnMainThread(() => _ = SettleConflictsAsync(mirror));
    }

    private static async Task OfferReloadAsync(PickedDocument document)
    {
        if (_asking || Host() is not { } host) return;
        _asking = true;
        try
        {
            var choice = await PadMenu.ShowAsync(host, "Newer copy in Google Drive",
                $"{document.DisplayName} changed on its PC since you opened it here. Reload it to get the newer copy: changes to this copy can't be sent to Drive.",
                "Reload", "Later");
            if (choice != "Reload") return;
            var services = IPlatformApplication.Current?.Services;
            if (services?.GetService<ISaveSessionService>() is not { } sessions) return;
            await sessions.OpenAsync(document);
            services.GetService<BoxBrowserViewModel>()?.RefreshFromCurrentSession();
        }
        catch (Exception error)
        {
            AppLog.Error("google", $"Reloading {document.DocumentId} failed", error);
            if (Host() is { } again) await PadMenu.ShowAsync(again, "Could not reload", ErrorText.Plain(error), "OK");
        }
        finally { _asking = false; }
    }

    /// <summary>Asks about each save changed in its game and in Drive at once. Also from Settings › Google Drive.</summary>
    public static async Task SettleConflictsAsync(DriveMirror mirror)
    {
        if (_asking || Host() is not { } host) return;
        _asking = true;
        try
        {
            foreach (var conflict in await mirror.SaveConflictsAsync())
            {
                var choice = await PadMenu.ShowAsync(host, $"{conflict.GameLabel}: two versions",
                    $"{conflict.GameLabel} changed in the game on this PC and on another PC before they synced. Which one should the game keep? "
                    + "The other is put in Drive's bin. Taking the other PC's makes a restore point of the game's first.",
                    new PadOption("Keep this PC's", IconPath: "check", Detail: "What the game has now."),
                    new PadOption("Take the other PC's", IconPath: "import", Detail: $"Edited elsewhere, {conflict.CopyModified.ToLocalTime():MMM d, HH:mm}."),
                    new PadOption("Decide later", IconPath: "history", Detail: "Settings › Google Drive asks again."));
                if (choice is not ("Keep this PC's" or "Take the other PC's")) return;
                if (await mirror.SettleAsync(conflict, takeCloud: choice == "Take the other PC's") is { } refused)
                    await PadMenu.ShowAsync(host, conflict.GameLabel, $"The other PC's copy was not put in the game: {refused}.", "OK");
            }
        }
        catch (Exception error) when (error is IOException or HttpRequestException or TaskCanceledException or Infrastructure.GoogleDrive.GoogleAuthException)
        {
            AppLog.Error("google", "Settling save conflicts failed", error);
            await PadMenu.ShowAsync(host, "Google Drive", error is IOException or Infrastructure.GoogleDrive.GoogleAuthException ? error.Message : "Google Drive could not be reached.", "OK");
        }
        finally { _asking = false; }
    }

    /// <summary>The root grid of the page in front.</summary>
    internal static Grid? Host()
    {
        var windows = Application.Current?.Windows;
        if (windows is not { Count: > 0 } || windows[0].Page is not { } root) return null;
        var page = root.Navigation.ModalStack.LastOrDefault() ?? (root as NavigationPage)?.CurrentPage ?? root;
        return page is ContentPage { Content: Grid { Width: > 0, Height: > 0 } host } ? host : null;
    }
}
