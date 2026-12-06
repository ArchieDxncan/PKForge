using PKForge.App.Services;
using PKForge.Domain;
using PKForge.Engine.Cobblemon;

namespace PKForge.App.Views;

/// <summary>
/// Cobblemon Transporter 2, from Home's Cobblemon card: the player's named Cobblemon worlds, saves and
/// Legacy Transporter folders. Picking one opens it like a game (a world first lists its players); Add sets up a new one on one screen
/// (its files and name); Manage renames one, changes its files, sets its boxes or takes it off the
/// list (its files are never touched).
/// </summary>
public static class CobblemonMenu
{
    private static CobblemonSaveStore Store => IPlatformApplication.Current!.Services.GetRequiredService<CobblemonSaveStore>();

    /// <summary>The entry to open, or null when the player backed out.</summary>
    public static async Task<PickedDocument?> ShowAsync(Grid host)
    {
        while (true)
        {
            var entries = Store.All;
            // A world from another PC (through the PKForge folder) carries a cloud.
            var options = entries.Select(e => new PadOption(e.Name, IconPath: e.CopyPath is not null ? "cloud" : e.Kind switch { CobblemonPackKind.Legacy => "folder", CobblemonPackKind.World => "map", _ => "ball" }, Detail: Describe(e))).ToList();
            // The other PCs' Cobblemon worlds, from Google Drive: opened and edited here, saved back to Drive.
            var cloud = (IPlatformApplication.Current?.Services.GetService<DriveMirror>()?.CloudShelf ?? []).Where(c => c.IsCobblemon).ToList();
            var cloudLabels = cloud.Select(c => $"{c.Card?.GameLabel ?? Path.GetFileNameWithoutExtension(c.FileName)} ({c.Device})").ToList();
            options.AddRange(cloud.Select((c, i) => new PadOption(cloudLabels[i], IconPath: "cloud",
                Detail: $"On {c.Device}, from Google Drive · {c.Modified.ToLocalTime():MMM d, HH:mm}")));
            options.Add(new("Add…", IconPath: "create"));
            if (entries.Count > 0) options.Add(new("Manage…", IconPath: "rename"));
            var choice = await PadMenu.ShowAsync(host, "Cobblemon Transporter 2",
                entries.Count == 0 ? "Add a Cobblemon world to move its Pokémon to and from your games." : "Close Minecraft before saving.",
                [.. options]);
            if (choice is null) return null;
            if (choice == "Add…")
            {
                if (await AddAsync(host) is not { } added) continue;
                if (added.Kind != CobblemonPackKind.World) return new PickedDocument(added.DocumentId, added.Name);
                if (await PlayersAsync(host, added) is { } first) return first;
                continue;
            }
            if (choice == "Manage…")
            {
                await ManageAsync(host);
                continue;
            }
            var index = options.FindIndex(o => o.Label == choice);
            if (index >= 0 && index < entries.Count)
            {
                if (entries[index].Kind != CobblemonPackKind.World) return new PickedDocument(entries[index].DocumentId, entries[index].Name);
                if (await PlayersAsync(host, entries[index]) is { } player) return player;
                continue;
            }
            if (index >= entries.Count && index < entries.Count + cloud.Count) return new PickedDocument(cloud[index - entries.Count].DocumentId, choice);
        }
    }

    /// <summary>A world's players, by name: the one picked opens. Null when the player backed out.</summary>
    private static async Task<PickedDocument?> PlayersAsync(Grid host, CobblemonEntry world)
    {
        var players = Store.PlayersOf(world);
        if (players.Count == 0)
        {
            await PadMenu.ShowAsync(host, world.Name, "No one in this world has Cobblemon Pokémon yet.", "OK");
            return null;
        }
        // Names from the world's own name cache (and Mojang); a copy from another PC carries the names that PC knew.
        var names = world is { CopyPath: null, FolderId: { } folder }
            ? await CobblemonWorld.NamesAsync(CobblemonWorld.Players(folder), IPlatformApplication.Current!.Services.GetService<CobblemonPlayerNames>())
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var player in players)
            if (Pack(player) is { } pack)
                foreach (var (uuid, name) in pack.Players) names.TryAdd(uuid, name);
        var listed = players.Select(p => (Entry: p, Uuid: CobblemonSaveStore.PlayerOf(p.Id)!))
            .Select(p => (p.Entry, p.Uuid, Label: CobblemonWorld.Label(p.Uuid, names)))
            .OrderBy(p => p.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        // Two players under one label (both unnamed, their UUIDs alike) still need telling apart.
        var labels = listed.Select(p => listed.Count(q => q.Label == p.Label) > 1 ? $"{p.Label} ({p.Uuid})" : p.Label).ToList();
        var options = listed.Select((p, i) => new PadOption(labels[i], IconPath: "trainer", Detail: Contents(p.Entry))).ToArray();
        while (true)
        {
            var choice = await PadMenu.ShowAsync(host, world.Name, null, options);
            if (choice is null) return null;
            var index = labels.IndexOf(choice);
            if (index < 0) continue;
            return new PickedDocument(listed[index].Entry.DocumentId, $"{world.Name} · {listed[index].Label}");
        }
    }

    private static string Describe(CobblemonEntry entry) => entry.Kind switch
    {
        CobblemonPackKind.World => Store.PlayersOf(entry).Count switch
        {
            0 => "World · no players yet",
            1 => "World · 1 player",
            var n => $"World · {n} players",
        },
        CobblemonPackKind.Legacy => "Legacy Transporter folder",
        _ => Contents(entry) + (entry.Boxes > 0 ? $" · {entry.Boxes} boxes" : ""),
    };

    /// <summary>What a save holds: its files, or for a copy from another PC what its copy carries.</summary>
    private static string Contents(CobblemonEntry entry)
    {
        var (party, pc) = entry.CopyPath is null
            ? (entry.PartyPath is not null, entry.PcPath is not null)
            : Pack(entry) is { } pack ? (pack.File(CobblemonPackFile.Party) is not null, pack.File(CobblemonPackFile.Pc) is not null) : (true, true);
        return (party, pc) switch
        {
            (true, true) => "Party and PC",
            (true, false) => "Party only",
            _ => "PC only",
        };
    }

    /// <summary>A copy's pack, or null for an entry with Minecraft files here or a copy that can't be read.</summary>
    private static CobblemonPack? Pack(CobblemonEntry entry)
    {
        if (entry.CopyPath is not { } copy) return null;
        try { return CobblemonPack.Read(File.ReadAllBytes(copy)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return null; }
    }

    private static async Task<CobblemonEntry?> AddAsync(Grid host)
    {
        var kind = await PadMenu.ShowAsync(host, "Add", null,
            new PadOption("Cobblemon World", IconPath: "map", Detail: "Every player in a world."),
            new PadOption("Cobblemon Save", IconPath: "ball", Detail: "One player's party and PC files."),
            new PadOption("Legacy Transporter", IconPath: "folder", Detail: "A Transporter 1 folder."));
        if (kind is null) return null;
        var draft = new Draft(kind switch
        {
            "Cobblemon World" => CobblemonPackKind.World,
            "Legacy Transporter" => CobblemonPackKind.Legacy,
            _ => CobblemonPackKind.Save,
        }, "", null, null, null);
        if (await SetupAsync(host, "Add", draft, "Add") is not { } done) return null;
        return Store.Add(done.Name, done.Kind, done.Party, done.Pc, done.Folder);
    }

    /// <summary>An entry being set up: its name and files, before it is added or saved.</summary>
    private sealed record Draft(CobblemonPackKind Kind, string Name, string? Party, string? Pc, string? Folder);

    /// <summary>
    /// One screen for an entry's files and name: each row shows what is set, and choosing it picks,
    /// types or clears it. Returns the draft once <paramref name="confirm"/> is chosen with what it needs.
    /// </summary>
    private static async Task<Draft?> SetupAsync(Grid host, string title, Draft draft, string confirm)
    {
        // A world and a Transporter folder are both one folder.
        var oneFolder = draft.Kind is CobblemonPackKind.Legacy or CobblemonPackKind.World;
        var world = draft.Kind == CobblemonPackKind.World;
        while (true)
        {
            var options = new List<PadOption>();
            if (oneFolder)
                options.Add(new("Folder", IconPath: "folder", Detail: Shown(draft.Folder) ?? "Not set"));
            else
            {
                options.Add(new("Party file", IconPath: "ball", Detail: Shown(draft.Party) ?? "Optional"));
                options.Add(new("PC file", IconPath: "box", Detail: Shown(draft.Pc) ?? "Optional"));
            }
            options.Add(new("Name", IconPath: "rename", Detail: draft.Name.Length > 0 ? draft.Name : "Not set"));
            var ready = oneFolder ? draft.Folder is not null : draft.Party is not null || draft.Pc is not null;
            options.Add(new(confirm, IconPath: "create", Detail: ready ? null : oneFolder ? "Set the folder first." : "Set a party or PC file first."));

            var choice = await PadMenu.ShowAsync(host, title,
                world ? "The world's folder." : oneFolder ? null : "The party file, the PC file, or both.", [.. options]);
            if (choice is null) return null;
            switch (choice)
            {
                case "Folder":
                    if (await PathAsync(host, "Folder", draft.Folder, folder: true) is not { } folder) break;
                    if (world && (folder.Path is null || !CobblemonWorld.IsWorld(folder.Path)))
                    {
                        await PadMenu.ShowAsync(host, "Folder", "That folder isn't a world with Cobblemon Pokémon in it.", "OK");
                        break;
                    }
                    draft = draft with { Folder = folder.Path, Name = draft.Name.Length > 0 ? draft.Name : folder.Name ?? "" };
                    break;
                case "Party file":
                    if (await PathAsync(host, "Party file", draft.Party, folder: false) is { } party) draft = draft with { Party = party.Path };
                    break;
                case "PC file":
                    if (await PathAsync(host, "PC file", draft.Pc, folder: false) is { } pc) draft = draft with { Pc = pc.Path };
                    break;
                case "Name":
                    if (await TextPopup.ShowLineAsync(host, "Name it", "A name for this save", draft.Name.Length > 0 ? draft.Name : "Cobblemon") is { } typedName
                        && !string.IsNullOrWhiteSpace(typedName))
                        draft = draft with { Name = typedName.Trim() };
                    break;
                default:
                    if (choice != confirm || !ready) break;
                    if (draft.Name.Length == 0)
                    {
                        var named = await TextPopup.ShowLineAsync(host, "Name it", "A name for this save", "Cobblemon", confirm);
                        if (string.IsNullOrWhiteSpace(named)) break;
                        draft = draft with { Name = named.Trim() };
                    }
                    return draft;
            }
        }
    }

    /// <summary>A file or folder for a row: picked, typed (Windows), or cleared. Null when the player backed out;
    /// a null <c>Path</c> clears the row.</summary>
    private static async Task<(string? Path, string? Name)?> PathAsync(Grid host, string what, string? current, bool folder)
    {
        var services = IPlatformApplication.Current!.Services;
        var typed = OperatingSystem.IsWindows();
        var options = new List<PadOption> { new(folder ? "Pick folder" : "Pick file", IconPath: folder ? "folder" : "file") };
        if (typed) options.Add(new("Type path", IconPath: "rename", Detail: current));
        if (current is not null && !folder) options.Add(new("Clear", IconPath: "clear", Detail: "No " + what.ToLowerInvariant()));
        var choice = await PadMenu.ShowAsync(host, what, current is null ? null : Shown(current), [.. options]);
        switch (choice)
        {
            case "Pick folder":
                return services.GetService<IFolderPicker>() is { } folders && await folders.PickFolderAsync() is { } picked ? (picked.TreeId, picked.DisplayName) : null;
            case "Pick file":
                return services.GetService<IDocumentPicker>() is { } picker && await picker.PickSaveAsync() is { } file ? (file.DocumentId, file.DisplayName) : null;
            case "Type path":
                var text = await TextPopup.ShowLineAsync(host, what, folder ? "The folder's full path" : "The .dat file's full path", current ?? "");
                if (string.IsNullOrWhiteSpace(text)) return null;
                var path = text.Trim().Trim('"');
                if (folder ? !Directory.Exists(path) : !File.Exists(path))
                {
                    await PadMenu.ShowAsync(host, what, $"Nothing is at {path}.", "OK");
                    return null;
                }
                return (path, Path.GetFileName(path.TrimEnd('\\', '/')));
            case "Clear":
                return (null, null);
            default:
                return null;
        }
    }

    /// <summary>A path short enough to read: its last folders and the file, wherever it came from.</summary>
    private static string? Shown(string? path)
    {
        if (path is null) return null;
        var text = Uri.UnescapeDataString(path).Replace('\\', '/');
        var parts = text.Split(['/', ':'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 3 ? text : "…/" + string.Join('/', parts[^3..]);
    }

    private static async Task ManageAsync(Grid host)
    {
        while (true)
        {
            var entries = Store.All;
            if (entries.Count == 0) return;
            var options = entries.Select(e => new PadOption(e.Name, IconPath: "rename", Detail: Describe(e))).ToArray();
            var choice = await PadMenu.ShowAsync(host, "Manage", null, options);
            var index = Array.FindIndex(options, o => o.Label == choice);
            if (index < 0) return;
            await EditAsync(host, entries[index]);
        }
    }

    private static async Task EditAsync(Grid host, CobblemonEntry entry)
    {
        var options = new List<PadOption> { new("Rename", IconPath: "rename") };
        // Another PC's world has no Minecraft files here: PKForge keeps it whole.
        if (entry.CopyPath is null)
            options.Add(new("Files", IconPath: entry.Kind == CobblemonPackKind.Save ? "file" : "folder",
                Detail: entry.Kind == CobblemonPackKind.Save ? null : Shown(entry.FolderId)));
        options.Add(new("Boxes", IconPath: "box", Detail: entry.Boxes > 0 ? $"{entry.Boxes} boxes" : "As the save has them"));
        options.Add(new("Remove from list", IconPath: "delete", Detail: entry.CopyPath is null ? "Its Minecraft files aren't touched." : null));
        var choice = await PadMenu.ShowAsync(host, entry.Name, Describe(entry), [.. options]);
        switch (choice)
        {
            case "Rename":
                var name = await TextPopup.ShowLineAsync(host, "Rename", "A name for this save", entry.Name);
                if (!string.IsNullOrWhiteSpace(name)) Store.Update(entry with { Name = name.Trim() });
                break;
            case "Files":
                var draft = new Draft(entry.Kind, entry.Name, entry.PartyPath, entry.PcPath, entry.FolderId);
                if (await SetupAsync(host, entry.Name, draft, "Save") is not { } edited) break;
                var moved = edited.Party != entry.PartyPath || edited.Pc != entry.PcPath || edited.Folder != entry.FolderId;
                // An open copy of the old files must never be written over the new ones.
                var sessions = IPlatformApplication.Current!.Services.GetRequiredService<ISaveSessionService>();
                if (moved && sessions.Current?.Document.DocumentId is { } open
                    && (open == entry.DocumentId || open.StartsWith(entry.DocumentId + CobblemonSaveStore.PlayerSeparator, StringComparison.Ordinal)))
                    sessions.Close();
                Store.Update(entry with { Name = edited.Name, PartyPath = edited.Party, PcPath = edited.Pc, FolderId = edited.Folder });
                break;
            case "Boxes":
                var text = await TextPopup.ShowLineAsync(host, "Boxes", "1–500, or empty to match the save",
                    entry.Boxes > 0 ? entry.Boxes.ToString() : "", numeric: true);
                if (text is null) break;
                var boxes = int.TryParse(text.Trim(), out var n) ? Math.Clamp(n, 1, 500) : 0;
                Store.Update(entry with { Boxes = boxes });
                break;
            case "Remove from list":
                if (await PadMenu.ConfirmAsync(host, "Remove from list?", entry.CopyPath is null
                    ? $"{entry.Name} is removed from the list and from sync. Its Minecraft files aren't touched."
                    : $"{entry.Name} is removed from the list and from sync.", "Remove"))
                    Store.Remove(entry.Id);
                break;
        }
    }
}
