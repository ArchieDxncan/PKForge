using PKForge.App.Services;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Home;

namespace PKForge.App.Views;

/// <summary>
/// Trade over LAN: Pokémon go to a Sword/Shield game in LAN mode through pokeldn (<see cref="Pokeldn"/>,
/// <see cref="PokeldnLan"/>), one per trade, and what the Switch sends back comes into the Bank.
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
internal static class LanTradeFlow
{
    private const string Game = "Sword/Shield";
    private const string SourceName = "Sword/Shield (LAN trade)";

    /// <summary>One Pokémon going out. <c>Make</c> gives its copy to offer (any format, made Sword/Shield's
    /// here) or why it can't go; it runs off the main thread.</summary>
    private sealed record Outgoing(string Nickname, Func<(byte[]? Data, string? Format, string? Refusal)> Make,
        BankEntry? FromBank = null, ulong? Tracker = null);

    /// <summary>Trades Bank Pokémon; returns the line for the status bar, or null when nothing was tried.</summary>
    public static Task<string?> FromBankAsync(Grid host, IBankService bank, IReadOnlyList<BankEntry> entries) =>
        RunAsync(host, bank, [.. entries.Select(entry => new Outgoing(entry.Info.Nickname, () =>
        {
            var (data, format) = BankHomeForms.ForGame(entry, bank.GetData(entry.Id), 8, Game);
            return (data, format, null);
        }, FromBank: entry))], fromTransfer: null);

    /// <summary>Trades the Transfer Bank's updated copy of one HOME Pokémon; returns the status line, or null.</summary>
    public static Task<string?> FromTransferAsync(Grid host, IBankService bank, TransferBankView view, HomeTrackerService tracking,
        TransferBankItem item) =>
        RunAsync(host, bank, [new Outgoing(item.Copy.Nickname, () =>
        {
            if (tracking.Entity(item.Tracker) is not { } home) return (null, null, "PKForge's copy of this HOME Pokémon could not be read.");
            var copy = TransferBankBuilder.ForSwordShield(home, item.Copy, out _, out var refusal);
            return (copy?.Data, copy?.Format, refusal ?? (copy is null ? $"{item.Copy.Nickname} can't go to {Game}." : null));
        }, Tracker: item.Tracker)], fromTransfer: (view, tracking));

    private static async Task<string?> RunAsync(Grid host, IBankService bank, IReadOnlyList<Outgoing> outgoing,
        (TransferBankView View, HomeTrackerService Tracking)? fromTransfer)
    {
        if (outgoing.Count == 0) return null;
        if (outgoing.Count > 6) return "A LAN trade session takes at most 6 Pokémon: mark fewer.";
        var services = IPlatformApplication.Current?.Services;
        if (services?.GetService<ISaveEngine>() is not { } engine || services.GetService<ILegalityService>() is not { } legality)
            return null;
        if (await ExeAsync(host) is not { } exe) return null;

        var role = await PadMenu.PickAsync(host, "Trade over LAN", "Sword/Shield in LAN mode, on the same network as this PC.",
            new PadOption("PKForge hosts", IconPath: "eden", Detail: "Your Switch joins it from Link Trade."),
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

        var stepText = string.Join("\n", PokeldnLan.Steps(lanRole).Select((step, i) => $"{i + 1}. {step}"));
        if (!await PadMenu.ConfirmAsync(host, "Trade over LAN", stepText, "Start")) return null;

        var received = Path.Combine(folder, "received.pk8");
        var traded = 0;
        PokeldnStatus? last = null;
        var overlay = LoadingOverlay.Show(host, $"{Game} LAN trade", stepText);
        overlay.Report("Starting pokeldn…", 0);
        int exit;
        try
        {
            exit = await Pokeldn.RunAsync(exe, PokeldnLan.Arguments(lanRole, offers, received), line =>
            {
                AppLog.Info("pokeldn", line);
                if (PokeldnLan.Read(line) is not { } status) return;
                last = status;
                if (status.Stage == PokeldnStage.Traded)
                    traded = Math.Max(traded + (status.Trade is null ? 1 : 0), status.Trade ?? 0);
                overlay.Report(status.Text, Math.Min(1, (double)traded / offers.Count));
            }, overlay.Cancellation.Token);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            overlay.Close();
            AppLog.Error("pokeldn", "pokeldn could not run", error);
            return $"pokeldn could not run: {error.Message}";
        }
        overlay.Close();
        AppLog.Info("pokeldn", $"pokeldn ended with {exit} after {traded} trade(s)");

        if (traded > 0)
            return fromTransfer is { } transfer
                ? await SettleTransferAsync(bank, engine, transfer.View, transfer.Tracking, outgoing, offers, received, traded)
                : await Task.Run(() => SettleBank(bank, engine, outgoing, received, traded));
        if (overlay.Cancellation.IsCancellationRequested) return "LAN trade stopped. Nothing was traded.";
        return last is { Stage: PokeldnStage.Failed } ? last.Text : "No trade happened. Nothing changed.";
    }

    /// <summary>The downloaded pokeldn.exe; when there is none, says where to download it.</summary>
    private static async Task<string?> ExeAsync(Grid host)
    {
        if (Pokeldn.Exe is { } exe) return exe;
        await PadMenu.ShowAsync(host, "pokeldn is needed",
            "LAN trades run through pokeldn, a free program. Download it in Settings › Games and folders › Download pokeldn.",
            new PadOption("OK"));
        return null;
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

    /// <summary>What trade <paramref name="n"/> (from 1) brought: its bytes and Bank facts, or null with the file named.</summary>
    private static (byte[] Data, BankEntryInfo Info)? Received(ISaveEngine engine, string received, int n, List<string> unread)
    {
        var path = PokeldnLan.ReceivedPath(received, n);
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
                TryDelete(PokeldnLan.ReceivedPath(received, n));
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
