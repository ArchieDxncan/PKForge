using PKForge.App.Services;
using PKForge.App.ViewModels;
using PKForge.Domain;

namespace PKForge.App.Views;

/// <summary>A Pokémon read off one side: its bytes, format and name.</summary>
internal sealed record PairedMon(byte[] Data, string? Format, string Nickname, int Species, int Level);

/// <summary>
/// One side of the HOME-style storage screen (<see cref="PairedBoxPage"/>): the Bank, the open
/// game, HOME (read only), or nothing yet. The page reads every side the same way: its boxes, their
/// names and slots, a Pokémon's bytes and summary. Writes stay in the page, through each side's
/// existing safe paths.
/// </summary>
internal abstract class PairedSide
{
    public abstract PairedSideKind Kind { get; }

    /// <summary>The side's name, under its logo ("Bank", the game's label, "HOME").</summary>
    public abstract string Title { get; }

    public abstract int BoxCount { get; }

    /// <summary>The box this side shows.</summary>
    public int Box { get; set; }

    public abstract string BoxName(int box);

    /// <summary>The 30 slots of a box (empty slots have no species).</summary>
    public abstract SlotSummary[] Slots(int box);

    /// <summary>The count at the panel's foot ("88 Pokémon", "412/960").</summary>
    public abstract string CountText { get; }

    public abstract PairedMon? Read(int box, int slot);

    public abstract Task<MonSummary?> SummaryAsync(int box, int slot);

    public virtual bool ReadOnly => false;

    /// <summary>Reads the side again after a write or an import.</summary>
    public virtual void Refresh() { }

    protected static SlotSummary[] Empty(int box) =>
        [.. Enumerable.Range(0, PairedStorage.SlotsPerBox).Select(i => new SlotSummary(box, i, null, null, false, true))];
}

/// <summary>The Bank, or HOME through <see cref="HomeBankView"/> (same shape, read only).</summary>
internal class BankSide(IBankService bank, IGameDataService data, ISaveEngine engine, IMonSummaryService summaries) : PairedSide
{
    private readonly BankFacts _facts = new(bank, data);

    public IBankService Bank => bank;

    public override PairedSideKind Kind => PairedSideKind.Bank;
    public override string Title => "Bank";
    public override int BoxCount => Math.Max(1, bank.BoxCount);
    public override string BoxName(int box) => BankBoxDecor.Names.Get(box) ?? $"Box {box + 1}";
    public override string CountText => $"{bank.Count} Pokémon";

    public BankEntry? Entry(int box, int slot) => bank.GetAll().FirstOrDefault(e => e.Box == box && e.Slot == slot);

    public override SlotSummary[] Slots(int box)
    {
        var slots = Empty(box);
        foreach (var entry in bank.GetAll().Where(e => e.Box == box && e.Slot is >= 0 and < PairedStorage.SlotsPerBox))
            slots[entry.Slot] = new SlotSummary(box, entry.Slot, entry.Info.Species, entry.Info.Nickname, entry.Info.Shiny, true,
                entry.Info.Form, HeldItem: _facts.HeldItem(entry), Traits: entry.Info.Traits ?? default);
        return slots;
    }

    public override PairedMon? Read(int box, int slot) =>
        Entry(box, slot) is { } entry
            ? new PairedMon(bank.GetData(entry.Id), entry.Info.Format, entry.Info.Nickname, entry.Info.Species, entry.Info.Level)
            : null;

    public override Task<MonSummary?> SummaryAsync(int box, int slot) =>
        Entry(box, slot) is { } entry ? SummaryLoaders.FromBank(bank, engine, summaries, entry, false) : Task.FromResult<MonSummary?>(null);
}

/// <summary>Pokémon HOME, read only: HOME's boxes as <see cref="HomeBankView"/> lays them out.</summary>
internal sealed class HomeSide(HomeBankView home, IGameDataService data, ISaveEngine engine, IMonSummaryService summaries)
    : BankSide(home, data, engine, summaries)
{
    public HomeBankView View => home;
    public override PairedSideKind Kind => PairedSideKind.Home;
    public override string Title => "HOME";
    public override string BoxName(int box) => $"Box {box + 1}";
    public override string CountText => $"{home.Count} in HOME";
    public override bool ReadOnly => true;
    public override void Refresh() => home.Reload();
}

/// <summary>The game open in the app, through its live session (the boxes, not the party).</summary>
internal sealed class GameSide(BoxBrowserViewModel game, ISaveSessionService sessions, IMonSummaryService summaries, string title) : PairedSide
{
    public BoxBrowserViewModel ViewModel => game;
    /// <summary>The open game's live session (null once it is closed).</summary>
    public ISaveEngineSession? Session => sessions.CurrentSession;
    public override PairedSideKind Kind => PairedSideKind.Game;
    public override string Title => title;
    public override int BoxCount => Math.Max(1, game.BoxCount);

    public override string BoxName(int box)
    {
        try { return sessions.CurrentSession?.GetBoxName(box) is { Length: > 0 } name ? name : $"Box {box + 1}"; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IndexOutOfRangeException) { return $"Box {box + 1}"; }
    }

    public override string CountText
    {
        get
        {
            var boxes = game.AllSlots.Where(s => s.Box >= 0).ToArray();
            return $"{boxes.Count(s => s.Species is not null)}/{boxes.Length}";
        }
    }

    public override SlotSummary[] Slots(int box)
    {
        var slots = Empty(box);
        foreach (var slot in game.AllSlots.Where(s => s.Box == box && s.Slot is >= 0 and < PairedStorage.SlotsPerBox))
            slots[slot.Slot] = slot;
        return slots;
    }

    public override PairedMon? Read(int box, int slot)
    {
        if (sessions.CurrentSession is not { } session) return null;
        var detail = session.ReadEntity(box, slot);
        if (detail.IsEmpty) return null;
        var export = session.ExportSlot(box, slot);
        return new PairedMon(export.Data, export.Format, detail.Nickname, detail.Species, detail.Level);
    }

    public override Task<MonSummary?> SummaryAsync(int box, int slot) =>
        sessions.CurrentSession is { } session
            ? SummaryLoaders.FromSlot(session, summaries, box, slot, false)
            : Task.FromResult<MonSummary?>(null);

    public override void Refresh() => game.RefreshAllSlots();
}

/// <summary>No game chosen yet: an empty well asking for one.</summary>
internal sealed class EmptySide : PairedSide
{
    public override PairedSideKind Kind => PairedSideKind.Empty;
    public override string Title => "Choose a game";
    public override int BoxCount => 1;
    public override string BoxName(int box) => "Choose a game";
    public override string CountText => "";
    public override SlotSummary[] Slots(int box) => Empty(box);
    public override PairedMon? Read(int box, int slot) => null;
    public override Task<MonSummary?> SummaryAsync(int box, int slot) => Task.FromResult<MonSummary?>(null);
    public override bool ReadOnly => true;
}
