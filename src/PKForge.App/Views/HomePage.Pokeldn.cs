using PKForge.App.Services;
using PKForge.Domain;

namespace PKForge.App.Views;

// The PokeLDN card on Home: setting up pokeldn (github.com/Decryptu/pokeldn) and its USB Wi-Fi adapter, and the
// FireRed/LeafGreen saves it backs up from the Switch (HomePage.SwitchSaves.cs). pokeldn runs the Trade menu's
// trades (TradeFlow). The keys, radio and adapter choices live in pokeldn's own settings, so setup done in
// pokeldn's app counts too.
public sealed partial class HomePage
{
    /// <summary>The PokeLDN card, or null where pokeldn can't run (Android).</summary>
    private DsCard? PokeldnCard() =>
        Pokeldn.Available ? new DsCard("wireless", "PokeLDN") { Tapped = () => _ = ShowPokeldnAsync() } : null;

    /// <summary>The PokeLDN page: one line per setup step, each with its state, then the Switch saves.</summary>
    private async Task ShowPokeldnAsync()
    {
        var at = 0;
        while (true)
        {
            var installed = Pokeldn.InstalledVersion;
            var keys = Pokeldn.Keys;
            var adapter = Ldnd.Setup;
            var adapterProblems = adapter.Problems();
            var options = new[]
            {
                new PadOption("Start a Trade", IconPath: "trade",
                    Detail: "Trade from the PokeLDN bank with any Switch game pokeldn knows: Sword/Shield live over LAN, the others over local wireless."),
                new PadOption("PokeLDN Bank", IconPath: "bank", Detail: "The Pokémon you trade with: what your trades brought, and what you added from the Bank."),
                installed is null
                    ? new PadOption("Download pokeldn", IconPath: "download", Detail: "Needed for every trade and Switch save.")
                    : new PadOption($"pokeldn {installed}", IconPath: "check", Detail: "Ready. Update or delete it."),
                new PadOption("Switch keys", IconPath: "key",
                    Detail: keys is null ? "Not chosen. Local wireless needs your Switch's prod.keys; LAN doesn't." : "Chosen."),
                new PadOption("USB Wi-Fi adapter", IconPath: "wireless",
                    Detail: adapterProblems.Count == 0 ? $"{adapter.UsbId} · {(Ldnd.Ready ? "ldnd is running" : "ready to start")}" : adapterProblems[0]),
                new PadOption("Test the adapter", IconPath: "play", Detail: "Starts ldnd and checks it opens the adapter."),
                new PadOption("FireRed/LeafGreen on the Switch", IconPath: "sdcard", Detail: "Back up the Switch's save, edit it here, put it back."),
            };
            var choice = await PadMenu.ShowAtAsync(_hostGrid, "PokeLDN",
                "Trades and FireRed/LeafGreen saves with your Switch, through pokeldn. Sword/Shield over LAN needs only pokeldn.",
                at, options);
            var index = Array.FindIndex(options, o => o.Label == choice);
            if (index < 0) return;
            at = index;
            switch (index)
            {
                case 0:
                    if (await StartTradeAsync()) return;
                    break;
                case 1:
                    if (await ShowPokeldnListAsync()) return;
                    break;
                case 2:
                    if (installed is null) await DownloadPokeldnAsync();
                    else await ManagePokeldnAsync();
                    break;
                case 3: await ChooseKeysAsync(); break;
                case 4: await ShowAdapterAsync(); break;
                case 5: await TestAdapterAsync(); break;
                case 6: await ShowSwitchSavesAsync(); break;
            }
        }
    }

    // ---- Trades PKForge plays itself ----

    private const string LinkCodeKey = TradeFlow.LinkCodeKey;

    /// <summary>Start a Trade: the Link Code, then pokeldn hosts over LAN and the PokeLDN bank opens once the Switch links.
    /// pokeldn's trade with PKForge always hosts, and hosting over local wireless is untested on Windows, so this is LAN
    /// only for now. True when it started.</summary>
    private async Task<bool> StartTradeAsync()
    {
        if (await TradeFlow.ExeAsync(_hostGrid) is not { } exe) return false;
        var games = global::PKForge.Engine.TradeGames.All;
        var which = await PadMenu.PickAsync(_hostGrid, "Start a Trade", "Which game is the Switch playing?",
            [.. games.Select(g => new PadOption(g.Name, IconPath: "game",
                Detail: g == global::PKForge.Engine.TradeGames.SwordShield ? "Over LAN: pick and offer once the Switch has linked." : "Over local wireless: pick first, then PKForge joins the Switch."))]);
        if (which is not { } gameIndex) return false;
        if (games[gameIndex] != global::PKForge.Engine.TradeGames.SwordShield) return await PickToTradeAsync(games[gameIndex]);
        if (!await PadMenu.ConfirmAsync(_hostGrid, "Start a Trade",
                "Start a Trade runs over LAN: turn on LAN mode on the Switch (Options, then L, R and the Left Stick together) and keep it on the same network as this PC. "
                + "Over local wireless PKForge can only join a trade, and Start a Trade needs to host.", "Continue"))
            return false;
        const PokeldnLink link = PokeldnLink.Lan;
        var code = Preferences.Default.Get(LinkCodeKey, "");
        while (true)
        {
            var shown = code.Length == 8 ? $"{code[..4]} {code[4..]}" : "None";
            var choice = await PadMenu.PickAsync(_hostGrid, "Link Code",
                "Your Switch searches with the same code from Y-Comm › Link Trade. With none, it finds this PC without one.",
                new PadOption($"Start with code: {shown}", IconPath: "trade"),
                new PadOption("Set the Link Code", IconPath: "rename", Detail: "8 digits; leave it empty for none."));
            if (choice is not { } picked) return false;
            if (picked == 0) break;
            var typed = await TextPopup.ShowLineAsync(_hostGrid, "Link Code", "8 digits, as on the Switch", code, "Save", numeric: true);
            if (typed is null) continue;
            if (PokeldnTrade.LinkCode(typed) is { } valid)
            {
                code = valid;
                Preferences.Default.Set(LinkCodeKey, code);
            }
            else await PadMenu.ShowAsync(_hostGrid, "Not a Link Code", "A Link Code is 8 digits.", "OK");
        }
        OnlineTradeSession session;
        try { session = OnlineTradeSession.Start(exe, link, code, null); }
        catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException or ArgumentException or InvalidOperationException)
        {
            AppLog.Error("pokeldn", "The trade could not start", error);
            await PadMenu.ShowAsync(_hostGrid, "The trade couldn't start", Domain.ErrorText.Plain(error), "OK");
            return false;
        }
        // The PokeLDN bank opens once the Switch has linked: until then there is no one to offer to.
        if (!await OnlineTradePanel.WaitForSwitchAsync(_hostGrid, session)) return false;
        await OpenPokeldnBankAsync(session);
        _viewModel.Status = "Linked: pick a Pokémon in the PokeLDN bank and choose Offer for trade.";
        return true;
    }

    /// <summary>
    /// Start a Trade for a game other than Sword/Shield: pokeldn only joins those over local wireless, and a joiner takes
    /// its offer when it starts, so the PokeLDN bank opens first; the Pokémon picked there is traded once PKForge joins
    /// the Switch (<see cref="TradeFlow.FromPokeldnBankAsync"/>). True when the bank opened.
    /// </summary>
    private async Task<bool> PickToTradeAsync(global::PKForge.Engine.TradeGame game)
    {
        if (TradeFlow.WirelessMissing() is { } missing)
        {
            await PadMenu.ShowAsync(_hostGrid, "Local wireless isn't set up",
                $"{game.Name} trades over local wireless, through the USB Wi-Fi adapter. {missing}", "OK");
            return false;
        }
        var services = IPlatformApplication.Current!.Services;
        var view = new PokeldnBankView(services.GetRequiredService<ISaveEngine>());
        await view.ReloadAsync();
        if (view.Count == 0)
        {
            await PadMenu.ShowAsync(_hostGrid, "The PokeLDN bank is empty",
                "Put Pokémon in it first: open PokeLDN Bank and choose Add from the Bank.", "OK");
            return false;
        }
        await Navigation.PushAsync(PairedBoxPage.ForPokeldnPick(services, view, game));
        _viewModel.Status = $"Pick a Pokémon in the PokeLDN bank and choose Trade it: PKForge then joins {game.Name}.";
        return true;
    }

    /// <summary>
    /// PokeLDN Bank, when no trade is on: its Pokémon as a plain list, each with its summary and Release, and Add from the
    /// Bank first (the Bank beside it, to copy Pokémon in). The boxes show only in a trade. True when it left for another page.
    /// </summary>
    private async Task<bool> ShowPokeldnListAsync()
    {
        var services = IPlatformApplication.Current!.Services;
        var view = new PokeldnBankView(services.GetRequiredService<ISaveEngine>());
        var names = services.GetRequiredService<IGameDataService>().SpeciesNames;
        while (true)
        {
            await view.ReloadAsync();
            var entries = view.GetAll().OrderBy(e => e.Box).ThenBy(e => e.Slot).ToList();
            var options = new List<PadOption> { new("Add from the Bank", IconPath: "copy", Detail: "The Bank beside it: copy Pokémon in to trade them.") };
            foreach (var entry in entries)
            {
                var info = entry.Info;
                var species = (uint)info.Species < (uint)names.Count ? names[info.Species] : $"#{info.Species}";
                var game = info.SourceName.StartsWith("PokeLDN (", StringComparison.Ordinal) ? info.SourceName[9..^1] : info.SourceName;
                options.Add(new PadOption(info.Nickname, Detail: $"{species} · Lv. {info.Level} · {game}"));
            }
            var picked = await PadMenu.PickAsync(_hostGrid, "PokeLDN Bank",
                entries.Count == 0 ? "Empty. Add Pokémon from the Bank to trade them; what your trades bring lands here too."
                    : $"{entries.Count} Pokémon. Start a Trade shows them in boxes for the game you trade with.",
                [.. options]);
            if (picked is not { } index) return false;
            if (index == 0)
            {
                await Navigation.PushAsync(PairedBoxPage.ForPokeldnBank(services, view, null));
                return true;
            }
            await PokeldnMonAsync(view, entries, index - 1);
        }
    }

    /// <summary>One PokeLDN bank Pokémon from the list: its summary, or Release.</summary>
    private async Task PokeldnMonAsync(PokeldnBankView view, IReadOnlyList<BankEntry> entries, int index)
    {
        var entry = entries[index];
        var choice = await PadMenu.ShowAsync(_hostGrid, entry.Info.Nickname, null,
            new PadOption("Check Summary", IconPath: "info"), new PadOption("Release", IconPath: "release"));
        switch (choice)
        {
            case "Check Summary":
            {
                var services = IPlatformApplication.Current!.Services;
                var engine = services.GetRequiredService<ISaveEngine>();
                var summaries = services.GetRequiredService<IMonSummaryService>();
                var deck = new SummaryDeck(entries.Count, _ => true, index,
                    (i, legality) => SummaryLoaders.FromBank(view, engine, summaries, entries[i], legality), "PokeLDN Bank");
                await MonSummaryScreen.ShowAsync(_hostGrid, services.GetRequiredService<ISpriteService>(), deck);
                break;
            }
            case "Release":
                if (!await PadMenu.ConfirmAsync(_hostGrid, $"Release {entry.Info.Nickname}?",
                        "Its file is deleted from pokeldn's Received folder. This can't be undone.", "Release"))
                    return;
                try
                {
                    await view.ReleaseAsync(entry.Id);
                    _viewModel.Status = $"{entry.Info.Nickname} was released.";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    await PadMenu.ShowAsync(_hostGrid, "It couldn't be released", error.Message, "OK");
                }
                break;
        }
    }

    /// <summary>The PokeLDN bank beside the Bank, with <paramref name="trade"/> running on it when given.</summary>
    private async Task OpenPokeldnBankAsync(OnlineTradeSession? trade)
    {
        var services = IPlatformApplication.Current!.Services;
        var view = new PokeldnBankView(services.GetRequiredService<ISaveEngine>());
        await view.ReloadAsync();
        if (view.Count == 0 && trade is null)
        {
            await PadMenu.ShowAsync(_hostGrid, "The PokeLDN bank is empty",
                $"Pokémon your trades bring land in pokeldn's Received folder ({view.Folder}) and show here.", "OK");
            return;
        }
        await Navigation.PushAsync(PairedBoxPage.ForPokeldnBank(services, view, trade));
    }

    // ---- pokeldn itself ----

    private async Task DownloadPokeldnAsync()
    {
        if (await LatestPokeldnAsync() is not { } release) return;
        var size = release.Bytes > 0 ? $", {release.Bytes >> 20} MB" : "";
        if (!await PadMenu.ConfirmAsync(_hostGrid, "Download pokeldn?",
                $"pokeldn is a free program by Decryptu that trades with Switch games. PKForge downloads its Windows release ({release.Version}{size}) from GitHub and keeps it in its own folder.",
                "Download"))
            return;
        await InstallPokeldnAsync(release);
    }

    private async Task ManagePokeldnAsync()
    {
        var choice = await PadMenu.PickAsync(_hostGrid, $"pokeldn {Pokeldn.InstalledVersion}", "Runs the trades and Switch saves.",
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
                if (!await PadMenu.ConfirmAsync(_hostGrid, "Delete pokeldn?", "Trades and Switch saves need it until you download it again.", "Delete")) return;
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
            _viewModel.Status = $"pokeldn {release.Version} is ready. Trade is in a Bank Pokémon's menu.";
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

    // ---- the Switch's keys ----

    private async Task ChooseKeysAsync()
    {
        var keys = Pokeldn.Keys;
        var message = "Local wireless needs the keys dumped from your own Switch (prod.keys). PKForge keeps only where the file is, "
            + "in pokeldn's settings, and never copies or reads it; pokeldn reads it when a session starts.";
        var choice = await PadMenu.PickAsync(_hostGrid, "Switch keys", message,
            new PadOption(keys is null ? "Choose prod.keys" : "Choose another file", IconPath: "file", Detail: keys),
            new PadOption("Forget the file", IconPath: "clear", Detail: "Local wireless stops until you choose one again."));
        switch (choice)
        {
            case 0:
                FileResult? picked;
                try { picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Your Switch's prod.keys" }); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    _viewModel.Status = $"The file couldn't be chosen: {error.Message}";
                    return;
                }
                if (picked?.FullPath is not { Length: > 0 } path) return;
                if (!path.EndsWith(".keys", StringComparison.OrdinalIgnoreCase)
                    && !await PadMenu.ConfirmAsync(_hostGrid, "Use this file?", $"{picked.FileName} isn't a .keys file. pokeldn expects prod.keys.", "Use it"))
                    return;
                SaveChoices(Pokeldn.Choices with { Keys = path }, "Switch keys chosen.");
                return;
            case 1:
                SaveChoices(Pokeldn.Choices with { Keys = "" }, "Switch keys forgotten.");
                return;
        }
    }

    /// <summary>Writes the choices into pokeldn's settings, saying so, or why not.</summary>
    private void SaveChoices(PokeldnChoices choices, string done)
    {
        try
        {
            Pokeldn.Choices = choices;
            _viewModel.Status = done;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("pokeldn", "pokeldn's settings could not be written", error);
            _viewModel.Status = $"pokeldn's settings couldn't be saved: {error.Message}";
        }
    }

    // ---- the USB Wi-Fi adapter ----

    private async Task ShowAdapterAsync()
    {
        var at = 0;
        while (true)
        {
            var setup = Ldnd.Setup;
            var packed = setup.Firmware is null ? LdndSetup.PackedFirmware(Pokeldn.LdndFolder) : null;
            var options = new[]
            {
                new PadOption("How to set it up", IconPath: "info", Detail: "What to download, Zadig, and which adapters work."),
                new PadOption("Open the ldnd folder", IconPath: "folder", Detail: Pokeldn.LdndFolder),
                new PadOption("ldnd.exe", IconPath: "file", Detail: setup.Exe ?? "Not found: put it in the ldnd folder, or choose it."),
                new PadOption("linux-firmware", IconPath: "folder",
                    Detail: setup.Firmware ?? (packed is not null ? $"{Path.GetFileName(packed)} is still zipped: unzip it there." : "Not found: unzip a release into the ldnd folder, or choose it.")),
                new PadOption("Adapter", IconPath: "wireless", Detail: setup.UsbId.Length > 0 ? setup.UsbId : "Not chosen."),
                new PadOption("ldnd's output", IconPath: "report", Detail: Ldnd.Running ? "Running." : Ldnd.Output.Count > 0 ? "Stopped." : "Not started yet."),
            };
            var choice = await PadMenu.ShowAtAsync(_hostGrid, "USB Wi-Fi adapter",
                "Local wireless without a radio board: ldnd runs the adapter's Linux driver on Windows and lends it to pokeldn.", at, options);
            var index = Array.FindIndex(options, o => o.Label == choice);
            if (index < 0) return;
            at = index;
            switch (index)
            {
                case 0: await ShowAdapterHelpAsync(); break;
                case 1: OpenFolder(Pokeldn.LdndFolder); break;
                case 2: await ChooseLdndExeAsync(); break;
                case 3: await ChooseFirmwareAsync(); break;
                case 4: await ChooseAdapterAsync(); break;
                case 5: await ShowLdndOutputAsync(); break;
            }
        }
    }

    private Task<string?> ShowAdapterHelpAsync() => PadMenu.ShowAsync(_hostGrid, "Setting up the adapter",
        "1. Download ldnd.exe (github.com/unlimitedcoder2/ldnd, Releases), Zadig (zadig.akeo.ie) and a linux-firmware release "
        + "(gitlab.com/kernel-firmware/linux-firmware, Tags). Put ldnd.exe in the ldnd folder and unzip the firmware there.\n"
        + "2. In Zadig, Options → List All Devices, and untick Ignore Hubs or Composite Parents. Pick the adapter's entry without an "
        + "interface number, choose WinUSB and Replace Driver, then unplug it and plug it back in. Windows can't use the adapter "
        + "for internet until its own driver is restored in Device Manager.\n"
        + "3. Pick the adapter here, then Test the adapter.\n\n"
        + "Known to work: TP-Link Archer T2U Nano, Archer T3U, ALFA AWUS036ACHM. Known not to: TP-Link Archer T2UB Nano.",
        "OK");

    private static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false })?.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn("pokeldn", $"The folder could not be opened: {error.Message}");
        }
    }

    private async Task ChooseLdndExeAsync()
    {
        var choice = await PadMenu.PickAsync(_hostGrid, "ldnd.exe", "PKForge uses the one in the ldnd folder unless you choose another.",
            new PadOption("Choose ldnd.exe", IconPath: "file"),
            new PadOption("Use the ldnd folder's", IconPath: "folder"));
        if (choice == 1)
        {
            SaveChoices(Pokeldn.Choices with { LdndExe = "" }, "Using the ldnd folder's ldnd.exe.");
            return;
        }
        if (choice != 0) return;
        FileResult? picked;
        try { picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "ldnd.exe" }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { return; }
        if (picked?.FullPath is not { Length: > 0 } path) return;
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            await PadMenu.ShowAsync(_hostGrid, "Not a program", $"{picked.FileName} isn't ldnd.exe.", "OK");
            return;
        }
        Ldnd.Stop();
        SaveChoices(Pokeldn.Choices with { LdndExe = path }, "ldnd.exe chosen.");
    }

    private async Task ChooseFirmwareAsync()
    {
        var choice = await PadMenu.PickAsync(_hostGrid, "linux-firmware", "PKForge uses the newest linux-firmware folder in the ldnd folder unless you choose another.",
            new PadOption("Choose the folder", IconPath: "folder"),
            new PadOption("Use the ldnd folder's", IconPath: "folder"));
        if (choice == 1)
        {
            SaveChoices(Pokeldn.Choices with { LdndFirmware = "" }, "Using the ldnd folder's firmware.");
            return;
        }
        if (choice != 0) return;
        var folders = IPlatformApplication.Current?.Services.GetService<IFolderPicker>();
        if (folders is null || await folders.PickFolderAsync() is not { } folder) return;
        var root = LdndSetup.FirmwareRoot(folder.TreeId);
        if (!File.Exists(Path.Combine(root, "WHENCE")))
        {
            await PadMenu.ShowAsync(_hostGrid, "Not a firmware release", "Choose the linux-firmware folder with the WHENCE file in it.", "OK");
            return;
        }
        Ldnd.Stop();
        SaveChoices(Pokeldn.Choices with { LdndFirmware = root }, "Firmware folder chosen.");
    }

    private async Task ChooseAdapterAsync()
    {
#if WINDOWS
        var devices = await Task.Run(() => PKForge.App.Platforms.Windows.WindowsUsbDevices.List());
        var options = devices.Select(d => new PadOption(d.Name, IconPath: d.LooksLikeWifi ? "wireless" : "sdcard",
                Detail: d.OnZadigDriver ? $"{d.UsbId} · on {d.Driver}, ready for ldnd" : $"{d.UsbId} · still on its Windows driver: replace it with WinUSB in Zadig"))
            .Append(new PadOption("Type its USB ID", IconPath: "rename", Detail: "VID:PID, as Zadig shows it."))
            .ToArray();
        var choice = await PadMenu.PickAsync(_hostGrid, "Which adapter?",
            devices.Count == 0 ? "No adapter on WinUSB is plugged in. Plug it in, replace its driver in Zadig, then look again." : "Plugged in now:",
            options);
        if (choice is not { } picked) return;
        string usbId;
        if (picked < devices.Count)
        {
            var device = devices[picked];
            if (!device.OnZadigDriver)
            {
                await PadMenu.ShowAsync(_hostGrid, "Zadig first",
                    $"{device.Name} is still on its Windows driver. In Zadig, replace it with WinUSB (on the entry without an interface number), unplug it and plug it back in.", "OK");
                return;
            }
            usbId = device.UsbId;
        }
        else
        {
            var typed = await TextPopup.ShowLineAsync(_hostGrid, "Adapter's USB ID", "e.g. 2357:011E", Pokeldn.Choices.LdndUsb, "Use it");
            if (typed is null) return;
            usbId = LdndSetup.NormalUsbId(typed);
            if (usbId.Length == 0)
            {
                await PadMenu.ShowAsync(_hostGrid, "Not a USB ID", "Type it as VID:PID, four letters or digits each, as Zadig shows it.", "OK");
                return;
            }
        }
        // ldnd holds one adapter: a different one needs it started again.
        if (!string.Equals(usbId, Ldnd.Setup.UsbId, StringComparison.OrdinalIgnoreCase)) Ldnd.Stop();
        SaveChoices(Pokeldn.Choices with { LdndUsb = usbId, Radio = PokeldnChoices.AdapterRadio }, $"Adapter {usbId} chosen.");
#else
        await Task.CompletedTask;
#endif
    }

    private async Task TestAdapterAsync()
    {
        var overlay = LoadingOverlay.Show(_hostGrid, "Testing the adapter", "Starting ldnd and waiting for it to open the adapter (up to 30 seconds)…");
        string? failed;
        try
        {
            failed = await Ldnd.EnsureReadyAsync(line => overlay.Report(line, 0), overlay.Cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            overlay.Close();
        }
        if (failed is null)
            await PadMenu.ShowAsync(_hostGrid, "The adapter works", "ldnd opened the adapter. Local wireless trades and Switch saves can use it now.", "OK");
        else
            await PadMenu.ShowAsync(_hostGrid, "The adapter didn't start", failed, "OK");
    }

    private Task<string?> ShowLdndOutputAsync()
    {
        var lines = Ldnd.Output;
        return PadMenu.ShowAsync(_hostGrid, "ldnd's output",
            lines.Count == 0 ? "ldnd hasn't been started by PKForge yet." : string.Join("\n", lines.TakeLast(25)), "OK");
    }
}
