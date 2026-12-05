using PKForge.Domain;
using PKForge.Engine.Cobblemon;

namespace PKForge.App.Views;

/// <summary>
/// Cobblemon Transporter 2, from Home's Cobblemon card: the player's named Cobblemon saves and
/// Legacy Transporter folders. Picking one opens it like a game; Add names a new one; Manage
/// renames one, sets its boxes or takes it off the list (its files are never touched).
/// </summary>
public static class CobblemonMenu
{
    private static CobblemonSaveStore Store => IPlatformApplication.Current!.Services.GetRequiredService<CobblemonSaveStore>();

    /// <summary>The entry to open, or null when the player backed out.</summary>
    public static async Task<CobblemonEntry?> ShowAsync(Grid host)
    {
        while (true)
        {
            var entries = Store.All;
            var options = entries.Select(e => new PadOption(e.Name, IconPath: e.Kind == CobblemonPackKind.Legacy ? "folder" : "ball", Detail: Describe(e))).ToList();
            options.Add(new("Add…", IconPath: "create", Detail: "A Cobblemon save, or a Legacy Transporter folder."));
            if (entries.Count > 0) options.Add(new("Manage…", IconPath: "rename", Detail: "Rename, set boxes, or remove from this list."));
            var choice = await PadMenu.ShowAsync(host, "Cobblemon Transporter 2",
                entries.Count == 0 ? "Open Cobblemon saves like a game, and move Pokémon to and from your games, the Bank and HOME." : "Close Minecraft (or stop the server) before saving.",
                [.. options]);
            if (choice is null) return null;
            if (choice == "Add…")
            {
                if (await AddAsync(host) is { } added) return added;
                continue;
            }
            if (choice == "Manage…")
            {
                await ManageAsync(host);
                continue;
            }
            var index = options.FindIndex(o => o.Label == choice);
            if (index >= 0 && index < entries.Count) return entries[index];
        }
    }

    private static string Describe(CobblemonEntry entry) => entry.Kind == CobblemonPackKind.Legacy
        ? "Legacy Transporter folder"
        : (entry.PartyPath, entry.PcPath) switch
        {
            (not null, not null) => "Party and PC",
            (not null, null) => "Party only",
            _ => "PC only",
        } + (entry.Boxes > 0 ? $" · {entry.Boxes} boxes" : "");

    private static async Task<CobblemonEntry?> AddAsync(Grid host)
    {
        var services = IPlatformApplication.Current!.Services;
        var kind = await PadMenu.ShowAsync(host, "Add to Transporter", null,
            new PadOption("Cobblemon Save", IconPath: "ball", Detail: "The party and/or PC .dat file (playerpartystore, pcstore)."),
            new PadOption("Legacy Transporter", IconPath: "folder", Detail: "A folder of Cobblemon Transporter .json files."));
        if (kind is null) return null;

        string? party = null, pc = null, folder = null;
        var suggested = "Cobblemon";
        if (kind == "Legacy Transporter")
        {
            if (services.GetService<IFolderPicker>() is not { } folders) return null;
            if (await folders.PickFolderAsync() is not { } picked) return null;
            folder = picked.TreeId;
            suggested = picked.DisplayName;
        }
        else
        {
            if (services.GetService<IDocumentPicker>() is not { } picker) return null;
            if (await PadMenu.ConfirmAsync(host, "Party file", "Pick the party file (playerpartystore/…/<uuid>.dat), or skip it.", "Pick") &&
                await picker.PickSaveAsync() is { } partyFile)
                party = partyFile.DocumentId;
            if (await PadMenu.ConfirmAsync(host, "PC file", "Pick the PC file (pcstore/…/<uuid>.dat), or skip it.", "Pick") &&
                await picker.PickSaveAsync() is { } pcFile)
                pc = pcFile.DocumentId;
            if (party is null && pc is null) return null;
        }

        var name = await TextPopup.ShowLineAsync(host, "Name it", "A name for this save", suggested, "Add");
        if (name is null) return null;
        var entry = Store.Add(name, kind == "Legacy Transporter" ? CobblemonPackKind.Legacy : CobblemonPackKind.Save, party, pc, folder);
        return entry;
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
        var choice = await PadMenu.ShowAsync(host, entry.Name, Describe(entry),
            new PadOption("Rename", IconPath: "rename"),
            new PadOption("Boxes", IconPath: "box", Detail: entry.Boxes > 0 ? $"{entry.Boxes} boxes" : "As the save has them (Cobblemon starts with 40)."),
            new PadOption("Remove from list", IconPath: "delete", Detail: "The files stay where they are."));
        switch (choice)
        {
            case "Rename":
                var name = await TextPopup.ShowLineAsync(host, "Rename", "A name for this save", entry.Name);
                if (!string.IsNullOrWhiteSpace(name)) Store.Update(entry with { Name = name.Trim() });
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
