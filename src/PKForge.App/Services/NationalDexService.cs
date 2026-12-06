using PKForge.App.ViewModels;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Cobblemon;
using PKForge.Engine.Home;
using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>
/// Feeds the National Pokédex (<see cref="NationalDexStore"/>). Three moments: a scan of the
/// shelf (each save's dex was read during the scan's own parse and sits in the scan cache, so
/// nothing is opened again; the Cobblemon saves on the Transporter list are read then too, each
/// only when its files changed), a save opened or written in PKForge (its dex is read once, while
/// the session is still the opener's), and the Bank and HOME (every Pokémon that ever sat in them).
/// Merges and writes run one after another on a background queue: never on the UI thread, and
/// the store writes only when something was added.
/// </summary>
public sealed class NationalDexService(NationalDexStore store, IBankService bank, HomeStore home, CobblemonSaveStore cobblemon)
{
    private readonly Lock _gate = new();
    private Task _tail = Task.CompletedTask;

    /// <summary>Each Cobblemon save's files as they were when last read (only the queue touches it).</summary>
    private readonly Dictionary<string, string> _cobblemonRead = [];

    /// <summary>Each Bank entry's and HOME Pokémon's OT, read from its bytes once (only the queue touches them).</summary>
    private readonly Dictionary<Guid, (BankEntryInfo Info, string? Trainer)> _bankTrainers = [];
    private readonly Dictionary<ulong, (string Hash, string? Trainer)> _homeTrainers = [];

    public NationalDexStore Store => store;

    /// <summary>Every save of the shelf, as the scan just described them.</summary>
    public void ObserveScan(IReadOnlyList<DetectedSave> saves)
    {
        var readings = saves.Where(save => save.Dex is not null)
            .Select(save => (Source(save), save.Dex!))
            .ToList();
        Enqueue("scan", () =>
        {
            var changed = store.MergeMany(readings, DateTimeOffset.UtcNow);
            changed |= MergeBank();
            changed |= MergeHome();
            changed |= MergeCobblemon();
            return changed;
        });
    }

    /// <summary>A save just opened or written: its dex is read here, on the opener's thread (cheap: flags
    /// and the slots already listed), and merged on the queue.</summary>
    public void ObserveOpen(PickedDocument document, ISaveEngineSession session)
    {
        var digest = SaveDexDigest.Read(session);
        var trainer = session.GetTrainer();
        var label = ShortLabel(KnownLabel(document.DocumentId) ?? CobblemonLabel(document.DocumentId)
            ?? session.GameNames.FirstOrDefault() ?? document.DisplayName);
        var source = SessionSource(document.DocumentId, label, session);
        Enqueue("open", () => store.Merge(source, digest, DateTimeOffset.UtcNow));
    }

    /// <summary>The Bank and HOME as they are now.</summary>
    public void ObserveStorage() => Enqueue("storage", () => MergeBank() | MergeHome());

    private static NationalDexSource SessionSource(string documentId, string label, ISaveEngineSession session)
    {
        var trainer = session.GetTrainer();
        return new(NationalDex.GameKey(session.Generation, trainer.Name, trainer.TID, documentId), label, session.Generation, trainer.Name);
    }

    /// <summary>Waits for the merges already asked for (the screen reads after them).</summary>
    public Task WhenIdle()
    {
        lock (_gate) return _tail.ContinueWith(_ => { }, TaskScheduler.Default);
    }

    public static NationalDexSource Source(DetectedSave save) => new(
        NationalDex.GameKey(save.Generation, save.TrainerName, save.TrainerId ?? 0, save.DocumentId),
        ShortLabel(save.GameLabel), save.Generation, save.TrainerName ?? "");

    /// <summary>"Platinum", as the shelf's cartridges say it (the label carries "Pokémon " before it).</summary>
    private static string ShortLabel(string label) =>
        label.StartsWith("Pokémon ", StringComparison.Ordinal) && label.Length > "Pokémon ".Length ? label["Pokémon ".Length..] : label;

    /// <summary>Every Pokémon PKForge has read from HOME, as one source like the Bank.</summary>
    private bool MergeHome()
    {
        var entries = home.Entries().Where(entry => entry.Species > 0).ToList();
        var owned = new List<(int, string)>();
        foreach (var entry in entries)
        {
            if (!_homeTrainers.TryGetValue(entry.Tracker, out var known) || known.Hash != entry.Hash)
            {
                var record = home.Record(entry.Tracker);
                _homeTrainers[entry.Tracker] = known = (entry.Hash, record is null ? null : HomeEntity.Read(record) is { } read ? NationalDexReader.TrainerKey(read.Pokemon) : null);
            }
            if (known.Trainer is { } trainer) owned.Add((entry.Species, trainer));
        }
        return entries.Count > 0 && store.Merge(new NationalDexSource(NationalDex.HomeId, "HOME", 0),
            SaveDexDigest.From([], [], entries.Select(entry => (entry.Species, entry.Form)), owned), DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Each Cobblemon save on the Transporter list (a world's players one by one), read when its files
    /// changed since the last read. One that cannot be read now is left for the next scan.
    /// </summary>
    private bool MergeCobblemon()
    {
        if (IPlatformApplication.Current?.Services.GetService<TransferService>() is not { } transfer) return false;
        var readings = new List<(NationalDexSource, SaveDexDigest)>();
        foreach (var entry in cobblemon.Openable())
        {
            var stamp = Stamp(entry);
            if (_cobblemonRead.TryGetValue(entry.DocumentId, out var last) && last == stamp) continue;
            var label = CobblemonWorld.DisplayName(entry);
            var save = new DetectedSave(entry.DocumentId, CobblemonSaveStore.SyncName(entry), label, EmulatorKind.LinkedFile, false, null);
            try
            {
                using var session = transfer.OpenGameAsync(save).GetAwaiter().GetResult();
                readings.Add((SessionSource(entry.DocumentId, label, session), SaveDexDigest.Read(session)));
                _cobblemonRead[entry.DocumentId] = stamp;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                AppLog.Warn("natdex", $"{label} could not be read for the National Pokédex: {error.Message}");
            }
        }
        return store.MergeMany(readings, DateTimeOffset.UtcNow);
    }

    /// <summary>When a Cobblemon save's files were last written, to tell whether it changed.</summary>
    private static string Stamp(CobblemonEntry entry) => string.Join('|',
        new[] { entry.PartyPath, entry.PcPath, entry.CopyPath }.Select(path =>
            path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) : "-"));

    /// <summary>A Cobblemon save's name on the Transporter list ("World · Steve").</summary>
    private string? CobblemonLabel(string documentId) =>
        CobblemonSaveStore.IsEntry(documentId) && cobblemon.Get(documentId) is { } entry ? CobblemonWorld.DisplayName(entry) : null;

    private bool MergeBank()
    {
        var entries = bank.GetAll().Where(entry => entry.Info.Species > 0).ToList();
        var owned = new List<(int, string)>();
        foreach (var entry in entries)
        {
            if (!_bankTrainers.TryGetValue(entry.Id, out var known) || known.Info != entry.Info)
                _bankTrainers[entry.Id] = known = (entry.Info, NationalDexReader.TrainerKey(bank.GetData(entry.Id), entry.Info.Format));
            if (known.Trainer is { } trainer) owned.Add((entry.Info.Species, trainer));
        }
        return entries.Count > 0 && store.Merge(new NationalDexSource(NationalDex.BankId, "Bank", 0),
            SaveDexDigest.From([], [], entries.Select(entry => (entry.Info.Species, entry.Info.Form)), owned), DateTimeOffset.UtcNow);
    }

    /// <summary>The shelf's name for a save, when the shelf knows it (resolved late: the picker is built after this service).</summary>
    internal static string? KnownLabel(string documentId)
    {
        var picker = IPlatformApplication.Current?.Services.GetService<SavePickerViewModel>();
        try { return picker?.Saves.FirstOrDefault(save => save.DocumentId == documentId)?.GameLabel; }
        catch (InvalidOperationException) { return null; } // the shelf changed under the lookup (a scan): the game's own name will do
    }

    private void Enqueue(string what, Func<bool> merge)
    {
        lock (_gate)
        {
            _tail = _tail.ContinueWith(_ =>
            {
                try
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    if (merge()) AppLog.Info("natdex", $"National Pokédex grew ({what}, {watch.ElapsedMilliseconds} ms)");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
                {
                    AppLog.Warn("natdex", $"National Pokédex merge ({what}) failed: {error.Message}");
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }
}
