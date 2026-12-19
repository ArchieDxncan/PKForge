using PKForge.App.Services;
using PKForge.App.ViewModels;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Home;

namespace PKForge.App.Views;

/// <summary>
/// Trade: Pokémon go to a Switch game through pokeldn (<see cref="Pokeldn"/>), one per trade, and what the Switch
/// sends back comes into the Bank. The game is picked from those the Pokémon can go to (<see cref="TradeGames"/>):
/// Sword/Shield over its LAN mode or over local wireless (<see cref="PokeldnTrade"/>), every other game over local
/// wireless through the USB Wi-Fi adapter (<see cref="PokeldnGames"/>, <see cref="Ldnd"/>). PKForge hosts or joins, as
/// the player picks: some games link one way, some the other.
/// <list type="bullet">
/// <item>From the Bank: each is made as Send to game makes it (its HOME form for a Switch game). What comes back
/// takes the traded Pokémon's slot, as in a real trade, and nothing is ever discarded.</item>
/// <item>From the Transfer Bank (Sword/Shield only): the updated copy is remade for Sword/Shield from HOME's own copy,
/// so it keeps HOME's tracker; once traded it waits for HOME. When what comes back is the old copy of that same Pokémon
/// (the one the Switch held), it is discarded; anything else is banked.</item>
/// </list>
/// Every offer is imported into a blank save of the game and checked there first, so only a Pokémon the game would
/// take legally goes out. Each run writes what came back into a folder of its own: a new file there is a finished trade.
/// </summary>
internal static class TradeFlow
{
    private const string Game = "Sword/Shield";

    /// <summary>The Link Code the trades use (8 digits, or empty for none), set from PokeLDN on Home.</summary>
    internal const string LinkCodeKey = "pokeldn_link_code";

    /// <summary>One Pokémon going out. <c>Make</c> gives its copy to offer in the picked game (any format, made the
    /// game's own here) or why it can't go; it runs off the main thread. <c>Original</c> is the record as it is now,
    /// whose game decides where it can go.</summary>
    private sealed record Outgoing(string Nickname, string Source, Func<(byte[] Data, string? Format)> Original,
        Func<TradeGame, (byte[]? Data, string? Format, string? Refusal)> Make, BankEntry? FromBank = null, ulong? Tracker = null);

    /// <summary>Trades Bank Pokémon; returns the line for the status bar, or null when nothing was tried.</summary>
    public static Task<string?> FromBankAsync(Grid host, IBankService bank, IReadOnlyList<BankEntry> entries) =>
        RunAsync(host, bank, [.. entries.Select(entry => new Outgoing(entry.Info.Nickname, entry.Info.SourceName,
            () => (bank.GetData(entry.Id), entry.Info.Format), game =>
        {
            var (data, format) = BankHomeForms.ForGame(entry, bank.GetData(entry.Id), TradeGames.Generation(game), game.Name);
            return (data, format, null);
        }, FromBank: entry))], fromTransfer: null, TradeGames.All);

    /// <summary>Trades the Transfer Bank's updated copy of one HOME Pokémon; returns the status line, or null.</summary>
    public static Task<string?> FromTransferAsync(Grid host, IBankService bank, TransferBankView view, HomeTrackerService tracking,
        TransferBankItem item) =>
        RunAsync(host, bank, [new Outgoing(item.Copy.Nickname, $"{item.GameName}, updated for HOME", () => (item.Copy.Data, item.Copy.Format), toGame =>
        {
            if (tracking.Entity(item.Tracker) is not { } home) return (null, null, "PKForge's copy of this HOME Pokémon could not be read.");
            var copy = TransferBankBuilder.ForSwordShield(home, item.Copy, out _, out var refusal);
            return (copy?.Data, copy?.Format, refusal ?? (copy is null ? $"{item.Copy.Nickname} can't go to {Game}." : null));
        }, Tracker: item.Tracker)], fromTransfer: (view, tracking), [TradeGames.SwordShield]);

    /// <summary>
    /// Trades one Pokémon of the PokeLDN bank with <paramref name="game"/> (Start a Trade, for a game other than
    /// Sword/Shield): PKForge joins the Switch over local wireless, and what comes back takes its slot in the PokeLDN bank.
    /// Returns the status line, or null when nothing was tried.
    /// </summary>
    public static Task<string?> FromPokeldnBankAsync(Grid host, PokeldnBankView view, BankEntry entry, TradeGame game) =>
        RunAsync(host, view, [new Outgoing(entry.Info.Nickname, entry.Info.SourceName, () => (view.GetData(entry.Id), entry.Info.Format),
            _ => (view.GetData(entry.Id), entry.Info.Format, null), FromBank: entry)], fromTransfer: null, [game], preset: game, pokeldnBank: view);

    /// <summary>
    /// Trades a Pokémon of an open save with the same game on the Switch (a Violet save's Pokémon: Scarlet/Violet).
    /// <paramref name="settle"/> gets what came over (its bytes and format) and puts it where the traded one was,
    /// returning the status line. Returns the status line, or null when nothing was tried.
    /// </summary>
    public static Task<string?> FromSaveAsync(Grid host, IBankService bank, string nickname, string source, byte[] data, string? format,
        TradeGame game, bool? leafGreen, Func<byte[], string, Task<string>> settle, string? receiver = null) =>
        RunAsync(host, bank, [new Outgoing(nickname, source, () => (data, format), _ => (data, format, null))], fromTransfer: null, [game],
            preset: game, presetLeafGreen: leafGreen, receiver: receiver, toSave: async received =>
            {
                var files = ReceivedFiles(received);
                if (files.Count == 0) return $"Traded {nickname}, but what came over could not be found: anything there is in {received}.";
                var path = files[0];
                var got = await File.ReadAllBytesAsync(path);
                return await settle(got, Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
            });

    /// <summary>The Switch game an open save trades as through pokeldn (Windows, with pokeldn downloaded), or null.</summary>
    internal static (TradeGame Game, bool? LeafGreen)? GameOfSave(ISaveEngineSession? session) =>
        Pokeldn.Available && session is not null ? TradeGames.ForSave(session.Snapshot.Format, session.GameNames) : null;

    /// <summary>
    /// Trades a save's Pokémon (<paramref name="box"/>, <paramref name="slot"/>) with the same game on the Switch: what
    /// comes back takes its slot, in one safe write; when it can't go in the save, it goes into the Bank and the slot
    /// empties. A locked Pokémon stays. Returns the status line, or null when nothing was tried.
    /// </summary>
    internal static async Task<string?> FromSaveSlotAsync(Grid host, BoxBrowserViewModel save, ISaveEngineSession session, string? documentId,
        int box, int slot, string nickname)
    {
        if (GameOfSave(session) is not { } trading) return null;
        if (HardcoreMode.Blocks(SaveAction.Move, out var blocked)) return blocked;
        var services = IPlatformApplication.Current?.Services;
        if (services?.GetService<IBankService>() is not { } bank || services.GetService<ISaveEngine>() is not { } engine) return null;
        if (documentId is not null && services.GetService<ProtectionStore>() is { } protection
            && !protection.CanRelease(documentId, box, slot, session.GetRngInfo(box, slot).Pid))
            return $"{nickname} is locked. Unlock it first.";
        var game = trading.Game;
        var export = session.ExportSlot(box, slot);
        return await FromSaveAsync(host, bank, nickname, save.ConnectedName, export.Data, export.Format, game, trading.LeafGreen,
            (got, format) => IntoSaveSlotAsync(save, bank, engine, game, box, slot, nickname, got, format), Receiver(session));
    }

    /// <summary>The save's trainer, who a Pokémon arriving in it arrived with; null when it can't be read.</summary>
    internal static string? Receiver(ISaveEngineSession session)
    {
        try { return session.GetTrainer().Name is { Length: > 0 } name ? name : null; }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or ArgumentException) { return null; }
    }

    /// <summary>
    /// What came over in a trade (<paramref name="record"/>, of <paramref name="format"/>), evolved as its game evolves
    /// a Pokémon arriving for <paramref name="partner"/> (the species it was traded for): Haunter into Gengar, Onix
    /// holding a Metal Coat into Steelix, Karrablast for Shelmet. <paramref name="receiver"/> is who it arrived with.
    /// Null when it doesn't evolve (or can't be read).
    /// </summary>
    internal static TradeEvolved? EvolveArrival(ISaveEngine engine, byte[] record, string format, int partner, string? receiver)
    {
        if (IPlatformApplication.Current?.Services.GetService<IEvolutionService>() is not { } evolutions) return null;
        try
        {
            var evolved = TradeEvolution.Evolve(engine, evolutions, record, format, partner, receiver);
            if (evolved is not null) AppLog.Info("trade", $"On arriving: {evolved.Message}");
            return evolved;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IndexOutOfRangeException or NotSupportedException)
        {
            AppLog.Error("trade", "What came over couldn't be checked for a trade evolution", error);
            return null;
        }
    }

    /// <summary>The evolution scene for what evolved on arriving (in words with Animations not on Full).</summary>
    internal static async Task PlayEvolutionAsync(Grid host, TradeEvolved evolved)
    {
        var choice = new EvolutionChoice(new EvolutionRequest(evolved.Option.Id), evolved.Plan, evolved.Option);
        if (MotionSetting.Decorative && IPlatformApplication.Current?.Services.GetService<ISpriteService>() is { } sprites)
            await EvolutionOverlay.PlayAsync(host, choice, sprites);
        else
            await PadMenu.ShowAsync(host, "Congratulations!", evolved.Message, "OK");
    }

    /// <summary>
    /// What came over in a trade of a save's Pokémon (<paramref name="box"/>, <paramref name="slot"/>; box -1 the party)
    /// takes its place, in one safe write; when it can't go in the save, it goes into the Bank and the slot empties.
    /// Returns the status line.
    /// </summary>
    internal static async Task<string> IntoSaveSlotAsync(BoxBrowserViewModel save, IBankService bank, ISaveEngine engine, TradeGame game,
        int box, int slot, string nickname, byte[] got, string format)
    {
        var name = engine.TryDescribeEntity(got, $"{game.Name} (trade)", format) is { } info ? info.Nickname : "what came over";
        string? refusal = null;
        var placed = await save.RunMutationAsync(s =>
            BankTransfers.TryReplace(s, box, slot, got, out refusal, format)
                ? new GenerationOutcome(true, $"Traded {nickname} for {name}.")
                : new GenerationOutcome(false, refusal ?? $"{name} can't go in this save."),
            slot, changeDescription: $"Trade {nickname} for {name} ({BoxBrowserViewModel.SlotLabel(box, slot)})", action: SaveAction.Move);
        if (placed) return $"Traded {nickname} for {name}: it took {nickname}'s slot.";
        // It can't go in the slot: it is kept in the Bank, and the traded Pokémon still leaves the save.
        if (engine.TryDescribeEntity(got, $"{game.Name} (trade)", format) is { } banked) bank.Add(got, banked);
        await save.RunMutationAsync(s =>
        {
            s.ReleaseSlot(box, slot);
            return new GenerationOutcome(true, $"Traded {nickname}.");
        }, slot, changeDescription: $"Trade {nickname} away ({BoxBrowserViewModel.SlotLabel(box, slot)})", action: SaveAction.Move);
        return $"Traded {nickname} for {name}. It couldn't go in this save ({refusal}), so it is in the Bank.";
    }

    private static async Task<string?> RunAsync(Grid host, IBankService bank, IReadOnlyList<Outgoing> outgoing,
        (TransferBankView View, HomeTrackerService Tracking)? fromTransfer, IReadOnlyList<TradeGame> wired,
        TradeGame? preset = null, PokeldnBankView? pokeldnBank = null, bool? presetLeafGreen = null,
        Func<string, Task<string>>? toSave = null, string? receiver = null)
    {
        if (outgoing.Count == 0) return null;
        if (outgoing.Count > 6) return "A trade session takes at most 6 Pokémon: mark fewer.";
        var services = IPlatformApplication.Current?.Services;
        if (services?.GetService<ISaveEngine>() is not { } engine || services.GetService<ILegalityService>() is not { } legality)
            return null;
        if (await ExeAsync(host) is not { } exe) return null;

        TradeGame game;
        if (preset is not null)
        {
            var (data, format) = outgoing[0].Original();
            if (!TradeGames.For(data, format).Contains(preset))
            {
                await PadMenu.ShowAsync(host, "It can't go there",
                    $"{outgoing[0].Nickname} can't go to {preset.Name}: its own game is newer, or HOME doesn't link the two.", new PadOption("OK"));
                return null;
            }
            game = preset;
        }
        else if (await PickGameAsync(host, engine, legality, outgoing, wired) is { } chosenGame) game = chosenGame;
        else return null;
        var swordShield = game == TradeGames.SwordShield;
        PokeldnLink link;
        if (swordShield)
        {
            if (await PickLinkAsync(host) is not { } picked) return null;
            link = picked;
        }
        else if (WirelessMissing() is { } missing)
        {
            await PadMenu.ShowAsync(host, "Local wireless isn't set up",
                $"{game.Name} trades over local wireless, through the USB Wi-Fi adapter. {missing} Set it up in PokeLDN → Setup on Home.", new PadOption("OK"));
            return null;
        }
        else link = PokeldnLink.Wireless;
        var leafGreen = presetLeafGreen ?? false;
        if (game == TradeGames.FireRedLeafGreen && presetLeafGreen is null)
        {
            var which = await PadMenu.PickAsync(host, $"{game.Name} trade", "Which game is the Switch playing?",
                new PadOption("FireRed", IconPath: "game"), new PadOption("LeafGreen", IconPath: "game"));
            if (which is not { } version) return null;
            leafGreen = version == 1;
        }
        // Host or join, over LAN or local wireless: some games link one way, some the other.
        var role = await PadMenu.PickAsync(host, $"{game.Name} trade",
            link == PokeldnLink.Lan ? "Sword/Shield in LAN mode, on the same network as this PC." : "Over local wireless, through the USB Wi-Fi adapter.",
            new PadOption("PKForge hosts", IconPath: "trade", Detail: "Your Switch joins it."),
            new PadOption("PKForge joins", IconPath: "link", Detail: "Start once your Switch is searching."));
        if (role is not { } chosen) return null;
        var lanRole = chosen == 0 ? PokeldnRole.Host : PokeldnRole.Join;
        var code = "";
        if (!swordShield)
        {
            if (await AskCodeAsync(host, game) is not { } chosenCode) return null;
            code = chosenCode;
        }

        var folder = Path.Combine(Pokeldn.TradesFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        var (offers, refusal) = await Task.Run(() => Offers(engine, legality, outgoing, folder, game, leafGreen));
        if (refusal is not null)
        {
            await PadMenu.ShowAsync(host, "Can't trade", refusal, new PadOption("OK"));
            return null;
        }

        var steps = swordShield ? PokeldnTrade.Steps(lanRole, link) : PokeldnGames.Steps(game.Key, lanRole, code);
        var stepText = string.Join("\n", steps.Select((step, i) => $"{i + 1}. {step}"));
        if (!await PadMenu.ConfirmAsync(host, $"{game.Name} trade", stepText, "Start")) return null;
        if (link == PokeldnLink.Wireless && !await AdapterReadyAsync(host)) return null;

        // What comes back lands in a folder of this run's own: each new file there is a finished trade.
        var received = Path.Combine(folder, "received");
        Directory.CreateDirectory(received);
        var traded = 0;
        var gate = new object();
        PokeldnStatus? last = null;
        // The joiner can cut the link in the trade's last steps (Dropped): the Switch may have finished it anyway, with
        // the Pokémon it last showed.
        string? lastShown = null;
        var dropped = false;
        var shown = await Task.Run(() => Shown(engine, outgoing, offers, game));
        var title = link == PokeldnLink.Lan ? $"{game.Name} LAN trade" : $"{game.Name} trade";
        var overlay = TradeScreen.Show(host, title, lanRole, steps, shown, game);

        // A line from pokeldn (null: a look at the folder): what it says, and the trades finished so far.
        void Seen(PokeldnStatus? status)
        {
            lock (gate)
            {
                if (status is not null)
                {
                    last = status;
                    if (status.Stage == PokeldnStage.Shown) lastShown = status.Path;
                    if (status.Stage == PokeldnStage.Dropped) dropped = true;
                }
                var files = ReceivedFiles(received);
                var now = Math.Max(Math.Max(traded, files.Count), status is { Stage: PokeldnStage.Traded, Trade: { } n } ? n : 0);
                if (now > traded)
                {
                    traded = now;
                    dropped = false;
                    // The received file goes with it: the trade scene shows it when what the Switch showed wasn't read.
                    var text = status is { Stage: PokeldnStage.Traded } ? status.Text : $"Trade {now} done.";
                    overlay.Update(new PokeldnStatus(PokeldnStage.Traded, text, now, Path: files.Count >= now ? files[now - 1] : null), now);
                }
                else if (status is not null) overlay.Update(status, traded);
            }
        }

        int exit;
        using var watching = new CancellationTokenSource();
        var watch = Task.Run(async () =>
        {
            while (true)
            {
                try { await Task.Delay(500, watching.Token); }
                catch (OperationCanceledException) { return; }
                Seen(null);
            }
        });
        try
        {
            var args = swordShield
                ? PokeldnTrade.Arguments(lanRole, offers, Path.Combine(received, "swsh.pk8"), Path.Combine(folder, "shown"), link,
                    link == PokeldnLink.Wireless ? Pokeldn.Keys : null)
                : PokeldnGames.Arguments(game.Key, lanRole, offers, received, Path.Combine(folder, "shown"), Pokeldn.Keys!, code,
                    leafGreen ? "leafgreen" : "firered");
            if (!swordShield) overlay.Update(new PokeldnStatus(PokeldnStage.Waiting, "Waiting for your Switch…"), 0);
            exit = await Pokeldn.RunAsync(exe, args, line =>
            {
                AppLog.Info("pokeldn", line);
                if (PokeldnTrade.Read(line) is { } status) Seen(status);
            }, overlay.Cancellation.Token, link == PokeldnLink.Wireless ? $"{PokeldnChoices.AdapterRadio}:" : null);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            overlay.Close();
            AppLog.Error("pokeldn", "pokeldn could not run", error);
            return $"pokeldn could not run: {error.Message}";
        }
        finally
        {
            await watching.CancelAsync();
            await watch;
        }
        Seen(null);
        // The session is over: a trade scene held on what came over ends.
        overlay.SessionEnded();
        if (dropped && lastShown is not null && traded < offers.Count && !overlay.Cancellation.IsCancellationRequested
            && File.Exists(lastShown)
            && await PadMenu.ConfirmAsync(host, "Did the trade finish?",
                "The link dropped in the trade's last steps. Look at your Switch: if it says the trade is complete, PKForge counts it too.",
                "It finished"))
        {
            File.Copy(lastShown, Path.Combine(received, $"dropped-{traded + 1}{Path.GetExtension(lastShown)}"), overwrite: true);
            int counted;
            lock (gate) counted = ++traded;
            AppLog.Info("pokeldn", $"Trade {counted} counted after the link dropped: the Switch finished it");
            await overlay.UpdateNowAsync(new PokeldnStatus(PokeldnStage.Traded, "Trade done.", counted, Path: lastShown), counted);
        }
        // pokeldn ends as soon as the Switch leaves: the last trade's scene plays out, then the screen shows the trade as
        // it stands, with Finish, until it is pressed.
        if (traded > 0 && !overlay.Cancellation.IsCancellationRequested)
        {
            await StageOverlay.WhenEnded;
            await overlay.FinishedAsync();
        }
        overlay.Close();
        AppLog.Info("pokeldn", $"pokeldn ended with {exit} after {traded} trade(s)");
        if (traded > 0) await EvolveArrivalsAsync(host, engine, outgoing, received, receiver);

        var sourceName = $"{game.Name} (trade)";
        if (traded > 0 && toSave is not null) return await toSave(received);
        if (traded > 0 && pokeldnBank is not null)
            return await SettlePokeldnBankAsync(pokeldnBank, engine, outgoing, received, sourceName, game);
        if (traded > 0)
            return fromTransfer is { } transfer
                ? await SettleTransferAsync(bank, engine, transfer.View, transfer.Tracking, outgoing, offers, received, traded, sourceName)
                : await Task.Run(() => SettleBank(bank, engine, outgoing, received, traded, sourceName));
        if (overlay.Cancellation.IsCancellationRequested) return "Trade stopped. Nothing was traded.";
        return last is { Stage: PokeldnStage.Failed } ? last.Text : "No trade happened. Nothing changed.";
    }

    /// <summary>
    /// What came over in each trade of a run evolves as its game evolves it on arriving, in its file (the n-th file came
    /// over for the n-th Pokémon sent), before anything takes it in; each evolution's scene plays.
    /// </summary>
    private static async Task EvolveArrivalsAsync(Grid host, ISaveEngine engine, IReadOnlyList<Outgoing> outgoing, string received, string? receiver)
    {
        var files = ReceivedFiles(received);
        for (var i = 0; i < files.Count; i++)
        {
            var path = files[i];
            var sent = i < outgoing.Count ? outgoing[i] : outgoing[^1];
            var evolved = await Task.Run<TradeEvolved?>(() =>
            {
                var (data, format) = sent.Original();
                var partner = engine.TryDescribeEntity(data, sent.Source, format)?.Species ?? 0;
                byte[] got;
                try { got = File.ReadAllBytes(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
                var arrived = EvolveArrival(engine, got, Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), partner, receiver);
                if (arrived is null) return null;
                try { File.WriteAllBytes(path, arrived.Record); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    AppLog.Error("trade", "The evolved Pokémon couldn't be written", error);
                    return null;
                }
                return arrived;
            });
            if (evolved is not null) await PlayEvolutionAsync(host, evolved);
        }
    }

    /// <summary>The Pokémon files a run received so far, oldest first (pokeldn writes each as its trade finishes).</summary>
    private static List<string> ReceivedFiles(string folder)
    {
        try
        {
            return [.. Directory.EnumerateFiles(folder)
                .Where(path => PokeldnGames.ReceivedExtensions.Contains(Path.GetExtension(path).TrimStart('.').ToLowerInvariant()))
                .OrderBy(File.GetLastWriteTimeUtc).ThenBy(path => path, StringComparer.Ordinal)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The Link Code the Switch searches with (kept for next time): "" for none; null when backed out.</summary>
    internal static async Task<string?> AskCodeAsync(Grid host, TradeGame game)
    {
        var code = Preferences.Default.Get(LinkCodeKey, "");
        while (true)
        {
            var shown = code.Length == 8 ? $"{code[..4]} {code[4..]}" : "None";
            var choice = await PadMenu.PickAsync(host, "Link Code",
                $"{game.Name} searches with the same code from its Link Trade menu.",
                new PadOption($"Use code: {shown}", IconPath: "trade"),
                new PadOption("Set the Link Code", IconPath: "rename", Detail: "8 digits; leave it empty for none."));
            if (choice is not { } picked) return null;
            if (picked == 0) return code;
            var typed = await TextPopup.ShowLineAsync(host, "Link Code", "8 digits, as on the Switch", code, "Save", numeric: true);
            if (typed is null) continue;
            if (typed.Length == 0) code = "";
            else if (PokeldnTrade.LinkCode(typed) is { } valid) code = valid;
            else
            {
                await PadMenu.ShowAsync(host, "Not a Link Code", "A Link Code is 8 digits.", new PadOption("OK"));
                continue;
            }
            Preferences.Default.Set(LinkCodeKey, code);
        }
    }

    /// <summary>The downloaded pokeldn.exe; when there is none, says where to download it.</summary>
    internal static async Task<string?> ExeAsync(Grid host)
    {
        if (Pokeldn.Exe is { } exe) return exe;
        await PadMenu.ShowAsync(host, "pokeldn is needed",
            "Trades run through pokeldn, a free program. Download it from PokeLDN → Setup on Home.",
            new PadOption("OK"));
        return null;
    }

    /// <summary>
    /// The game menu, newest first: the games every Pokémon going out can legally go to (none older than its own
    /// game, except those HOME links, and PKHeX finds it legal there), of those PKForge trades with. Null when
    /// there's none, or none is picked.
    /// </summary>
    private static async Task<TradeGame?> PickGameAsync(Grid host, ISaveEngine engine, ILegalityService legality,
        IReadOnlyList<Outgoing> outgoing, IReadOnlyList<TradeGame> wired)
    {
        var checking = LoadingOverlay.Show(host, "Trade", "Checking which games it can go to…");
        List<TradeGame> games;
        try
        {
            games = await Task.Run(() => outgoing
                .Select(o => { var (data, format) = o.Original(); return TradeGames.For(data, format); })
                .Aggregate(wired.AsEnumerable(), (open, theirs) => open.Where(g => theirs.Contains(g)))
                .Where(game => outgoing.All(o => LegalOffer(engine, legality, o, game)))
                .OrderByDescending(game => game.Released)
                .ToList());
        }
        finally { checking.Close(); }
        if (games.Count == 0)
        {
            var who = outgoing.Count == 1 ? outgoing[0].Nickname : "These Pokémon";
            await PadMenu.ShowAsync(host, "No game to trade with",
                $"{who} can't legally go to a game PKForge trades with here: {string.Join(", ", wired.Select(g => g.Name))}.",
                new PadOption("OK"));
            return null;
        }
        var choice = await PadMenu.PickAsync(host, "Trade", "Which game?",
            [.. games.Select(g => new PadOption(g.Name, IconPath: "game"))]);
        return choice is { } picked ? games[picked] : null;
    }

    /// <summary>Whether one Pokémon's copy for <paramref name="game"/> goes into it and is legal there (as the offer
    /// is checked when the trade starts; FireRed/LeafGreen as FireRed).</summary>
    private static bool LegalOffer(ISaveEngine engine, ILegalityService legality, Outgoing outgoing, TradeGame game)
    {
        try
        {
            var (bytes, format, _) = outgoing.Make(game);
            if (bytes is null) return false;
            using var session = OpenBlank(engine, game, leafGreen: false);
            return TransferService.TryImport(session, 0, 0, bytes, out _, format) && legality.Analyze(session, 0, 0).Valid;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            AppLog.Warn("pokeldn", $"Checking {outgoing.Nickname} for {game.Name} failed: {error.Message}");
            return false;
        }
    }

    /// <summary>How to reach Sword/Shield: its LAN mode, or local wireless through the adapter (which says what it
    /// still needs). Null when none is picked.</summary>
    internal static async Task<PokeldnLink?> PickLinkAsync(Grid host)
    {
        var missing = WirelessMissing();
        var choice = await PadMenu.PickAsync(host, $"{Game} trade", "How does PKForge reach your Switch?",
            new PadOption("Over LAN", IconPath: "link", Detail: "LAN mode on the Switch, on the same network as this PC."),
            new PadOption("Local wireless", IconPath: "wireless", Detail: missing ?? "Through the USB Wi-Fi adapter, as two Switches trade."));
        switch (choice)
        {
            case 0: return PokeldnLink.Lan;
            case 1 when missing is null: return PokeldnLink.Wireless;
            case 1:
                await PadMenu.ShowAsync(host, "Local wireless isn't set up", $"{missing} Set it up in PokeLDN → Setup on Home.", new PadOption("OK"));
                return null;
            default: return null;
        }
    }

    /// <summary>What local wireless still needs, in a sentence, or null when it has it all.</summary>
    internal static string? WirelessMissing()
    {
        if (Pokeldn.Keys is null) return "Needs your Switch's keys (prod.keys).";
        return Ldnd.Setup.Problems() is { Count: > 0 } problems ? problems[0] : null;
    }

    /// <summary>Starts ldnd on the adapter when it isn't running; false (having said why) when it can't.</summary>
    internal static async Task<bool> AdapterReadyAsync(Grid host)
    {
        if (Ldnd.Ready) return true;
        var overlay = LoadingOverlay.Show(host, "Starting the adapter", "ldnd is opening the USB Wi-Fi adapter (up to 30 seconds)…");
        string? failed;
        try { failed = await Ldnd.EnsureReadyAsync(line => overlay.Report(line, 0), overlay.Cancellation.Token); }
        catch (OperationCanceledException) { return false; }
        finally { overlay.Close(); }
        if (failed is null) return true;
        await PadMenu.ShowAsync(host, "The adapter didn't start", failed, new PadOption("OK"));
        return false;
    }

    /// <summary>
    /// Starts a live trade with <paramref name="game"/> (Start a Live Trade): Sword/Shield over LAN, the other games over
    /// local wireless through the adapter; the Link Code, then pokeldn hosts and this waits for the Switch to join. The
    /// running session, or null when it was backed out of or couldn't start (having said why).
    /// </summary>
    internal static async Task<OnlineTradeSession?> StartLiveAsync(Grid host, string exe, TradeGame game, string? trainer = null)
    {
        PokeldnLink link;
        if (game == TradeGames.SwordShield)
        {
            if (!await PadMenu.ConfirmAsync(host, "Start a Live Trade",
                    "Sword/Shield plays live over LAN: turn on LAN mode on the Switch (Options, then L, R and the Left Stick together) and keep it on the same network as this PC.",
                    "Continue"))
                return null;
            link = PokeldnLink.Lan;
        }
        else if (WirelessMissing() is { } missing)
        {
            await PadMenu.ShowAsync(host, "Local wireless isn't set up",
                $"{game.Name} trades over local wireless, through the USB Wi-Fi adapter. {missing} Set it up in PokeLDN → Setup on Home.", new PadOption("OK"));
            return null;
        }
        else link = PokeldnLink.Wireless;
        if (await AskCodeAsync(host, game) is not { } code) return null;
        if (link == PokeldnLink.Wireless && !await AdapterReadyAsync(host)) return null;
        OnlineTradeSession session;
        try { session = OnlineTradeSession.Start(exe, game, link, code, link == PokeldnLink.Wireless ? Pokeldn.Keys : null, trainer); }
        catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException or ArgumentException or InvalidOperationException)
        {
            AppLog.Error("pokeldn", "The live trade could not start", error);
            await PadMenu.ShowAsync(host, "The trade couldn't start", ErrorText.Plain(error), new PadOption("OK"));
            return null;
        }
        // The Pokémon to offer open once the Switch has joined: until then there is no one to offer to.
        return await OnlineTradePanel.WaitForSwitchAsync(host, session) ? session : null;
    }

    /// <summary>One Bank-style Pokémon as a legal record of <paramref name="game"/> (unencrypted, as PKHeX exports it), or
    /// why it can't go: its game must reach <paramref name="game"/> (<see cref="TradeGames"/>) and PKHeX must find it legal there.</summary>
    internal static (byte[]? Record, string? Refusal) ForGame(ISaveEngine engine, ILegalityService legality, BankEntry entry, byte[] data, TradeGame game)
    {
        var nickname = entry.Info.Nickname;
        if (!TradeGames.For(data, entry.Info.Format).Contains(game))
            return (null, $"{nickname} can't go to {game.Name}: its own game is newer, or HOME doesn't link the two.");
        var (bytes, format) = BankHomeForms.ForGame(entry, data, TradeGames.Generation(game), game.Name);
        using var session = OpenBlank(engine, game, leafGreen: false);
        if (!TransferService.TryImport(session, 0, 0, bytes, out var refusal, format))
            return (null, refusal ?? TransferService.Refusal(bytes, nickname, session.Snapshot, game.Name, format));
        var report = legality.Analyze(session, 0, 0);
        if (!report.Valid)
            return (null, $"{nickname} isn't legal in {game.Name}, so it can't be traded." + (report.Lines.Count > 0 ? $"\n{report.Lines[0]}" : ""));
        return (session.ExportSlot(0, 0).Data, null);
    }

    /// <summary>
    /// A Bank Pokémon as pokeldn's Bank keeps it: as it is when it's one of the seven games' records; otherwise moved
    /// through HOME into the first Switch game it can go to (Sword/Shield, Scarlet/Violet, Brilliant Diamond/Shining
    /// Pearl, Legends Arceus), as HOME would. Null, with why, when it can go to none.
    /// </summary>
    internal static (byte[]? Data, string? Format, string? Refusal) ForPokeldnBank(ISaveEngine engine, BankEntry entry, byte[] data)
    {
        if (PokeldnBankRecord.Keeps(entry.Info.Format)) return (data, entry.Info.Format, null);
        var reaches = TradeGames.For(data, entry.Info.Format);
        string? refusal = null;
        foreach (var game in new[] { TradeGames.SwordShield, TradeGames.ScarletViolet, TradeGames.BrilliantDiamond, TradeGames.LegendsArceus })
        {
            if (!reaches.Contains(game)) continue;
            var (bytes, format) = BankHomeForms.ForGame(entry, data, TradeGames.Generation(game), game.Name);
            using var session = OpenBlank(engine, game, leafGreen: false);
            if (TransferService.TryImport(session, 0, 0, bytes, out refusal, format)) return (session.ExportSlot(0, 0).Data, game.Format, null);
        }
        return (null, null, refusal ?? $"{entry.Info.Nickname} can't go into pokeldn's Bank: HOME can't move it into a Switch game pokeldn trades with.");
    }

    /// <summary>Whether a Pokémon as stored could be traded to <paramref name="game"/>: its game reaches it and PKHeX finds
    /// it legal there (FireRed/LeafGreen checked as FireRed). What the trade screens cross out.</summary>
    internal static bool LegalIn(ISaveEngine engine, ILegalityService legality, byte[] data, string? format, TradeGame game)
    {
        if (!TradeGames.For(data, format).Contains(game)) return false;
        using var session = OpenBlank(engine, game, leafGreen: false);
        return TransferService.TryImport(session, 0, 0, data, out _, format) && legality.Analyze(session, 0, 0).Valid;
    }

    /// <summary>A blank save of <paramref name="game"/> to check an offer in: the game itself, else its generation's.</summary>
    private static ISaveEngineSession OpenBlank(ISaveEngine engine, TradeGame game, bool leafGreen) =>
        engine is SaveEngine full
            ? full.OpenBlankSession(TradeGames.Version(game, leafGreen), game.Name)
            : engine.OpenBlankSession(TradeGames.Generation(game), game.Name);

    /// <summary>Each Pokémon as <paramref name="game"/>'s own record in <paramref name="folder"/>, or why one can't go.</summary>
    private static (IReadOnlyList<string> Offers, string? Refusal) Offers(ISaveEngine engine, ILegalityService legality,
        IReadOnlyList<Outgoing> outgoing, string folder, TradeGame game, bool leafGreen)
    {
        var offers = new List<string>();
        Directory.CreateDirectory(folder);
        for (var i = 0; i < outgoing.Count; i++)
        {
            var nickname = outgoing[i].Nickname;
            var (bytes, format, why) = outgoing[i].Make(game);
            if (bytes is null) return (Array.Empty<string>(), why ?? $"{nickname} can't go to {game.Name}.");
            using var session = OpenBlank(engine, game, leafGreen);
            if (!TransferService.TryImport(session, 0, 0, bytes, out var refusal, format))
                return (Array.Empty<string>(), refusal ?? TransferService.Refusal(bytes, nickname, session.Snapshot, game.Name, format));
            var report = legality.Analyze(session, 0, 0);
            if (!report.Valid)
                return (Array.Empty<string>(), $"{nickname} isn't legal in {game.Name}, so it can't be traded."
                    + (report.Lines.Count > 0 ? $"\n{report.Lines[0]}" : ""));
            var path = Path.Combine(folder, $"offer-{i + 1}.{game.Format.ToLowerInvariant()}");
            File.WriteAllBytes(path, session.ExportSlot(0, 0).Data);
            offers.Add(path);
        }
        return (offers, null);
    }

    /// <summary>The offers as the trade screen shows them: each record made, with where it came from.</summary>
    private static IReadOnlyList<TradeScreen.Mon> Shown(ISaveEngine engine, IReadOnlyList<Outgoing> outgoing, IReadOnlyList<string> offers, TradeGame game)
    {
        var mons = new List<TradeScreen.Mon>();
        for (var i = 0; i < offers.Count; i++)
        {
            var bytes = File.ReadAllBytes(offers[i]);
            if (engine.TryDescribeEntity(bytes, outgoing[i].Source, game.Format) is { } info) mons.Add(new TradeScreen.Mon(bytes, info));
        }
        return mons;
    }

    /// <summary>What trade <paramref name="n"/> (from 1) brought: its file, bytes and Bank facts, or null with the file named.</summary>
    private static (string Path, byte[] Data, BankEntryInfo Info)? Received(ISaveEngine engine, IReadOnlyList<string> files, int n,
        string sourceName, List<string> unread)
    {
        if (n > files.Count)
        {
            unread.Add($"trade {n}");
            return null;
        }
        var path = files[n - 1];
        var format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (bytes is not null && engine.TryDescribeEntity(bytes, sourceName, format) is { } info) return (path, bytes, info);
        unread.Add(Path.GetFileName(path));
        return null;
    }

    /// <summary>
    /// A Bank trade, as a real trade: each traded Pokémon leaves and what came back takes its slot. Trades past
    /// the queue (pokeldn offered something of its own) bank what came back in the first free slots. Nothing
    /// received is discarded.
    /// </summary>
    private static string SettleBank(IBankService bank, ISaveEngine engine, IReadOnlyList<Outgoing> outgoing, string received, int traded,
        string sourceName)
    {
        var files = ReceivedFiles(received);
        var unread = new List<string>();
        var deposits = new List<BankDeposit>();
        var sent = new List<BankEntry>();
        for (var n = 1; n <= traded; n++)
        {
            var from = n <= outgoing.Count ? outgoing[n - 1].FromBank : null;
            if (from is not null) sent.Add(from);
            if (Received(engine, files, n, sourceName, unread) is { } got)
                deposits.Add(from is null ? new BankDeposit(got.Data, got.Info) : new BankDeposit(got.Data, got.Info, from.Box, from.Slot));
        }
        bank.RemoveMany([.. sent.Select(e => e.Id)]);
        if (deposits.Count > 0) bank.AddMany(deposits);

        var line = $"Traded {Names(sent.Select(e => e.Info.Nickname))} for {Names(deposits.Select(d => d.Info.Nickname))}.";
        return line + Unread(unread, received);
    }

    /// <summary>
    /// A Transfer Bank trade: the updated copy went to Sword/Shield and now waits for HOME. What came back is
    /// discarded when it is the old copy of that same Pokémon, and banked when it is any other.
    /// </summary>
    private static async Task<string> SettleTransferAsync(IBankService bank, ISaveEngine engine, TransferBankView view,
        HomeTrackerService tracking, IReadOnlyList<Outgoing> outgoing, IReadOnlyList<string> offers, string received, int traded,
        string sourceName)
    {
        var files = ReceivedFiles(received);
        var unread = new List<string>();
        var banked = new List<string>();
        var discarded = new List<string>();
        var sent = new List<string>();
        for (var n = 1; n <= traded; n++)
        {
            var offered = n <= offers.Count ? offers[n - 1] : null;
            if (n <= outgoing.Count)
            {
                sent.Add(outgoing[n - 1].Nickname);
                if (outgoing[n - 1].Tracker is { } tracker)
                {
                    await tracking.MarkUpdateSentAsync(tracker);
                    view.Drop(tracker);
                }
            }
            if (Received(engine, files, n, sourceName, unread) is not { } got) continue;
            if (offered is not null && TradeIdentity.Same(got.Data, got.Info.Format, await File.ReadAllBytesAsync(offered), "PK8"))
            {
                discarded.Add(got.Info.Nickname);
                TryDelete(got.Path);
                continue;
            }
            bank.Add(got.Data, got.Info);
            banked.Add(got.Info.Nickname);
        }

        var line = $"Traded the updated {Names(sent)} to {Game}: deposit it into HOME from there.";
        if (discarded.Count > 0) line += " The old copy that came back was discarded.";
        if (banked.Count > 0) line += $" {Names(banked)} went into the Bank.";
        return line + Unread(unread, received);
    }

    /// <summary>A PokeLDN bank trade: what came back is kept in the PokeLDN bank, in the traded Pokémon's slot.</summary>
    private static async Task<string> SettlePokeldnBankAsync(PokeldnBankView view, ISaveEngine engine, IReadOnlyList<Outgoing> outgoing,
        string received, string sourceName, TradeGame game)
    {
        var unread = new List<string>();
        var sent = outgoing[0].FromBank;
        if (Received(engine, ReceivedFiles(received), 1, sourceName, unread) is not { } got)
        {
            if (sent is not null) await view.TakeOutAsync(sent.Id);
            return $"Traded {outgoing[0].Nickname}." + Unread(unread, received);
        }
        string? kept = null;
        try { kept = view.Keep(got.Data, Path.GetExtension(got.Path), got.Path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Error("pokeldn", "What came over could not be kept", error);
        }
        if (sent is not null) await view.SwapInAsync(sent.Id, kept);
        return kept is null
            ? $"Traded {outgoing[0].Nickname} for {got.Info.Nickname}, but it couldn't be kept here: it is in {received}."
            : $"Traded {outgoing[0].Nickname} for {got.Info.Nickname}: it is in the PokeLDN bank.";
    }

    private static string Names(IEnumerable<string> names) =>
        names.ToList() is { Count: > 0 } list ? string.Join(", ", list) : "nothing";

    private static string Unread(List<string> unread, string received)
    {
        if (unread.Count == 0) return "";
        AppLog.Warn("pokeldn", $"Received Pokémon not banked: {string.Join(", ", unread)}");
        return $" {unread.Count} received Pokémon could not be read; anything there is in {received}.";
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
