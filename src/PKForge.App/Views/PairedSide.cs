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

    /// <summary>The Pokémon's summary; with <paramref name="legality"/>, its legality checked too (slower).</summary>
    public abstract Task<MonSummary?> SummaryAsync(int box, int slot, bool legality = false);

    /// <summary>The summary's game switch for a box of this side (null: it has none).</summary>
    public virtual SummaryGameViews? Games(int box) => null;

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

    public override Task<MonSummary?> SummaryAsync(int box, int slot, bool legality = false) =>
        Entry(box, slot) is { } entry ? SummaryLoaders.FromBank(bank, engine, summaries, entry, legality) : Task.FromResult<MonSummary?>(null);

    public override SummaryGameViews? Games(int box) => SummaryLoaders.GamesOfBank(bank, engine, summaries, slot => Entry(box, slot));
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

/// <summary>Read-only boxes beside the Bank: the Transfer Bank (<see cref="TransferBankView"/>) or Not in HOME (<see cref="NotInHomeView"/>), one game's per box.</summary>
internal sealed class TransferSide(IBankService source, IGameDataService data, ISaveEngine engine, IMonSummaryService summaries)
    : BankSide(source, data, engine, summaries)
{
    /// <summary>What the boxes hold: the Transfer Bank's updated copies, or the Pokémon not in HOME.</summary>
    public IBankService Source => Bank;
    public TransferBankView? Updates => Bank as TransferBankView;
    public NotInHomeView? Missing => Bank as NotInHomeView;
    /// <summary>The PokeLDN bank: pokeldn's Received folder.</summary>
    public PokeldnBankView? Received => Bank as PokeldnBankView;
    public override PairedSideKind Kind => Bank is PokeldnBankView ? PairedSideKind.Pokeldn : PairedSideKind.Transfer;
    public override string Title => Bank switch
    {
        NotInHomeView => "Not in HOME",
        PokeldnBankView => "PokeLDN Bank",
        _ => "Transfer Bank",
    };
    public override string BoxName(int box) => Bank switch
    {
        TransferBankView updates => updates.BoxName(box),
        NotInHomeView missing => missing.BoxName(box),
        PokeldnBankView received => received.BoxName(box),
        _ => $"Box {box + 1}",
    };
    public override string CountText => Bank switch
    {
        NotInHomeView => $"{Bank.Count} not in HOME",
        PokeldnBankView => $"{Bank.Count} received",
        _ => $"{Bank.Count} to send to HOME",
    };
    public override bool ReadOnly => true;
}

/// <summary>
/// The game open in the app, through its live session: its boxes, and its party as box -1
/// (<see cref="PairedStorage.PartyBox"/>), laid along the grid's middle row. Every method here
/// takes grid slots; <see cref="Engine"/> turns one into the save's own box and slot.
/// </summary>
internal sealed class GameSide(BoxBrowserViewModel game, ISaveSessionService sessions, IMonSummaryService summaries, string title) : PairedSide
{
    public BoxBrowserViewModel ViewModel => game;
    /// <summary>The open game's live session (null once it is closed).</summary>
    public ISaveEngineSession? Session => sessions.CurrentSession;
    public override PairedSideKind Kind => PairedSideKind.Game;
    public override string Title => title;
    public override int BoxCount => Math.Max(1, game.BoxCount);

    /// <summary>The save's box and slot for a grid cell (the party's row maps to party 1-6; a smaller
    /// box's block to its slots). The slot is -1 for a cell that is no place.</summary>
    public (int Box, int Slot) Engine(int box, int cell) =>
        box == PairedStorage.PartyBox ? (box, PairedStorage.PartyIndex(cell)) : (box, Shape.SlotOf(cell));

    /// <summary>The block of the grid this save's boxes fill: 4 across and 5 down for a Game Boy
    /// save's 20 slots, 5×5 for Let's Go's 25, the whole grid for the rest.</summary>
    public BoxShape Shape => BoxShape.For(game.AllSlots.Count(s => s.Box == 0));

    /// <summary>Whether a cell of a box is a place in it (the party: its row; a smaller box: its block).</summary>
    public bool Has(int box, int cell) => box == PairedStorage.PartyBox ? PairedStorage.PartyIndex(cell) >= 0 : Shape.Has(cell);

    /// <summary>True when the save has a party (box-only saves do not).</summary>
    public bool HasParty => game.AllSlots.Any(s => s.Box == PairedStorage.PartyBox);

    /// <summary>How many Pokémon the party holds.</summary>
    public int PartyCount => game.AllSlots.Count(s => s.Box == PairedStorage.PartyBox && s.Species is not null);

    public override string BoxName(int box)
    {
        if (box == PairedStorage.PartyBox) return "Party";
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
        if (box == PairedStorage.PartyBox)
        {
            foreach (var slot in game.AllSlots.Where(s => s.Box == box && s.Slot is >= 0 and < PairedStorage.PartySize))
                slots[PairedStorage.PartyCell(slot.Slot)] = slot;
            return slots;
        }
        var shape = Shape;
        foreach (var slot in game.AllSlots.Where(s => s.Box == box))
            if (shape.CellOf(slot.Slot) is >= 0 and var cell)
                slots[cell] = slot;
        return slots;
    }

    public override PairedMon? Read(int box, int slot)
    {
        if (sessions.CurrentSession is not { } session) return null;
        (box, slot) = Engine(box, slot);
        if (slot < 0) return null;
        var detail = session.ReadEntity(box, slot);
        if (detail.IsEmpty) return null;
        var export = session.ExportSlot(box, slot);
        return new PairedMon(export.Data, export.Format, detail.Nickname, detail.Species, detail.Level);
    }

    public override Task<MonSummary?> SummaryAsync(int box, int slot, bool legality = false)
    {
        (box, slot) = Engine(box, slot);
        return sessions.CurrentSession is { } session && slot >= 0
            ? SummaryLoaders.FromSlot(session, summaries, box, slot, legality)
            : Task.FromResult<MonSummary?>(null);
    }

    public override SummaryGameViews? Games(int box) =>
        sessions.CurrentSession is { } session && IPlatformApplication.Current?.Services.GetService<ISaveEngine>() is { } engine
            ? SummaryLoaders.GamesOfSlots(session, engine, summaries, cell => Engine(box, cell) is var (b, s) && s >= 0 ? (b, s) : null)
            : null;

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
    public override Task<MonSummary?> SummaryAsync(int box, int slot, bool legality = false) => Task.FromResult<MonSummary?>(null);
    public override bool ReadOnly => true;
}
