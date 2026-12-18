using PKForge.App.Services;

namespace PKForge.App.Views;

// Settings › Games and folders › pokeldn: downloading, updating and deleting PKForge's own copy of pokeldn,
// which runs the Bank's Sword/Shield LAN trades (LanTradeFlow).
public sealed partial class HomePage
{
    /// <summary>The pokeldn row, or null where pokeldn can't run (Android).</summary>
    private (PadOption, Func<Task<bool>>)? PokeldnRow()
    {
        if (!Pokeldn.Available) return null;
        return Pokeldn.InstalledVersion is { } version
            ? (new PadOption($"pokeldn {version}", IconPath: "eden", Detail: "Runs Sword/Shield LAN trades. Update or delete it."), Stay(ManagePokeldnAsync))
            : (new PadOption("Download pokeldn", IconPath: "download", Detail: "For Sword/Shield LAN trades from the Bank."), Stay(DownloadPokeldnAsync));
    }

    private async Task DownloadPokeldnAsync()
    {
        if (await LatestPokeldnAsync() is not { } release) return;
        var size = release.Bytes > 0 ? $", {release.Bytes >> 20} MB" : "";
        if (!await PadMenu.ConfirmAsync(_hostGrid, "Download pokeldn?",
                $"pokeldn is a free program by Decryptu that runs Sword/Shield LAN trades. PKForge downloads its Windows release ({release.Version}{size}) from GitHub and keeps it in its own folder.",
                "Download"))
            return;
        await InstallPokeldnAsync(release);
    }

    private async Task ManagePokeldnAsync()
    {
        var choice = await PadMenu.PickAsync(_hostGrid, $"pokeldn {Pokeldn.InstalledVersion}", "Runs the Bank's Sword/Shield LAN trades.",
            new PadOption("Check for an update", IconPath: "update"),
            new PadOption("Delete pokeldn", IconPath: "delete", Detail: "Download it again any time."));
        switch (choice)
        {
            case 0:
                if (await LatestPokeldnAsync() is not { } release) return;
                if (release.Version == Pokeldn.InstalledVersion)
                {
                    _viewModel.Status = $"pokeldn {release.Version} is the latest.";
                    return;
                }
                if (await PadMenu.ConfirmAsync(_hostGrid, $"Update to pokeldn {release.Version}?", null, "Update"))
                    await InstallPokeldnAsync(release);
                return;
            case 1:
                if (!await PadMenu.ConfirmAsync(_hostGrid, "Delete pokeldn?", "LAN trades need it until you download it again.", "Delete")) return;
                try
                {
                    Pokeldn.Delete();
                    _viewModel.Status = "pokeldn deleted.";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    _viewModel.Status = $"pokeldn could not be deleted: {error.Message}";
                }
                return;
        }
    }

    private async Task<Pokeldn.Release?> LatestPokeldnAsync()
    {
        try
        {
            return await Pokeldn.LatestAsync(CancellationToken.None);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            AppLog.Warn("pokeldn", $"Could not check pokeldn's releases: {error.Message}");
            _viewModel.Status = $"Couldn't reach pokeldn's releases: {error.Message}";
            return null;
        }
    }

    private async Task InstallPokeldnAsync(Pokeldn.Release release)
    {
        var overlay = LoadingOverlay.Show(_hostGrid, $"pokeldn {release.Version}", "From github.com/Decryptu/pokeldn");
        try
        {
            await Task.Run(() => Pokeldn.InstallAsync(release, overlay.Report, overlay.Cancellation.Token));
            _viewModel.Status = $"pokeldn {release.Version} is ready. Trade over LAN is in a Bank Pokémon's menu.";
        }
        catch (OperationCanceledException)
        {
            _viewModel.Status = "pokeldn download cancelled.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Error("pokeldn", "pokeldn could not be installed", error);
            _viewModel.Status = $"pokeldn could not be installed: {error.Message}";
        }
        finally
        {
            overlay.Close();
        }
    }
}
