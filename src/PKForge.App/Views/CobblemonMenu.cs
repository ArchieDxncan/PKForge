using PKForge.App.Services;
using PKForge.Domain;
using PKForge.Engine.Cobblemon;

namespace PKForge.App.Views;

/// <summary>
/// Cobblemon Transporter 2, from Home's Cobblemon card: the player's named Cobblemon saves and
/// Legacy Transporter folders. Picking one opens it like a game; Add sets up a new one on one screen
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
            var options = entries.Select(e => new PadOption(e.Name, IconPath: e.CopyPath is not null ? "cloud" : e.Kind == CobblemonPackKind.Legacy ? "folder" : "ball", Detail: Describe(e))).ToList();
            // The other PCs' Cobblemon worlds, from Google Drive: opened and edited here, saved back to Drive.
            var cloud = (IPlatformApplication.Current?.Services.GetService<DriveMirror>()?.CloudShelf ?? []).Where(c => c.IsCobblemon).ToList();
            var cloudLabels = cloud.Select(c => $"{c.Card?.GameLabel ?? Path.GetFileNameWithoutExtension(c.FileName)} ({c.Device})").ToList();
            options.AddRange(cloud.Select((c, i) => new PadOption(cloudLabels[i], IconPath: "cloud",
                Detail: $"On {c.Device}, from Google Drive · {c.Modified.ToLocalTime():MMM d, HH:mm}")));
            options.Add(new("Add…", IconPath: "create", Detail: "A Cobblemon save, or a Legacy Transporter folder."));
            if (entries.Count > 0) options.Add(new("Manage…", IconPath: "rename", Detail: "Rename, change files, set boxes, or remove from this list."));
            var choice = await PadMenu.ShowAsync(host, "Cobblemon Transporter 2",
                entries.Count == 0 ? "Open Cobblemon saves like a game, and move Pokémon to and from your games, the Bank and HOME." : "Close Minecraft (or stop the server) before saving.",
                [.. options]);
            if (choice is null) return null;
            if (choice == "Add…")
            {
                if (await AddAsync(host) is { } added) return new PickedDocument(added.DocumentId, added.Name);
                continue;
            }
            if (choice == "Manage…")
            {
                await ManageAsync(host);
                continue;
            }
            var index = options.FindIndex(o => o.Label == choice);
            if (index >= 0 && index < entries.Count) return new PickedDocument(entries[index].DocumentId, entries[index].Name);
            if (index >= entries.Count && index < entries.Count + cloud.Count) return new PickedDocument(cloud[index - entries.Count].DocumentId, choice);
        }
    }

    private static string Describe(CobblemonEntry entry) => entry.CopyPath is not null
        ? "From another PC, through the PKForge folder" + (entry.Boxes > 0 ? $" · {entry.Boxes} boxes" : "")
        : entry.Kind == CobblemonPackKind.Legacy
        ? "Legacy Transporter folder"
        : (entry.PartyPath, entry.PcPath) switch
        {
            (not null, not null) => "Party and PC",
            (not null, null) => "Party only",
            _ => "PC only",
        } + (entry.Boxes > 0 ? $" · {entry.Boxes} boxes" : "");

    private static async Task<CobblemonEntry?> AddAsync(Grid host)
    {
        var kind = await PadMenu.ShowAsync(host, "Add to Transporter", null,
            new PadOption("Cobblemon Save", IconPath: "ball", Detail: "The party and/or PC .dat file (playerpartystore, pcstore)."),
            new PadOption("Legacy Transporter", IconPath: "folder", Detail: "A folder of Cobblemon Transporter .json files."));
        if (kind is null) return null;
        var draft = new Draft(kind == "Legacy Transporter" ? CobblemonPackKind.Legacy : CobblemonPackKind.Save, "", null, null, null);
        if (await SetupAsync(host, "Add to Transporter", draft, "Add") is not { } done) return null;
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
        var legacy = draft.Kind == CobblemonPackKind.Legacy;
        while (true)
        {
            var options = new List<PadOption>();
            if (legacy)
                options.Add(new("Folder", IconPath: "folder", Detail: Shown(draft.Folder) ?? "Not set: the folder of Transporter .json files."));
            else
            {
                options.Add(new("Party file", IconPath: "ball", Detail: Shown(draft.Party) ?? "Not set (optional): playerpartystore/…/<uuid>.dat"));
                options.Add(new("PC file", IconPath: "box", Detail: Shown(draft.Pc) ?? "Not set (optional): pcstore/…/<uuid>.dat"));
            }
            options.Add(new("Name", IconPath: "rename", Detail: draft.Name.Length > 0 ? draft.Name : "Not set"));
            var ready = legacy ? draft.Folder is not null : draft.Party is not null || draft.Pc is not null;
            options.Add(new(confirm, IconPath: "create", Detail: ready ? null : legacy ? "Set the folder first." : "Set the party file, the PC file, or both."));

            var choice = await PadMenu.ShowAsync(host, title, legacy ? null : "Set one file or both. They are usually named after your Minecraft UUID.", [.. options]);
            if (choice is null) return null;
            switch (choice)
            {
                case "Folder":
                    if (await PathAsync(host, "Folder", draft.Folder, folder: true) is { } folder)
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
            options.Add(new("Files", IconPath: entry.Kind == CobblemonPackKind.Legacy ? "folder" : "file",
                Detail: entry.Kind == CobblemonPackKind.Legacy ? Shown(entry.FolderId) : "Change the party or PC file."));
        options.Add(new("Boxes", IconPath: "box", Detail: entry.Boxes > 0 ? $"{entry.Boxes} boxes" : "As the save has them (Cobblemon starts with 40)."));
        options.Add(new("Remove from list", IconPath: "delete", Detail: entry.CopyPath is null ? "The files stay where they are." : "PKForge stops syncing it here. The folder keeps its copy."));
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
                if (moved && sessions.Current?.Document.DocumentId == entry.DocumentId) sessions.Close();
                Store.Update(entry with { Name = edited.Name, PartyPath = edited.Party, PcPath = edited.Pc, FolderId = edited.Folder });
                break;
            case "Boxes":
                var text = await TextPopup.ShowLineAsync(host, "Boxes", "How many boxes to show (1–500, empty for the save's own)",
                    entry.Boxes > 0 ? entry.Boxes.ToString() : "", numeric: true);
                if (text is null) break;
                var boxes = int.TryParse(text.Trim(), out var n) ? Math.Clamp(n, 1, 500) : 0;
                Store.Update(entry with { Boxes = boxes });
                break;
            case "Remove from list":
                if (await PadMenu.ConfirmAsync(host, "Remove from list?", $"{entry.Name} leaves the Transporter list. Its files are not touched.", "Remove"))
                    Store.Remove(entry.Id);
                break;
        }
    }
}
