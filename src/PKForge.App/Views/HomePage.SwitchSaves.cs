using PKForge.App.Services;
using PKForge.Domain;

namespace PKForge.App.Views;

// FireRed/LeafGreen on the Switch, from the PokeLDN page and the save's own cartridge: pokeldn backs the Switch's
// save up into one file per game, which goes on Home's shelf and opens like any FireRed/LeafGreen save, and puts
// that same file back on the Switch (PokeldnSaves). Over local wireless, so it needs the keys and the adapter.
public sealed partial class HomePage
{
    private static string SwitchSavesFolder => Path.Combine(FileSystem.AppDataDirectory, "pokeldn", "saves");

    private static string SwitchSavePath(SwitchGbaGame game) => Path.Combine(SwitchSavesFolder, PokeldnSaves.FileName(game));

    /// <summary>FireRed and LeafGreen, each with when it was last backed up.</summary>
    private async Task ShowSwitchSavesAsync()
    {
        var games = Enum.GetValues<SwitchGbaGame>();
        var options = games.Select(game =>
        {
            var path = SwitchSavePath(game);
            return new PadOption($"{PokeldnSaves.Name(game)} (Switch)", IconPath: "sdcard",
                Detail: File.Exists(path) ? $"Backed up {File.GetLastWriteTime(path):d MMM yyyy, HH:mm}. On Home." : "Not backed up yet.");
        }).ToArray();
        var choice = await PadMenu.PickAsync(_hostGrid, "FireRed/LeafGreen on the Switch",
            "Back up the Switch's save into PKForge, edit it from Home like any save, then put it back.", options);
        if (choice is { } picked) await SwitchSaveMenuAsync(games[picked]);
    }

    /// <summary>One game's Switch save: back it up, or put PKForge's file back on the Switch.</summary>
    private async Task SwitchSaveMenuAsync(SwitchGbaGame game)
    {
        var path = SwitchSavePath(game);
        var exists = File.Exists(path);
        var options = new List<PadOption>
        {
            new("Back up from the Switch", IconPath: "download",
                Detail: exists ? "Replaces PKForge's file; the one it replaces stays in Restore points." : "Copies the Switch's save here and puts it on Home."),
        };
        if (exists) options.Add(new("Put back on the Switch", IconPath: "send", Detail: "Writes PKForge's file to the Switch; the game loads and saves it."));
        var choice = await PadMenu.PickAsync(_hostGrid, $"{PokeldnSaves.Name(game)} (Switch)", null, [.. options]);
        switch (choice)
        {
            case 0: await BackUpSwitchSaveAsync(game); break;
            case 1: await RestoreSwitchSaveAsync(game); break;
        }
    }

    /// <summary>Backs the Switch's save up over PKForge's file (keeping the old one as a restore point) and puts
    /// it on Home the first time.</summary>
    private async Task BackUpSwitchSaveAsync(SwitchGbaGame game)
    {
        if (await SwitchSaveReadyAsync() is not { } run) return;
        var path = SwitchSavePath(game);
        var incoming = path + ".new";
        var partial = Path.Combine(SwitchSavesFolder, $".partial-{PokeldnSaves.Name(game)}");
        Directory.CreateDirectory(SwitchSavesFolder);
        Directory.CreateDirectory(partial);
        TryDeleteFile(incoming);
        var failed = await RunSwitchSaveAsync($"Backing up {PokeldnSaves.Name(game)}", run.Exe,
            PokeldnSaves.Backup(game, run.Keys, incoming, partial));
        if (failed is not null)
        {
            await PadMenu.ShowAsync(_hostGrid, "The backup didn't finish", $"{failed} PKForge's file is unchanged. Run it again: it goes on from where it stopped.", "OK");
            return;
        }

        var services = IPlatformApplication.Current!.Services;
        var engine = services.GetRequiredService<ISaveEngine>();
        try
        {
            var bytes = await File.ReadAllBytesAsync(incoming);
            if (bytes.Length != PokeldnSaves.SaveSize || engine.TryDescribe(bytes, PokeldnSaves.FileName(game)) is null)
            {
                await PadMenu.ShowAsync(_hostGrid, "The backup can't be read",
                    $"pokeldn finished, but what it copied isn't a {PokeldnSaves.Name(game)} save PKForge can open. PKForge's file is unchanged.", "OK");
                return;
            }
            var first = !File.Exists(path);
            if (!first)
            {
                // The file it replaces becomes a restore point of that same save.
                var snapshot = await Task.Run(async () => engine.Open(await File.ReadAllBytesAsync(path), PokeldnSaves.FileName(game)));
                await services.GetRequiredService<IBackupService>().CreateAsync(snapshot, "Before a new backup from the Switch", path);
            }
            File.Move(incoming, path, overwrite: true);
            TryDeleteDirectory(partial);
            await _viewModel.LinkOwnFileAsync(path, PokeldnSaves.FileName(game));
            _viewModel.Status = first
                ? $"{PokeldnSaves.Name(game)} backed up from the Switch. It's on Home as {PokeldnSaves.Name(game)} (Switch)."
                : $"{PokeldnSaves.Name(game)} backed up again. The previous copy is in Restore points.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            AppLog.Error("pokeldn", "The Switch save backup could not be kept", error);
            await PadMenu.ShowAsync(_hostGrid, "The backup couldn't be kept", Domain.ErrorText.Plain(error), "OK");
        }
    }

    /// <summary>Puts PKForge's file back on the Switch, after a confirm.</summary>
    private async Task RestoreSwitchSaveAsync(SwitchGbaGame game)
    {
        var path = SwitchSavePath(game);
        if (!File.Exists(path)) return;
        if (!await PadMenu.ConfirmAsync(_hostGrid, $"Put {PokeldnSaves.Name(game)} back on the Switch?",
                $"The Switch's {PokeldnSaves.Name(game)} save is replaced by PKForge's file (last changed {File.GetLastWriteTime(path):d MMM yyyy, HH:mm}). "
                + "Back it up first if the Switch has progress PKForge's file doesn't.", "Put it back"))
            return;
        if (await SwitchSaveReadyAsync() is not { } run) return;
        var failed = await RunSwitchSaveAsync($"Putting {PokeldnSaves.Name(game)} back", run.Exe, PokeldnSaves.Restore(game, run.Keys, path));
        if (failed is null) _viewModel.Status = $"{PokeldnSaves.Name(game)} is back on the Switch.";
        else await PadMenu.ShowAsync(_hostGrid, "It didn't finish", $"{failed} The Switch keeps the save it had unless the game said it saved.", "OK");
    }

    /// <summary>pokeldn, the keys and a running adapter; null (having said what's missing) without them.</summary>
    private async Task<(string Exe, string Keys)?> SwitchSaveReadyAsync()
    {
        if (Pokeldn.Exe is not { } exe)
        {
            await PadMenu.ShowAsync(_hostGrid, "pokeldn is needed", "Download it from the PokeLDN page first.", "OK");
            return null;
        }
        if (TradeFlow.WirelessMissing() is { } missing)
        {
            await PadMenu.ShowAsync(_hostGrid, "Local wireless isn't set up", $"{missing} Set it up on the PokeLDN page.", "OK");
            return null;
        }
        var steps = string.Join("\n", PokeldnSaves.Steps.Select((step, i) => $"{i + 1}. {step}"));
        if (!await PadMenu.ConfirmAsync(_hostGrid, "On the Switch", steps, "Start")) return null;
        if (!await TradeFlow.AdapterReadyAsync(_hostGrid)) return null;
        return Pokeldn.Keys is { } keys ? (exe, keys) : null;
    }

    /// <summary>Runs pokeldn with its last line on screen; null when it finished, else why not.</summary>
    private async Task<string?> RunSwitchSaveAsync(string title, string exe, IReadOnlyList<string> args)
    {
        var overlay = LoadingOverlay.Show(_hostGrid, title, "Waiting for the Switch to pick POKELDN…");
        try
        {
            var exit = await Pokeldn.RunAsync(exe, args, line =>
            {
                AppLog.Info("pokeldn", line);
                if (line.Trim().Length > 0) overlay.Report(line.Trim(), 0);
            }, overlay.Cancellation.Token, $"{PokeldnChoices.AdapterRadio}:");
            AppLog.Info("pokeldn", $"{title}: pokeldn ended with {exit}");
            return overlay.Cancellation.IsCancellationRequested ? "Stopped." : PokeldnSaves.Failure(exit);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Error("pokeldn", "pokeldn could not run", error);
            return $"pokeldn could not run: {error.Message}";
        }
        finally
        {
            overlay.Close();
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
