using System.Collections.Concurrent;
using System.Text.Json;
using PKForge.Domain;
using PKForge.Engine.Home;
using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>
/// The Bank's Pokémon in their HOME form (<see cref="HomeForm"/>): the Bank keeps each one's exact
/// bytes as they came in, and beside them the form HOME would hold it in, with the play it had
/// in its game on top. The Bank shows that form, and gives it to Switch games; older games get
/// the exact bytes. A form is rebuilt when the bytes, the HOME link, HOME's copy or Pokémon
/// History's setting change, and kept on disk (<c>bank-homeform/</c>) as a cache: it can always be
/// made again, so archives and the PKForge folder leave it out. Settings › Look and feel turns it off.
/// </summary>
public static class BankHomeForms
{
    private const string OnKey = "bank.homeform";
    private static readonly ConcurrentDictionary<Guid, (string Key, HomeGameCopy? Form, bool Synced)> Memory = new();
    // The forms made for one Switch game ("PB7"...), by entry: memory only, they are quick to make again.
    private static readonly ConcurrentDictionary<(Guid, string), (string Key, HomeGameCopy? Form)> ForFormat = new();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>True (the default) when the Bank shows its Pokémon in their HOME form and gives it to Switch games.</summary>
    public static bool On
    {
        get => Preferences.Default.Get(OnKey, true);
        set => Preferences.Default.Set(OnKey, value);
    }

    private static string Folder => Path.Combine(FileSystem.AppDataDirectory, "bank-homeform");

    /// <summary>What the Bank shows of <paramref name="entry"/>: its HOME form when that is on and it
    /// has one, else its own bytes.</summary>
    public static (byte[] Data, string? Format, bool IsHomeForm) Shown(BankEntry entry, byte[] original) =>
        On && Get(entry, original) is { } form ? (form.Data, form.Format, true) : (original, entry.Info.Format, false);

    /// <summary>What a game gets of <paramref name="entry"/>: a Switch game its HOME form (its tracker,
    /// ribbons and marks with it), any other game its own bytes, exactly as they came in. A Cobblemon
    /// world reads as generation 9 but is no HOME game: it gets the Pokémon's own bytes, so nothing a
    /// Switch game's form changes (moves, a restored Scarlet copy) reaches Minecraft.
    /// <paramref name="documentId"/> is the target's; null means the open save.</summary>
    /// A Pokémon that came from HOME is made from HOME's own data for the game it goes to (Let's Go
    /// gets its Let's Go awakening values, size and moves back) when the game's label says which it is.
    public static (byte[] Data, string? Format) ForGame(BankEntry entry, byte[] original, int generation, string gameLabel, string? documentId = null)
    {
        if (!On || ShelfFilter.ConsoleOf(generation, gameLabel) != "Switch" || IsCobblemon(documentId)) return (original, entry.Info.Format);
        if (ShelfFilter.SwitchFormatOf(generation, gameLabel) is { } format && GetFor(entry, original, format) is { } exact)
            return (exact.Data, exact.Format);
        return Get(entry, original) is { } form ? (form.Data, form.Format) : (original, entry.Info.Format);
    }

    /// <summary>
    /// The entry's form for the Switch game whose format is <paramref name="format"/>, from the HOME
    /// record the Bank kept with it, else from its HOME link's copy. Null when it has neither (the
    /// general HOME form, or its own bytes, then go).
    /// </summary>
    private static HomeGameCopy? GetFor(BankEntry entry, byte[] original, string format)
    {
        try
        {
            var services = IPlatformApplication.Current?.Services;
            var kept = services?.GetService<IBankService>()?.HomeRecord(entry.Id);
            HomeEntity? home = HomeTracking.ReadRecord(kept);
            var homeKey = kept is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(kept))[..24];
            if (home is null)
            {
                if (services?.GetService<HomeTrackerService>() is not { } tracking) return null;
                var soul = HomeTracking.SoulOf(original, entry.Info.Format);
                var link = soul is null ? null : tracking.Store.Links().FirstOrDefault(l => l.DocumentId == HomeLink.BankDocument && l.Soul == soul);
                if (link is null) return null;
                home = tracking.Entity(link.Tracker);
                homeKey = $"{link.Tracker:X16}|{tracking.Store.Entries().FirstOrDefault(e => e.Tracker == link.Tracker)?.Hash}";
            }
            if (home is null) return null;
            var key = $"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))[..24]}|{homeKey}";
            if (ForFormat.TryGetValue((entry.Id, format), out var known) && known.Key == key) return known.Form;
            var form = HomeForm.Build(original, entry.Info.Format, home, PokemonHistorySetting.Active(), out _, format);
            ForFormat[(entry.Id, format)] = (key, form);
            return form;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            AppLog.Warn("bank", $"{entry.Info.Nickname}'s HOME data for that game could not be used: {error.Message}");
            return null;
        }
    }

    private static bool IsCobblemon(string? documentId) =>
        PKForge.Engine.Cobblemon.CobblemonSaveStore.IsEntry(documentId
            ?? IPlatformApplication.Current?.Services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId ?? "");

    /// <summary>True when the entry is synced with HOME and was last shown in that HOME form, different
    /// from its own bytes (from memory only: a painter asks it on every frame). A Pokémon not in
    /// HOME is never labelled, even when the Bank shows it in a Switch-ready form.</summary>
    public static bool ShownAsHome(Guid id) => On && Memory.TryGetValue(id, out var known) && known.Form is not null && known.Synced;

    /// <summary>The entry's HOME form, built when what it is made from changed; null when its own bytes are it.</summary>
    public static HomeGameCopy? Get(BankEntry entry, byte[] original)
    {
        try
        {
            var tracking = IPlatformApplication.Current?.Services.GetService<HomeTrackerService>();
            var soul = HomeTracking.SoulOf(original, entry.Info.Format);
            var link = soul is null ? null : tracking?.Store.Links().FirstOrDefault(l => l.DocumentId == HomeLink.BankDocument && l.Soul == soul);
            var homeHash = link is null ? "" : tracking!.Store.Entries().FirstOrDefault(e => e.Tracker == link.Tracker)?.Hash ?? "";
            var history = PokemonHistorySetting.Active();
            var key = $"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))[..24]}|{link?.Tracker:X16}|{homeHash}|{history is not null}";

            if (Memory.TryGetValue(entry.Id, out var known) && known.Key == key) return known.Form;
            var path = Path.Combine(Folder, entry.Id.ToString("N") + ".json");
            if (Read(path) is { } kept && kept.Key == key)
            {
                var keptForm = kept.Data is null ? null : new HomeGameCopy(Convert.FromBase64String(kept.Data), kept.Format ?? "", entry.Info.Nickname);
                Memory[entry.Id] = (key, keptForm, link is not null);
                return keptForm;
            }

            var home = link is null ? null : tracking!.Entity(link.Tracker);
            var form = HomeForm.Build(original, entry.Info.Format, home, history, out _);
            Memory[entry.Id] = (key, form, link is not null);
            Directory.CreateDirectory(Folder);
            AtomicFile.WriteText(path, JsonSerializer.Serialize(new Kept(key, form?.Format, form is null ? null : Convert.ToBase64String(form.Data)), Json));
            return form;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException)
        {
            // No HOME form this time: the Bank shows and gives its own bytes, as before.
            AppLog.Warn("bank", $"{entry.Info.Nickname}'s HOME form could not be made: {error.Message}");
            return null;
        }
    }

    private static Kept? Read(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Kept>(File.ReadAllText(path), Json) : null; }
        catch (Exception error) when (error is IOException or JsonException) { return null; }
    }

    private sealed record Kept(string Key, string? Format, string? Data);
}
