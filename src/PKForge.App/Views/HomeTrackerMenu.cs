using PKForge.App.Services;
using PKForge.App.ViewModels;
using PKForge.Domain;
using PKForge.Engine.Home;
using PKForge.Infrastructure;

namespace PKForge.App.Views;

/// <summary>
/// The HOME section, from Home's HOME card: the player's Pokémon HOME as last read (read only),
/// what changed in the games since each HOME copy, and the ways in: the HOME-Live-Plugin's dump
/// folder, or a read off the Switch. A HOME Pokémon opens to its links: copy it into a game or
/// the Bank, compare a game copy with HOME's, confirm or make a link, or build an updated copy
/// for HOME. Nothing here writes to HOME.
/// </summary>
public static class HomeTrackerMenu
{
    private static HomeTrackerService Service => IPlatformApplication.Current!.Services.GetRequiredService<HomeTrackerService>();

    public static async Task ShowAsync(Grid host, Action<string> status)
    {
        while (true)
        {
            var service = Service;
            // HOME as it is now: Pokémon that left it are kept only for their links.
            var entries = service.Store.Entries().Where(e => e.InLatestImport).ToList();
            var statuses = service.Statuses;
            var changed = statuses.Count(s => s.State == HomeLinkState.ChangedInGame);
            var homeNewer = statuses.Count(s => s.State == HomeLinkState.HomeAhead);
            var both = statuses.Count(s => s.State == HomeLinkState.Diverged);
            var unconfirmed = statuses.Count(s => s.State == HomeLinkState.Unconfirmed);
            var linkedCount = statuses.Select(s => s.Link.Tracker).Distinct().Count();
            var lastRead = entries.Count > 0 ? entries.Max(e => e.LastSeenUtc).ToLocalTime().ToString("MMM d, HH:mm") : null;
            var message = entries.Count == 0
                ? "PKForge reads your Pokémon HOME, never writes to it. Dump it with HOME-Live-Plugin in PKHeX and link the folder, or read it straight off a Switch running sys-botbase."
                : $"{entries.Count} Pokémon in HOME, last read {lastRead}. {linkedCount} found in your games." +
                  (changed + homeNewer + both > 0
                      ? $" HOME behind: {changed} · game behind: {homeNewer} · both changed: {both}."
                      : "");

            var options = new List<PadOption>();
            if (changed > 0) options.Add(new($"Changed in game ({changed})", IconPath: "update", Detail: "Their HOME copies are behind: re-import them to HOME."));
            if (homeNewer > 0) options.Add(new($"Newer in HOME ({homeNewer})", IconPath: "download", Detail: "Played on the Switch: their game copies are behind."));
            if (both > 0) options.Add(new($"Changed on both sides ({both})", IconPath: "warning", Detail: "Each copy moved on: choose which one wins."));
            if (unconfirmed > 0) options.Add(new($"To confirm ({unconfirmed})", IconPath: "check", Detail: "Gen 1–2 Pokémon that are likely HOME ones."));
            var missing = service.NotInHome.Count;
            if (missing > 0) options.Add(new($"Needs importing ({missing})", IconPath: "inbox", Detail: "In your games or the Bank but not in HOME: new catches, and Pokémon that left HOME."));
            if (entries.Count > 0)
            {
                options.Add(new($"Browse HOME ({entries.Count})", IconPath: "storage", Detail: "HOME's boxes, laid out like the Bank."));
                options.Add(new("Check games now", IconPath: "refresh", Detail: "Reads every game on Home and the Bank, and compares."));
            }
            options.Add(service.DumpFolderName is { } folder
                ? new($"Import dumps ({folder})", IconPath: "import", Detail: "Reads the HOME-Live-Plugin files in the linked folder again.")
                : new("Link the HOME dump folder…", IconPath: "folder", Detail: "The folder HOME-Live-Plugin dumped .ph4/.eh4 files into."));
            options.Add(new("Read HOME from the Switch…", IconPath: "download", Detail: "Over Wi-Fi, with sys-botbase running and HOME open."));
            if (service.DumpFolderName is not null) options.Add(new("Unlink the dump folder", IconPath: "unlink"));
            options.Add(new("How HOME tracking works", IconPath: "info"));

            var choice = await PadMenu.ShowAsync(host, "Pokémon HOME", message, [.. options]);
            if (choice is null) return;
            if (choice.StartsWith("Changed in game", StringComparison.Ordinal))
                await ListAsync(host, "Changed in game", statuses.Where(s => s.State == HomeLinkState.ChangedInGame).Select(s => s.Link.Tracker), status);
            else if (choice.StartsWith("Newer in HOME", StringComparison.Ordinal))
                await ListAsync(host, "Newer in HOME", statuses.Where(s => s.State == HomeLinkState.HomeAhead).Select(s => s.Link.Tracker), status);
            else if (choice.StartsWith("Changed on both sides", StringComparison.Ordinal))
                await ListAsync(host, "Changed on both sides", statuses.Where(s => s.State == HomeLinkState.Diverged).Select(s => s.Link.Tracker), status);
            else if (choice.StartsWith("To confirm", StringComparison.Ordinal))
                await ListAsync(host, "To confirm", statuses.Where(s => s.State == HomeLinkState.Unconfirmed).Select(s => s.Link.Tracker), status);
            else if (choice.StartsWith("Needs importing", StringComparison.Ordinal)) await NotInHomeAsync(host, status);
            else if (choice.StartsWith("Browse HOME", StringComparison.Ordinal))
            {
                // HOME's boxes open as their own screen, the Bank's: this menu closes behind it.
                await host.Navigation.PushAsync(StorageScreens.HomePage(IPlatformApplication.Current!.Services));
                return;
            }
            else if (choice == "Check games now") await CheckAsync(host, status);
            else if (choice.StartsWith("Import dumps", StringComparison.Ordinal)) await ImportAsync(host, status);
            else if (choice == "Link the HOME dump folder…")
            {
                if (await service.LinkDumpFolderAsync()) await ImportAsync(host, status);
            }
            else if (choice == "Read HOME from the Switch…") await ReadSwitchAsync(host, status);
            else if (choice == "Unlink the dump folder") service.UnlinkDumpFolder();
            else if (choice == "How HOME tracking works") await PadMenu.ShowAsync(host, "HOME tracking", Explanation, "OK");
        }
    }

    private const string Explanation =
        "PKForge keeps its own copy of every Pokémon in your HOME, read from HOME-Live-Plugin dumps or off the Switch. It never writes to HOME.\n\n" +
        "Copy a HOME Pokémon into any game (even Black or Ruby) and PKForge remembers the two belong together. It also finds HOME Pokémon already in your games: the same encryption constant and PID, or for Gen 3–5 games the PID HOME keeps as its encryption constant, with the same IDs and IVs. Gen 1–2 Pokémon keep no PID, so those are only likely matches you confirm.\n\n" +
        "When a game copy levels up, evolves, learns moves or earns EVs, HOME shows it under Changed in game. When HOME's copy is the newer one (played on the Switch), it shows under Newer in HOME, and the game copy can be updated from HOME in its own slot. When both moved on, you choose which one wins. After Pokémon Bank closes (26 February 2027) an old game cannot send it to HOME again, so PKForge can build an updated copy for a Switch game, keeping its HOME tracker, to deposit from there. That copy is generated, not an official transfer: HOME may refuse or flag it.";

    // ── Lists ────────────────────────────────────────────────────────────────

    // ── Entry points for HOME's box screens (PairedBoxPage, and the classic BankPage.ForHome) ──

    /// <summary>The HOME box screen's X: every HOME tool and list in one menu.</summary>
    internal static async Task ToolsAsync(Grid host, Action<string> status)
    {
        var service = Service;
        var statuses = service.Statuses;
        var options = new List<PadOption>
        {
            new("Changes", IconPath: "update", Detail: $"{HomeTracker.NeedingAttention(statuses)} need you: copies behind, links to confirm."),
            new($"Needs importing ({service.NotInHome.Count})", IconPath: "inbox", Detail: "In your games or the Bank but not in HOME."),
            new("Check games now", IconPath: "refresh"),
            new("Read HOME from the Switch…", IconPath: "download"),
            service.DumpFolderName is { } folder ? new($"Import dumps ({folder})", IconPath: "import") : new("Link the HOME dump folder…", IconPath: "folder"),
            new("How HOME tracking works", IconPath: "info"),
        };
        var choice = await PadMenu.ShowAsync(host, "HOME", null, [.. options]);
        if (choice is null) return;
        if (choice == "Changes") await ChangesAsync(host, status);
        else if (choice.StartsWith("Needs importing", StringComparison.Ordinal)) await NotInHomeAsync(host, status);
        else if (choice == "Check games now") await CheckAsync(host, status);
        else if (choice == "Read HOME from the Switch…") await ReadSwitchAsync(host, status);
        else if (choice.StartsWith("Import dumps", StringComparison.Ordinal) || choice == "Link the HOME dump folder…") await ImportOrLinkAsync(host, status);
        else if (choice == "How HOME tracking works") await PadMenu.ShowAsync(host, "HOME tracking", Explanation, "OK");
    }

    /// <summary>The lists that need the player: each copy behind the other, both changed, to confirm.</summary>
    internal static async Task ChangesAsync(Grid host, Action<string> status)
    {
        while (true)
        {
            var statuses = Service.Statuses;
            (string Label, HomeLinkState State, string Detail)[] lists =
            [
                ("Changed in game", HomeLinkState.ChangedInGame, "HOME's copy is behind."),
                ("Newer in HOME", HomeLinkState.HomeAhead, "The game copy is behind."),
                ("Changed on both sides", HomeLinkState.Diverged, "Choose which one wins."),
                ("To confirm", HomeLinkState.Unconfirmed, "Likely HOME Pokémon (Gen 1–2)."),
            ];
            var options = lists.Select(l => new PadOption($"{l.Label} ({statuses.Count(s => s.State == l.State)})", IconPath: "update", Detail: l.Detail)).ToArray();
            var choice = await PadMenu.ShowAsync(host, "Changes", null, options);
            var index = Array.FindIndex(options, o => o.Label == choice);
            if (index < 0) return;
            await ListAsync(host, lists[index].Label, statuses.Where(s => s.State == lists[index].State).Select(s => s.Link.Tracker), status);
        }
    }

    /// <summary>Links the dump folder when none is, then reads it.</summary>
    internal static async Task ImportOrLinkAsync(Grid host, Action<string> status)
    {
        if (Service.DumpFolderName is null && !await Service.LinkDumpFolderAsync()) return;
        await ImportAsync(host, status);
    }

    /// <summary>One HOME Pokémon's actions, by its tracker.</summary>
    internal static async Task OpenTrackerAsync(Grid host, ulong tracker, Action<string> status)
    {
        if (Service.Store.Entries().FirstOrDefault(e => e.Tracker == tracker) is { } entry) await EntryAsync(host, entry, status);
    }

    // ── Needs importing ──────────────────────────────────────────────────────

    /// <summary>
    /// The game Pokémon with no HOME record, by game: what to transfer next. Each one can be left
    /// out of the list (a Pokémon not meant for HOME). The list is the last check's.
    /// </summary>
    internal static async Task NotInHomeAsync(Grid host, Action<string> status)
    {
        while (true)
        {
            var missing = Service.NotInHome.OrderBy(m => m.GameLabel, StringComparer.Ordinal).ThenBy(m => m.Box).ThenBy(m => m.Slot).ToArray();
            if (missing.Length == 0)
            {
                await PadMenu.ShowAsync(host, "Needs importing", "Every Pokémon in your games and the Bank is in HOME, as of the last check.", "OK");
                return;
            }
            var games = missing.GroupBy(m => m.GameLabel).ToArray();
            var options = games.Select(g => new PadOption($"{g.Key} ({g.Count()})", IconPath: g.Key == "Bank" ? "bank" : "game")).ToArray();
            var choice = await PadMenu.ShowAsync(host, "Needs importing",
                $"{missing.Length} Pokémon in your games have no HOME record: new catches, or never transferred. Move them to HOME, then read HOME again.", options);
            var index = Array.FindIndex(options, o => o.Label == choice);
            if (index < 0) return;
            await MissingInGameAsync(host, [.. games[index]], status);
        }
    }

    private static async Task MissingInGameAsync(Grid host, IReadOnlyList<HomeMissing> missing, Action<string> status)
    {
        var data = IPlatformApplication.Current!.Services.GetRequiredService<IGameDataService>();
        var list = missing.ToList();
        while (list.Count > 0)
        {
            var options = list.Select((m, i) => new PadOption(
                $"{i + 1}. {m.Nickname} · Lv. {m.Level}{(m.Shiny ? " ★" : "")}", IconPath: m.Shiny ? "shiny" : "ball",
                Detail: $"{(m.DocumentId == HomeLink.BankDocument ? "Bank" : m.GameLabel)}, box {m.Box + 1} slot {m.Slot + 1} · {SpeciesName(data, m.Species)}")).ToArray();
            var choice = await PadMenu.ShowAsync(host, list[0].GameLabel, "Needs importing to HOME. Pick one to leave it out of this list.", options);
            var index = Array.FindIndex(options, o => o.Label == choice);
            if (index < 0) return;
            var picked = list[index];
            if (await PadMenu.ConfirmAsync(host, "Leave it out?", $"{picked.Nickname} stays where it is; it just stops showing here (for a Pokémon not meant for HOME).", "Leave out"))
            {
                Service.LeaveOut(picked);
                list.RemoveAt(index);
                status($"{picked.Nickname} is left out of the Needs importing list.");
            }
        }
    }

    private static string SpeciesName(IGameDataService data, int species) =>
        (uint)species < (uint)data.SpeciesNames.Count ? data.SpeciesNames[species] : $"#{species}";

    private static async Task ListAsync(Grid host, string title, IEnumerable<ulong> trackers, Action<string> status)
    {
        var order = trackers.Distinct().ToArray();
        while (true)
        {
            var entries = Service.Store.Entries().ToDictionary(e => e.Tracker);
            var shown = order.Where(entries.ContainsKey).Select(t => entries[t]).ToArray();
            if (shown.Length == 0) return;
            var options = shown.Select((e, i) => new PadOption(Row(e, i), IconPath: e.Shiny ? "shiny" : "ball", Detail: Where(e.Tracker))).ToArray();
            var choice = await PadMenu.ShowAsync(host, title, null, options);
            if (choice is null) return;
            var index = Array.FindIndex(options, o => o.Label == choice);
            if (index >= 0) await EntryAsync(host, shown[index], status);
        }
    }

    private static string Row(HomeEntryInfo e, int index) =>
        $"{index + 1}. {e.Nickname} · Lv. {e.Level}{(e.InLatestImport ? "" : " (gone)")}";

    /// <summary>Where a HOME Pokémon is in the games, in a few words.</summary>
    internal static string Where(ulong tracker)
    {
        var mine = Service.Statuses.Where(s => s.Link.Tracker == tracker).ToArray();
        if (mine.Length == 0) return "Not found in your games";
        return string.Join(" · ", mine.Select(s => s.Link.GameLabel + s.State switch
        {
            HomeLinkState.ChangedInGame => ": HOME behind",
            HomeLinkState.HomeAhead => ": game behind",
            HomeLinkState.Diverged => ": both changed",
            HomeLinkState.CopyNotFound => ": not found",
            HomeLinkState.WaitingForHome => ": waiting for HOME",
            HomeLinkState.Unconfirmed => ": to confirm",
            HomeLinkState.NotInHome => ": not in HOME",
            _ => ": up to date",
        }));
    }

    // ── One HOME Pokémon ─────────────────────────────────────────────────────

    internal static async Task EntryAsync(Grid host, HomeEntryInfo entry, Action<string> status)
    {
        while (true)
        {
            var service = Service;
            var links = service.Statuses.Where(s => s.Link.Tracker == entry.Tracker).ToArray();
            var lines = new List<string>
            {
                $"OT {entry.OriginalTrainer} · from Gen {entry.OriginGeneration} · Lv. {entry.Level}" +
                (entry.Box is { } box ? $" · HOME box {box + 1}" + (entry.Slot is { } slot ? $" slot {slot + 1}" : "") : ""),
                entry.InLatestImport ? $"Tracker {entry.Key}" : $"Tracker {entry.Key} · not in HOME at the last full read",
            };
            var shelf = ShelfSaves();
            var history = PokemonHistorySetting.Active();
            foreach (var link in links)
            {
                lines.Add($"{link.Link.GameLabel}{(link.Link.DocumentId == HomeLink.BankDocument ? "" : $", box {link.Link.Box + 1}")}: {StateText(link.State)}");
                lines.AddRange(link.Changes.Select(c => "  · " + c.Text));
                lines.AddRange(link.HomeSide.Select(c => "  · " + c.Text));
                lines.AddRange(LinkStory(link.Link, shelf, history));
            }

            var options = new List<PadOption>
            {
                new("Copy to a game…", IconPath: "send", Detail: "A copy: HOME keeps its own. PKForge remembers they belong together."),
                new("Copy to the Bank", IconPath: "bank"),
                new("Send to Poképark", IconPath: "park", Detail: "It comes to live in the park. HOME is not changed."),
            };
            // Each option that acts on a link remembers it: labels name the game in different places.
            var linkOf = new Dictionary<string, HomeLinkStatus>(StringComparer.Ordinal);
            void ForLink(HomeLinkStatus link, PadOption option)
            {
                options.Add(option);
                linkOf[option.Label] = link;
            }
            foreach (var link in links)
            {
                var game = link.Link.GameLabel;
                if (link.State == HomeLinkState.Unconfirmed)
                    ForLink(link, new($"Confirm it is the one in {game}", IconPath: "check"));
                if (link.State is not (HomeLinkState.CopyNotFound or HomeLinkState.NotInHome))
                    ForLink(link, new($"Compare with {game}", IconPath: "info"));
                // HOME's newer data is merged into the copy: it keeps what only it has (met date
                // and place, PID, held item, ball), as the Pokémon's history carries it on.
                if (link.State is HomeLinkState.HomeAhead or HomeLinkState.Diverged)
                    ForLink(link, new($"Update the copy in {game} from HOME…", IconPath: "download",
                        Detail: link.State == HomeLinkState.Diverged ? "HOME wins: its newer data goes into the copy; its met data stays." : "HOME's newer data goes into the copy; its met data stays."));
                if (link.State is HomeLinkState.ChangedInGame or HomeLinkState.Diverged)
                    ForLink(link, new($"Build an updated copy from {game}…", IconPath: "update",
                        Detail: link.State == HomeLinkState.Diverged ? "The game wins: for a Switch game, to deposit into HOME." : "For a Switch game, to deposit into HOME again."));
                ForLink(link, new($"Unlink {game}", IconPath: "unlink"));
            }
            options.Add(new("Link to a game Pokémon…", IconPath: "link", Detail: "When PKForge cannot tell it is the same one."));
            options.Add(new("Forget this HOME Pokémon", IconPath: "delete", Detail: "Only PKForge's copy: HOME is not touched."));

            var choice = await PadMenu.ShowAsync(host, $"{entry.Nickname}{(entry.Shiny ? " ★" : "")}", string.Join("\n", lines), [.. options]);
            if (choice is null) return;
            var target = linkOf.GetValueOrDefault(choice);
            try
            {
                if (choice == "Copy to a game…") await CopyToGameAsync(host, entry, status);
                else if (choice == "Send to Poképark")
                    status(IPlatformApplication.Current!.Services.GetRequiredService<PokeparkService>().AddHomeVisitor(entry.Tracker));
                else if (choice == "Copy to the Bank")
                {
                    var added = service.CopyToBank(entry);
                    status(added is null ? "This HOME Pokémon could not be copied." : $"{entry.Nickname} was copied to the Bank (box {added.Box + 1}).");
                }
                else if (choice.StartsWith("Confirm it is", StringComparison.Ordinal) && target is not null)
                {
                    service.Confirm(target.Link);
                    await service.RefreshAsync(target.Link.Tracker);
                }
                else if (choice.StartsWith("Compare with", StringComparison.Ordinal) && target is not null) await CompareAsync(host, entry, target.Link);
                else if (choice.StartsWith("Build an updated copy", StringComparison.Ordinal) && target is not null) await BuildUpdateAsync(host, target.Link, status);
                else if (choice.StartsWith("Update the copy in", StringComparison.Ordinal) && target is not null)
                {
                    await UpdateGameAsync(host, target.Link, status); // its sync is worked out again as it is written
                }
                else if (choice.StartsWith("Unlink", StringComparison.Ordinal) && target is not null) service.Unlink(target.Link);
                else if (choice == "Link to a game Pokémon…") await LinkManuallyAsync(host, entry, status);
                else if (choice == "Forget this HOME Pokémon"
                    && await PadMenu.ConfirmAsync(host, "Forget it?", $"PKForge forgets its copy of {entry.Nickname} and its links. HOME is not touched; the next import brings it back.", "Forget"))
                {
                    service.Forget(entry.Tracker);
                    return;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AppLog.Error("home", $"HOME action '{choice}' failed", error);
                status(ErrorText.Plain(error));
            }
        }
    }

    /// <summary>
    /// How a link came to be and what HOME keeps for it: a link followed through PKForge's own
    /// transfers says so, Pokémon History (when on) gives the path it took, and a copy in an older
    /// game says what HOME holds that the game cannot (and whether it comes back on the way up).
    /// </summary>
    private static IEnumerable<string> LinkStory(HomeLink link, IReadOnlyList<DetectedSave> shelf, IPokemonHistoryStore? history)
    {
        if (link.Match == HomeMatchKind.Followed)
            yield return "  · followed: PKForge took it there, and it got a new identity on the way";
        PokemonHistoryRecord? record = null;
        try { record = history?.Find([link.Soul]); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        if (record?.GamesVisited() is { Count: > 1 } path)
            yield return "  · its path: " + string.Join(" → ", path);
        var generation = shelf.FirstOrDefault(s => s.DocumentId == link.DocumentId)?.Generation ?? 0;
        if (generation is > 0 and < 8)
            yield return history is null
                ? "  · HOME keeps what this game can't hold (its HOME tracker, met date and place, newer ribbons and marks). Turn on Pokémon History to bring them back when it goes to a newer game."
                : "  · HOME keeps what this game can't hold (its HOME tracker, met date and place, newer ribbons and marks); they come back when it goes to a newer game.";
    }

    private static string StateText(HomeLinkState state) => state switch
    {
        HomeLinkState.UpToDate => "up to date",
        HomeLinkState.ChangedInGame => "changed since its HOME copy (HOME is behind)",
        HomeLinkState.HomeAhead => "HOME's copy is newer (the game copy is behind)",
        HomeLinkState.Diverged => "changed in the game and in HOME: choose which one wins",
        HomeLinkState.CopyNotFound => "not found in that save at the last check",
        HomeLinkState.NotInHome => "HOME no longer has it",
        HomeLinkState.WaitingForHome => "updated copy built, waiting for HOME",
        HomeLinkState.Unconfirmed => "likely the same Pokémon: confirm it",
        _ => state.ToString(),
    };

    private static async Task<DetectedSave?> PickGameAsync(Grid host, string title, IReadOnlyList<DetectedSave> saves)
    {
        if (saves.Count == 0)
        {
            await PadMenu.ShowAsync(host, title, "No game to choose from: link one on Home first.", "OK");
            return null;
        }
        var labels = SaveTargets.Labels(saves);
        var choice = await PadMenu.ShowAsync(host, title, null,
            labels.Select((label, i) => new PadOption(label, IconPath: "game", Detail: SaveTargets.Detail(saves[i]))).ToArray());
        var index = Array.IndexOf(labels, choice);
        return index >= 0 ? saves[index] : null;
    }

    private static IReadOnlyList<DetectedSave> ShelfSaves() =>
        SaveTargets.LiveFirst(IPlatformApplication.Current?.Services.GetService<SavePickerViewModel>()?.Saves ?? []);

    private static async Task CopyToGameAsync(Grid host, HomeEntryInfo entry, Action<string> status)
    {
        if (await PickGameAsync(host, $"Copy {entry.Nickname} to…", ShelfSaves()) is not { } target) return;
        var service = Service;
        var preview = await service.PreviewCopyAsync(entry, target);
        if (preview is null) { status("PKForge's copy of this HOME Pokémon could not be read."); return; }
        if (!await TransferPreviewPrompt.ConfirmAsync(host, preview, entry.Nickname, target.GameLabel)) return;
        var outcome = await service.CopyToGameAsync(entry, target);
        status(outcome.Success ? $"{outcome.Message} Linked to its HOME copy." : outcome.Message);
    }

    private static async Task CompareAsync(Grid host, HomeEntryInfo entry, HomeLink link)
    {
        var services = IPlatformApplication.Current!.Services;
        var engine = services.GetRequiredService<ISaveEngine>();
        var summaries = services.GetRequiredService<IMonSummaryService>();
        var sprites = services.GetRequiredService<ISpriteService>();
        var service = Service;
        if (service.Entity(entry.Tracker) is not { } home || HomeTracking.GameCopy(home) is not { } held) return;
        if (await service.FindCopyAsync(link) is not { } game)
        {
            await PadMenu.ShowAsync(host, "Not found", $"{entry.Nickname} is not in {link.GameLabel} any more.", "OK");
            return;
        }
        var homeSummary = await Task.Run(() =>
        {
            using var session = engine.OpenEntitySession(held.Data, entry.Nickname, held.Format);
            return session is null ? null : summaries.Build(session, 0, 0, true);
        });
        var gameSummary = await Task.Run(() =>
        {
            using var session = engine.OpenEntitySession(game.Data, entry.Nickname, game.Format);
            return session is null ? null : summaries.Build(session, 0, 0, true);
        });
        if (homeSummary is null || gameSummary is null) return;
        await MonCompareScreen.ShowAsync(host, sprites, new CompareCandidate(homeSummary, "HOME"), new CompareCandidate(gameSummary, link.GameLabel));
    }

    private static async Task BuildUpdateAsync(Grid host, HomeLink link, Action<string> status)
    {
        var service = Service;
        if (!await PadMenu.ConfirmAsync(host, "An updated copy for HOME",
                "PKForge makes the HOME copy again with what it did in " + link.GameLabel + " on top, keeping its HOME tracker, and puts it in a Switch game for you to deposit into HOME.\n\n" +
                "This is a generated Pokémon, not an official transfer. HOME already holds the old copy under the same tracker: withdraw or release that one first, and HOME may still refuse or flag the new one.",
                "Continue"))
            return;
        var overlay = LoadingOverlay.Show(host, "Finding Switch games", "Only a Switch game can take it to HOME.");
        IReadOnlyList<DetectedSave> games;
        try { games = await service.HomeGamesAsync(overlay.Cancellation.Token); }
        finally { overlay.Close(); }
        if (await PickGameAsync(host, "Put the updated copy in…", games) is not { } target) return;
        var (copy, notes, refusal) = await service.BuildUpdateAsync(link, target);
        if (copy is null)
        {
            await PadMenu.ShowAsync(host, "Not built", refusal ?? "The updated copy could not be made.", "OK");
            return;
        }
        var transfer = IPlatformApplication.Current!.Services.GetRequiredService<TransferService>();
        var preview = await transfer.PreviewAsync(copy.Data, copy.Nickname, target, format: copy.Format);
        if (notes.Count > 0) await PadMenu.ShowAsync(host, "What it carries", "Carried over: " + string.Join(", ", notes) + ".", "OK");
        if (!await TransferPreviewPrompt.ConfirmAsync(host, preview, copy.Nickname, target.GameLabel)) return;
        var outcome = await service.SendUpdateAsync(link, copy, target);
        status(outcome.Success ? $"{outcome.Message} Deposit it into HOME from there; the next HOME read confirms it." : outcome.Message);
    }

    /// <summary>Shows what HOME's newer data brings to the game copy and what the game cannot take,
    /// then writes it into the copy's own slot (a restore point first). True when it was written.</summary>
    internal static async Task<bool> UpdateGameAsync(Grid host, HomeLink link, Action<string> status)
    {
        var service = Service;
        var (copy, game, applied, leftOut, refusal) = await service.PreviewGameUpdateAsync(link);
        if (copy is null || game is null)
        {
            await PadMenu.ShowAsync(host, "Nothing to update", refusal ?? "The game copy could not be updated.", "OK");
            return false;
        }
        var message = $"{service.Name(link.Tracker)} in {link.GameLabel}, box {game.Box + 1} slot {game.Slot + 1}, takes HOME's " +
            string.Join(", ", applied) + "." +
            (leftOut.Count > 0 ? "\n\nThe game cannot take: " + string.Join("; ", leftOut) + "." : "") +
            "\n\nEverything else stays as the game has it (its held item, PID, where it was met). " +
            (link.DocumentId == HomeLink.BankDocument ? "The Bank entry is replaced." : "A restore point of the save is kept first.");
        if (!await PadMenu.ConfirmAsync(host, "Update from HOME?", message, "Update")) return false;
        var (success, result) = await service.UpdateGameFromHomeAsync(link, copy, game);
        status(result);
        return success;
    }

    private static async Task LinkManuallyAsync(Grid host, HomeEntryInfo entry, Action<string> status)
    {
        var bankChoice = new DetectedSave(HomeLink.BankDocument, "Bank", "Bank", EmulatorKind.LinkedFile, false, null);
        if (await PickGameAsync(host, "Which game has it?", [.. ShelfSaves(), bankChoice]) is not { } save) return;
        var service = Service;
        var overlay = LoadingOverlay.Show(host, "Reading " + save.GameLabel, "Looking for its Pokémon.");
        IReadOnlyList<HomeGameSlot> slots;
        try
        {
            var all = await service.ReadGamesAsync(null, overlay.Cancellation.Token);
            slots = [.. all.Where(s => s.DocumentId == save.DocumentId)];
        }
        finally { overlay.Close(); }
        var home = service.Entity(entry.Tracker);
        var candidates = home is null ? slots : [.. slots.Where(s => HomeTracking.SameFamily(home, s.Data, s.Format))];
        if (candidates.Count == 0)
        {
            await PadMenu.ShowAsync(host, "None found", $"No Pokémon of {entry.Nickname}'s family in {save.GameLabel}.", "OK");
            return;
        }
        var options = candidates.Select((s, i) => new PadOption($"{i + 1}. Box {s.Box + 1}, slot {s.Slot + 1}", IconPath: "ball")).ToArray();
        var choice = await PadMenu.ShowAsync(host, $"Which one is {entry.Nickname}?", null, options);
        var index = Array.FindIndex(options, o => o.Label == choice);
        if (index < 0) return;
        service.LinkManually(entry, candidates[index]);
        await service.RefreshAsync(entry.Tracker);
    }

    // ── Reading HOME and the games ───────────────────────────────────────────

    internal static async Task CheckAsync(Grid host, Action<string> status)
    {
        var overlay = LoadingOverlay.Show(host, "Checking your games", "Comparing every game and the Bank with HOME.");
        try
        {
            var statuses = await Service.CheckAsync(new Progress<string>(text => overlay.Report(text, 0.5)), overlay.Cancellation.Token);
            var changed = statuses.Count(s => s.State == HomeLinkState.ChangedInGame);
            status(changed == 0 ? $"{statuses.Count} HOME Pokémon found in your games, all up to date." : $"{changed} changed in game since their HOME copy.");
        }
        catch (OperationCanceledException) { status("Check stopped."); }
        finally { overlay.Close(); }
    }

    private const string WholeDumpKey = "home.dump.whole";

    private static async Task ImportAsync(Grid host, Action<string> status)
    {
        // All of HOME or some boxes: only a dump of all of HOME can say which Pokémon left it.
        var remembered = Preferences.Default.Get(WholeDumpKey, true);
        PadOption whole = new("All of HOME", IconPath: "storage", Detail: "A dump of every box: a HOME Pokémon not in it has left HOME.");
        PadOption some = new("Some boxes", IconPath: "box", Detail: "Only adds and updates: nothing is marked as gone from HOME.");
        var choice = await PadMenu.ShowAsync(host, "What does the dump hold?", "Old dump files left in the folder count too: clear them out before dumping again.",
            remembered ? [whole, some] : [some, whole]);
        if (choice is null) return;
        var wholeHome = choice == whole.Label;
        Preferences.Default.Set(WholeDumpKey, wholeHome);
        var overlay = LoadingOverlay.Show(host, "Reading HOME dumps", "The files HOME-Live-Plugin wrote.");
        try
        {
            var (read, changed, unreadable) = await Service.ImportDumpFolderAsync(wholeHome, new Progress<string>(text => overlay.Report(text, 0.5)), overlay.Cancellation.Token);
            status($"{read} HOME Pokémon read, {changed} new or changed" + (unreadable > 0
                ? $", {unreadable} files unreadable{(wholeHome ? ", so none were marked as gone from HOME" : "")}."
                : "."));
        }
        catch (OperationCanceledException) { status("Import stopped."); }
        catch (Exception error)
        {
            AppLog.Error("home", "Reading the HOME dump folder failed", error);
            status(ErrorText.Plain(error));
            return;
        }
        finally { overlay.Close(); }
        await CheckAsync(host, status);
    }

    internal static async Task ReadSwitchAsync(Grid host, Action<string> status)
    {
        var service = Service;
        var address = await TextPopup.ShowLineAsync(host, "Switch IP address",
            "In sys-botbase's Switch: System Settings › Internet shows it. HOME must be open, and tapped once.", service.SwitchHost, "Connect");
        if (string.IsNullOrWhiteSpace(address)) return;
        var range = await PadMenu.ShowAsync(host, "Which boxes?", "Reading all 300 takes a few minutes over Wi-Fi.",
            new PadOption("All boxes", Detail: "Also shows which HOME Pokémon left HOME."),
            new PadOption("Boxes 1–10"),
            new PadOption("Boxes 1–50"));
        (int First, int Last)? boxes = range switch
        {
            "All boxes" => (0, HomeOffsets.BoxCount - 1),
            "Boxes 1–10" => (0, 9),
            "Boxes 1–50" => (0, 49),
            _ => null,
        };
        if (boxes is not { } span) return;
        var overlay = LoadingOverlay.Show(host, "Reading HOME", "Nothing is written to the Switch.");
        try
        {
            var (read, changed, version, unreadable) = await service.ReadSwitchAsync(address.Trim(), span.First, span.Last,
                new Progress<string>(text => overlay.Report(text, 0.5)), overlay.Cancellation.Token);
            status(unreadable == 0
                ? $"HOME {version}: {read} Pokémon read, {changed} new or changed."
                : $"HOME {version}: {read} Pokémon read, {changed} new or changed. {unreadable} could not be read, so none were marked as gone from HOME.");
        }
        catch (OperationCanceledException) { status("Reading HOME stopped."); return; }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException or System.Net.Sockets.SocketException)
        {
            AppLog.Error("home", "Reading HOME off the Switch failed", error);
            await PadMenu.ShowAsync(host, "Could not read HOME", error.Message, "OK");
            return;
        }
        finally { overlay.Close(); }
        await CheckAsync(host, status);
    }
}
