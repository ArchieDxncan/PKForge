using PKForge.App.Services;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Home;

namespace PKForge.App.Views;

/// <summary>
/// Trade: Pokémon go to a Switch game through pokeldn (<see cref="Pokeldn"/>, <see cref="PokeldnTrade"/>), one per
/// trade, and what the Switch sends back comes into the Bank. The game is picked from those the Pokémon can go to
/// (<see cref="TradeGames"/>) that PKForge trades with so far: Sword/Shield, over its LAN mode or over local
/// wireless through the USB Wi-Fi adapter (<see cref="Ldnd"/>).
/// <list type="bullet">
/// <item>From the Bank: each is made as Send to game makes it (its HOME form for Sword/Shield). What comes back
/// takes the traded Pokémon's slot, as in a real trade, and nothing is ever discarded.</item>
/// <item>From the Transfer Bank: the updated copy is remade for Sword/Shield from HOME's own copy, so it keeps
/// HOME's tracker; once traded it waits for HOME. When what comes back is the old copy of that same Pokémon
/// (the one the Switch held), it is discarded; anything else is banked.</item>
/// </list>
/// Every offer is imported into a blank Sword save and checked there first, so only a Pokémon Sword/Shield
/// would take legally goes out.
/// </summary>
internal static class TradeFlow
{
    private const string Game = "Sword/Shield";
    private const string SourceName = "Sword/Shield (trade)";

    /// <summary>The games PKForge trades with so far, of <see cref="TradeGames.All"/>. A game is added here once
    /// its trade has been wired and checked on a real Switch.</summary>
    private static readonly IReadOnlyList<TradeGame> Wired = [TradeGames.SwordShield];

    /// <summary>One Pokémon going out. <c>Make</c> gives its copy to offer (any format, made Sword/Shield's
    /// here) or why it can't go; it runs off the main thread. <c>Original</c> is the record as it is now, whose
    /// game decides where it can go.</summary>
    private sealed record Outgoing(string Nickname, string Source, Func<(byte[] Data, string? Format)> Original,
        Func<(byte[]? Data, string? Format, string? Refusal)> Make, BankEntry? FromBank = null, ulong? Tracker = null);

    /// <summary>Trades Bank Pokémon; returns the line for the status bar, or null when nothing was tried.</summary>
    public static Task<string?> FromBankAsync(Grid host, IBankService bank, IReadOnlyList<BankEntry> entries) =>
        RunAsync(host, bank, [.. entries.Select(entry => new Outgoing(entry.Info.Nickname, entry.Info.SourceName,
            () => (bank.GetData(entry.Id), entry.Info.Format), () =>
        {
            var (data, format) = BankHomeForms.ForGame(entry, bank.GetData(entry.Id), 8, Game);
            return (data, format, null);
        }, FromBank: entry))], fromTransfer: null);

    /// <summary>Trades the Transfer Bank's updated copy of one HOME Pokémon; returns the status line, or null.</summary>
    public static Task<string?> FromTransferAsync(Grid host, IBankService bank, TransferBankView view, HomeTrackerService tracking,
        TransferBankItem item) =>
        RunAsync(host, bank, [new Outgoing(item.Copy.Nickname, $"{item.GameName}, updated for HOME", () => (item.Copy.Data, item.Copy.Format), () =>
        {
            if (tracking.Entity(item.Tracker) is not { } home) return (null, null, "PKForge's copy of this HOME Pokémon could not be read.");
            var copy = TransferBankBuilder.ForSwordShield(home, item.Copy, out _, out var refusal);
            return (copy?.Data, copy?.Format, refusal ?? (copy is null ? $"{item.Copy.Nickname} can't go to {Game}." : null));
        }, Tracker: item.Tracker)], fromTransfer: (view, tracking));

    private static async Task<string?> RunAsync(Grid host, IBankService bank, IReadOnlyList<Outgoing> outgoing,
        (TransferBankView View, HomeTrackerService Tracking)? fromTransfer)
    {
        if (outgoing.Count == 0) return null;
        if (outgoing.Count > 6) return "A trade session takes at most 6 Pokémon: mark fewer.";
        var services = IPlatformApplication.Current?.Services;
        if (services?.GetService<ISaveEngine>() is not { } engine || services.GetService<ILegalityService>() is not { } legality)
            return null;
        if (await ExeAsync(host) is not { } exe) return null;

        if (await PickGameAsync(host, outgoing) is null) return null;
        if (await PickLinkAsync(host) is not { } link) return null;
        var role = await PadMenu.PickAsync(host, $"{Game} trade",
            link == PokeldnLink.Lan ? "Sword/Shield in LAN mode, on the same network as this PC." : "Sword/Shield over local wireless, through the adapter.",
            new PadOption("PKForge hosts", IconPath: "trade", Detail: "Your Switch joins it from Link Trade."),
            new PadOption("PKForge joins", IconPath: "link", Detail: "Start once your Switch is searching."));
        if (role is not { } picked) return null;
        var lanRole = picked == 0 ? PokeldnRole.Host : PokeldnRole.Join;

        var folder = Path.Combine(Pokeldn.TradesFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        var (offers, refusal) = await Task.Run(() => Offers(engine, legality, outgoing, folder));
        if (refusal is not null)
        {
            await PadMenu.ShowAsync(host, "Can't trade", refusal, new PadOption("OK"));
            return null;
        }

        var stepText = string.Join("\n", PokeldnTrade.Steps(lanRole, link).Select((step, i) => $"{i + 1}. {step}"));
        if (!await PadMenu.ConfirmAsync(host, $"{Game} trade", stepText, "Start")) return null;
        if (link == PokeldnLink.Wireless && !await AdapterReadyAsync(host)) return null;

        var received = Path.Combine(folder, "received.pk8");
        var traded = 0;
        PokeldnStatus? last = null;
        // The joiner can cut the link in the trade's last steps (Dropped): the Switch may have finished it anyway, with
        // the Pokémon it last showed.
        string? lastShown = null;
        var dropped = false;
        var shown = await Task.Run(() => Shown(engine, outgoing, offers));
        var overlay = TradeScreen.Show(host, link == PokeldnLink.Lan ? $"{Game} LAN trade" : $"{Game} trade", lanRole, link, shown);
        int exit;
        try
        {
            var args = PokeldnTrade.Arguments(lanRole, offers, received, Path.Combine(folder, "shown"), link,
                link == PokeldnLink.Wireless ? Pokeldn.Keys : null);
            exit = await Pokeldn.RunAsync(exe, args, line =>
            {
                AppLog.Info("pokeldn", line);
                if (PokeldnTrade.Read(line) is not { } status) return;
                last = status;
                if (status.Stage == PokeldnStage.Shown) lastShown = status.Path;
                dropped = status.Stage == PokeldnStage.Dropped || (dropped && status.Stage != PokeldnStage.Traded);
                if (status.Stage == PokeldnStage.Traded)
                    traded = Math.Max(traded + (status.Trade is null ? 1 : 0), status.Trade ?? 0);
                overlay.Update(status, traded);
            }, overlay.Cancellation.Token, link == PokeldnLink.Wireless ? $"{PokeldnChoices.AdapterRadio}:" : null);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            overlay.Close();
            AppLog.Error("pokeldn", "pokeldn could not run", error);
            return $"pokeldn could not run: {error.Message}";
        }
        if (dropped && lastShown is not null && traded < offers.Count && !overlay.Cancellation.IsCancellationRequested
            && File.Exists(lastShown)
            && await PadMenu.ConfirmAsync(host, "Did the trade finish?",
                "The link dropped in the trade's last steps. Look at your Switch: if it says the trade is complete, PKForge counts it too.",
                "It finished"))
        {
            File.Copy(lastShown, PokeldnTrade.ReceivedPath(received, traded + 1), overwrite: true);
            traded++;
            AppLog.Info("pokeldn", $"Trade {traded} counted after the link dropped: the Switch finished it");
            await overlay.UpdateNowAsync(new PokeldnStatus(PokeldnStage.Traded, "Trade done."), traded);
        }
        // pokeldn ends as soon as the Switch leaves: the last trade's scene plays out (and the screen stays a moment)
        // before it closes.
        if (traded > 0 && !overlay.Cancellation.IsCancellationRequested) await Task.WhenAll(Task.Delay(1200), StageOverlay.WhenEnded);
        overlay.Close();
        AppLog.Info("pokeldn", $"pokeldn ended with {exit} after {traded} trade(s)");

        if (traded > 0)
            return fromTransfer is { } transfer
                ? await SettleTransferAsync(bank, engine, transfer.View, transfer.Tracking, outgoing, offers, received, traded)
                : await Task.Run(() => SettleBank(bank, engine, outgoing, received, traded));
        if (overlay.Cancellation.IsCancellationRequested) return "Trade stopped. Nothing was traded.";
        return last is { Stage: PokeldnStage.Failed } ? last.Text : "No trade happened. Nothing changed.";
    }

    /// <summary>The downloaded pokeldn.exe; when there is none, says where to download it.</summary>
    internal static async Task<string?> ExeAsync(Grid host)
    {
        if (Pokeldn.Exe is { } exe) return exe;
        await PadMenu.ShowAsync(host, "pokeldn is needed",
            "Trades run through pokeldn, a free program. Download it from PokeLDN on Home.",
            new PadOption("OK"));
        return null;
    }

    /// <summary>
    /// The game menu, oldest first: the games every Pokémon going out can go to (none older than its own game,
    /// except those HOME links), of those PKForge trades with so far. Null when there's none, or none is picked.
    /// </summary>
    private static async Task<TradeGame?> PickGameAsync(Grid host, IReadOnlyList<Outgoing> outgoing)
    {
        var games = await Task.Run(() => outgoing
            .Select(o => { var (data, format) = o.Original(); return TradeGames.For(data, format); })
            .Aggregate(Wired.AsEnumerable(), (open, theirs) => open.Where(g => theirs.Contains(g)))
            .ToList());
        if (games.Count == 0)
        {
            var who = outgoing.Count == 1 ? outgoing[0].Nickname : "These Pokémon";
            await PadMenu.ShowAsync(host, "No game to trade with",
                $"{who} can't go to a game PKForge trades with yet: {string.Join(", ", Wired.Select(g => g.Name))}. "
                + "A game older than a Pokémon's own isn't offered, except the ones HOME links.", new PadOption("OK"));
            return null;
        }
        var choice = await PadMenu.PickAsync(host, "Trade", "Which game?",
            [.. games.Select(g => new PadOption(g.Name, IconPath: "game", Detail: $"Released {g.Released / 100}"))]);
        return choice is { } picked ? games[picked] : null;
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
                await PadMenu.ShowAsync(host, "Local wireless isn't set up", $"{missing} Set it up from PokeLDN on Home.", new PadOption("OK"));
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

    /// <summary>One Bank-style Pokémon as a legal Sword/Shield .pk8, or why it can't go: its game must reach
    /// Sword/Shield (<see cref="TradeGames"/>) and PKHeX must find it legal there.</summary>
    internal static (byte[]? Pk8, string? Refusal) ForSwordShield(ISaveEngine engine, ILegalityService legality, BankEntry entry, byte[] data)
    {
        var nickname = entry.Info.Nickname;
        if (!TradeGames.For(data, entry.Info.Format).Contains(TradeGames.SwordShield))
            return (null, $"{nickname} can't go to {Game}: its own game is newer, or HOME doesn't link the two.");
        var (bytes, format) = BankHomeForms.ForGame(entry, data, 8, Game);
        using var session = engine.OpenBlankSession(8, Game);
        if (!TransferService.TryImport(session, 0, 0, bytes, out var refusal, format))
            return (null, refusal ?? TransferService.Refusal(bytes, nickname, session.Snapshot, Game, format));
        var report = legality.Analyze(session, 0, 0);
        if (!report.Valid)
            return (null, $"{nickname} isn't legal in {Game}, so it can't be traded." + (report.Lines.Count > 0 ? $"\n{report.Lines[0]}" : ""));
        return (session.ExportSlot(0, 0).Data, null);
    }

    /// <summary>Each Pokémon as a Sword/Shield .pk8 in <paramref name="folder"/>, or why one can't go.</summary>
    private static (IReadOnlyList<string> Offers, string? Refusal) Offers(ISaveEngine engine, ILegalityService legality,
        IReadOnlyList<Outgoing> outgoing, string folder)
    {
        var offers = new List<string>();
        Directory.CreateDirectory(folder);
        for (var i = 0; i < outgoing.Count; i++)
        {
            var nickname = outgoing[i].Nickname;
            var (bytes, format, why) = outgoing[i].Make();
            if (bytes is null) return (Array.Empty<string>(), why ?? $"{nickname} can't go to {Game}.");
            using var session = engine.OpenBlankSession(8, Game);
            if (!TransferService.TryImport(session, 0, 0, bytes, out var refusal, format))
                return (Array.Empty<string>(), refusal ?? TransferService.Refusal(bytes, nickname, session.Snapshot, Game, format));
            var report = legality.Analyze(session, 0, 0);
            if (!report.Valid)
                return (Array.Empty<string>(), $"{nickname} isn't legal in {Game}, so it can't be traded."
                    + (report.Lines.Count > 0 ? $"\n{report.Lines[0]}" : ""));
            var path = Path.Combine(folder, $"offer-{i + 1}.pk8");
            File.WriteAllBytes(path, session.ExportSlot(0, 0).Data);
            offers.Add(path);
        }
        return (offers, null);
    }

    /// <summary>The offers as the trade screen shows them: each .pk8 made, with where it came from.</summary>
    private static IReadOnlyList<TradeScreen.Mon> Shown(ISaveEngine engine, IReadOnlyList<Outgoing> outgoing, IReadOnlyList<string> offers)
    {
        var mons = new List<TradeScreen.Mon>();
        for (var i = 0; i < offers.Count; i++)
        {
            var bytes = File.ReadAllBytes(offers[i]);
            if (engine.TryDescribeEntity(bytes, outgoing[i].Source, "PK8") is { } info) mons.Add(new TradeScreen.Mon(bytes, info));
        }
        return mons;
    }

    /// <summary>What trade <paramref name="n"/> (from 1) brought: its bytes and Bank facts, or null with the file named.</summary>
    private static (byte[] Data, BankEntryInfo Info)? Received(ISaveEngine engine, string received, int n, List<string> unread)
    {
        var path = PokeldnTrade.ReceivedPath(received, n);
        var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (bytes is not null && engine.TryDescribeEntity(bytes, SourceName, "PK8") is { } info) return (bytes, info);
        unread.Add(Path.GetFileName(path));
        return null;
    }

    /// <summary>
    /// A Bank trade, as a real trade: each traded Pokémon leaves and what came back takes its slot. Trades past
    /// the queue (pokeldn offered something of its own) bank what came back in the first free slots. Nothing
    /// received is discarded.
    /// </summary>
    private static string SettleBank(IBankService bank, ISaveEngine engine, IReadOnlyList<Outgoing> outgoing, string received, int traded)
    {
        var unread = new List<string>();
        var deposits = new List<BankDeposit>();
        var sent = new List<BankEntry>();
        for (var n = 1; n <= traded; n++)
        {
            var from = n <= outgoing.Count ? outgoing[n - 1].FromBank : null;
            if (from is not null) sent.Add(from);
            if (Received(engine, received, n, unread) is { } got)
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
        HomeTrackerService tracking, IReadOnlyList<Outgoing> outgoing, IReadOnlyList<string> offers, string received, int traded)
    {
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
            if (Received(engine, received, n, unread) is not { } got) continue;
            if (offered is not null && TradeIdentity.Same(got.Data, "PK8", await File.ReadAllBytesAsync(offered), "PK8"))
            {
                discarded.Add(got.Info.Nickname);
                TryDelete(PokeldnTrade.ReceivedPath(received, n));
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

    private static string Names(IEnumerable<string> names) =>
        names.ToList() is { Count: > 0 } list ? string.Join(", ", list) : "nothing";

    private static string Unread(List<string> unread, string received)
    {
        if (unread.Count == 0) return "";
        AppLog.Warn("pokeldn", $"Received Pokémon not banked: {string.Join(", ", unread)}");
        return $" {unread.Count} received Pokémon could not be read; anything there is in {Path.GetDirectoryName(received)}.";
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
