namespace PKForge.Domain;

/// <summary>What one side of the HOME-style storage screen shows.</summary>
public enum PairedSideKind
{
    /// <summary>PKForge's Bank (always the left side).</summary>
    Bank,
    /// <summary>The open game, through its live session.</summary>
    Game,
    /// <summary>Pokémon HOME, read only.</summary>
    Home,
    /// <summary>The Transfer Bank, read only: HOME Pokémon changed in a game, as updated copies to send back.</summary>
    Transfer,
    /// <summary>Nothing chosen yet: the side asks for a game.</summary>
    Empty,
    /// <summary>The PokeLDN bank (pokeldn's Received folder): moved to and from the Bank as a bank is.</summary>
    Pokeldn,
}

/// <summary>HOME's three cursor modes, switched with ZL/ZR (the tabs in the top bar, left to right).</summary>
public enum PairedCursorMode
{
    /// <summary>A picks up and puts down straight away.</summary>
    Swap,
    /// <summary>A opens the Pokémon's menu (Move, Check Summary, Markings, Release…).</summary>
    Normal,
    /// <summary>A starts a rectangle; A again picks up everything in it.</summary>
    Range,
}

/// <summary>How a Pokémon gets from one side to the other (or within one).</summary>
public enum PairedRoute
{
    WithinBank,
    WithinGame,
    GameToBank,
    BankToGame,
    /// <summary>HOME to the Bank: a copy, HOME untouched.</summary>
    HomeToBank,
    /// <summary>The Transfer Bank to the Bank: a copy of the updated copy.</summary>
    TransferToBank,
    /// <summary>Within the PokeLDN bank: it moves to another slot.</summary>
    WithinPokeldn,
    /// <summary>The Bank to the PokeLDN bank: it moves, leaving the Bank.</summary>
    BankToPokeldn,
    /// <summary>The PokeLDN bank to the Bank: it moves, leaving the PokeLDN bank.</summary>
    PokeldnToBank,
    /// <summary>Not allowed: into HOME, or to an empty side.</summary>
    Refused,
}

/// <summary>Where the cursor is on the paired screen. <see cref="Slot"/> 0–29 is a box slot;
/// <see cref="Banner"/> is the box name banner; <see cref="SpacesButton"/> is the panel's Box Spaces button.</summary>
public readonly record struct PairedSpot(int Side, int Slot)
{
    public const int Left = 0, Right = 1;
    /// <summary>Off the grid: the box name, Box Spaces, and the banner's previous/next-box arrows.</summary>
    public const int Banner = -1, SpacesButton = -2, PrevArrow = -3, NextArrow = -4;

    public bool InGrid => Slot >= 0;
}

/// <summary>
/// The block of the 6×5 grid a box fills: all of it for a 30-slot box, 4 across and 5 down for a
/// Game Boy save's 20 and 5×5 for Let's Go's 25. Its cells are numbered from the grid's top left
/// (so the cursor's rules stay the grid's); the box is drawn as its own grid, centred. A cell
/// outside the block is no place at all.
/// </summary>
public readonly record struct BoxShape(int Columns, int Rows)
{
    public static readonly BoxShape Full = new(PairedStorage.Columns, PairedStorage.Rows);

    /// <summary>The shape a box of <paramref name="size"/> slots takes (the full grid when it fills it or does not fit a block).</summary>
    public static BoxShape For(int size) =>
        size <= 0 || size >= PairedStorage.SlotsPerBox ? Full
        : size % PairedStorage.Columns == 0 ? new(PairedStorage.Columns, size / PairedStorage.Columns)
        : size % PairedStorage.Rows == 0 ? new(size / PairedStorage.Rows, PairedStorage.Rows)
        : Full;

    public int Size => Columns * Rows;

    public bool IsFull => Columns == PairedStorage.Columns && Rows == PairedStorage.Rows;

    /// <summary>Whether a grid cell is one of the box's places.</summary>
    public bool Has(int cell) => cell >= 0 && cell % PairedStorage.Columns < Columns && cell / PairedStorage.Columns < Rows;

    /// <summary>The box slot a grid cell shows, or -1 off the box.</summary>
    public int SlotOf(int cell) => Has(cell) ? cell / PairedStorage.Columns * Columns + cell % PairedStorage.Columns : -1;

    /// <summary>The grid cell showing a box slot, or -1 past the box's end.</summary>
    public int CellOf(int slot) => slot >= 0 && slot < Size ? slot / Columns * PairedStorage.Columns + slot % Columns : -1;

    /// <summary>The nearest place to a cell: its row and column brought inside the box.</summary>
    public int Nearest(int cell) =>
        Math.Min(cell / PairedStorage.Columns, Rows - 1) * PairedStorage.Columns + Math.Min(cell % PairedStorage.Columns, Columns - 1);
}

/// <summary>
/// The HOME-style screen's rules without its pixels: one cursor over two 6×5 boxes that crosses
/// from one to the other at the edges, the mode tabs, the range rectangle, and which route a move takes.
/// </summary>
public static class PairedStorage
{
    public const int Columns = 6, Rows = 5, SlotsPerBox = Columns * Rows;

    /// <summary>The game's party is shown as a "box" of its own (box -1, as the game's box screen
    /// pages to it): its six Pokémon along the box's middle row, the other rows unused.</summary>
    public const int PartyBox = -1, PartyRow = 2, PartySize = 6;

    /// <summary>The grid slot showing party member <paramref name="index"/>.</summary>
    public static int PartyCell(int index) => PartyRow * Columns + index;

    /// <summary>The party member a grid slot shows, or -1 off the party's row.</summary>
    public static int PartyIndex(int cell) => cell / Columns == PartyRow ? cell % Columns : -1;

    /// <summary>
    /// One cursor step. In the grid, Left/Right past a panel's edge cross to the other panel on the
    /// same row (when it has one); Up from the top row goes to the banner, Down from the bottom row
    /// to the Box Spaces button; Down from the banner and Up from the button come back. A side
    /// showing the party (<paramref name="rightParty"/>: the right one) has the party's row only.
    /// </summary>
    public static PairedSpot Step(PairedSpot at, int dx, int dy, bool hasRight, bool rightParty = false, BoxShape? rightShape = null)
    {
        var landed = StepGrid(at, dx, dy, hasRight, rightParty);
        // A smaller box on the right (a Game Boy save's): the cursor stays on its places. Down off
        // its last row goes to the button under it, as from a full box's.
        if (!rightParty && rightShape is { IsFull: false } shape && landed is { Side: PairedSpot.Right, InGrid: true } && !shape.Has(landed.Slot))
        {
            if (dy > 0 && at is { Side: PairedSpot.Right, InGrid: true }) return at with { Slot = PairedSpot.SpacesButton };
            if (dx > 0 && at is { Side: PairedSpot.Right, InGrid: true }) return at;
            landed = landed with { Slot = shape.Nearest(landed.Slot) };
        }
        // Onto the party's side, the cursor always lands on its row.
        if (rightParty && landed is { Side: PairedSpot.Right, InGrid: true } && landed.Slot / Columns != PartyRow)
            landed = landed with { Slot = PartyCell(landed.Slot % Columns) };
        return landed;
    }

    private static PairedSpot StepGrid(PairedSpot at, int dx, int dy, bool hasRight, bool rightParty)
    {
        if (rightParty && at is { Side: PairedSpot.Right, InGrid: true })
        {
            // The party's one row: Up to the banner, Down to the button under the box.
            if (dy < 0) return at with { Slot = PairedSpot.Banner };
            if (dy > 0) return at with { Slot = PairedSpot.SpacesButton };
            var c = at.Slot % Columns + dx;
            if (c < 0) return new PairedSpot(PairedSpot.Left, PartyRow * Columns + Columns - 1);
            return at with { Slot = PartyCell(Math.Min(c, Columns - 1)) };
        }
        // The banner row: ‹ arrow, the box name, › arrow. Left/Right walk along it (and on to the
        // other side's arrows); Down drops into the box under where the cursor is.
        if (at.Slot == PairedSpot.Banner)
        {
            if (dy > 0) return at with { Slot = Columns / 2 - 1 };
            return dx < 0 ? at with { Slot = PairedSpot.PrevArrow } : dx > 0 ? at with { Slot = PairedSpot.NextArrow } : at;
        }
        if (at.Slot == PairedSpot.PrevArrow)
        {
            if (dy > 0) return at with { Slot = 0 };
            if (dx > 0) return at with { Slot = PairedSpot.Banner };
            return dx < 0 && at.Side == PairedSpot.Right ? new PairedSpot(PairedSpot.Left, PairedSpot.NextArrow) : at;
        }
        if (at.Slot == PairedSpot.NextArrow)
        {
            if (dy > 0) return at with { Slot = Columns - 1 };
            if (dx < 0) return at with { Slot = PairedSpot.Banner };
            return dx > 0 && at.Side == PairedSpot.Left && hasRight ? new PairedSpot(PairedSpot.Right, PairedSpot.PrevArrow) : at;
        }
        if (at.Slot == PairedSpot.SpacesButton)
            return dy < 0 ? at with { Slot = SlotsPerBox - Columns + Columns / 2 - 1 } : at; // it sits under the middle of the box
        var col = at.Slot % Columns;
        var row = at.Slot / Columns;
        if (dy < 0 && row == 0) return at with { Slot = PairedSpot.Banner };
        if (dy > 0 && row == Rows - 1) return at with { Slot = PairedSpot.SpacesButton };
        row = Math.Clamp(row + dy, 0, Rows - 1);
        col += dx;
        if (col < 0)
            return at.Side == PairedSpot.Right ? new PairedSpot(PairedSpot.Left, row * Columns + Columns - 1) : at with { Slot = row * Columns };
        if (col >= Columns)
            return at.Side == PairedSpot.Left && hasRight ? new PairedSpot(PairedSpot.Right, row * Columns) : at with { Slot = row * Columns + Columns - 1 };
        return at with { Slot = row * Columns + col };
    }

    /// <summary>The next tab left (ZL, -1) or right (ZR, +1), wrapping round: left of Swap is Range, right of Range is Swap.</summary>
    public static PairedCursorMode Next(PairedCursorMode mode, int delta)
    {
        const int count = (int)PairedCursorMode.Range + 1;
        return (PairedCursorMode)((((int)mode + Math.Sign(delta)) % count + count) % count);
    }

    /// <summary>
    /// Where a lifted group lands when it keeps its arrangement: each slot moved by the step from
    /// <paramref name="anchor"/> (the slot the cursor was on when it was lifted) to
    /// <paramref name="cursor"/>. Null when any of them would fall off the box.
    /// </summary>
    public static IReadOnlyList<int>? Shifted(IReadOnlyList<int> slots, int anchor, int cursor)
    {
        var (dc, dr) = (cursor % Columns - anchor % Columns, cursor / Columns - anchor / Columns);
        var landed = new List<int>(slots.Count);
        foreach (var slot in slots)
        {
            var (col, row) = (slot % Columns + dc, slot / Columns + dr);
            if (col is < 0 or >= Columns || row is < 0 or >= Rows) return null;
            landed.Add(row * Columns + col);
        }
        return landed;
    }

    /// <summary>
    /// The order to move a group one Pokémon at a time within its own box so that none lands on
    /// one still to move: the group shifts as one, so the far end goes first.
    /// </summary>
    public static IReadOnlyList<int> MoveOrder(IReadOnlyList<int> from, IReadOnlyList<int> to)
    {
        var order = Enumerable.Range(0, from.Count);
        var step = from.Count == 0 ? 0 : to[0] - from[0];
        return [.. step > 0 ? order.OrderByDescending(i => from[i]) : order.OrderBy(i => from[i])];
    }

    /// <summary>Every slot in the rectangle between two slots of one box, in slot order.</summary>
    public static IReadOnlyList<int> Rectangle(int from, int to)
    {
        var (c1, r1, c2, r2) = (from % Columns, from / Columns, to % Columns, to / Columns);
        var slots = new List<int>();
        for (var row = Math.Min(r1, r2); row <= Math.Max(r1, r2); row++)
            for (var col = Math.Min(c1, c2); col <= Math.Max(c1, c2); col++)
                slots.Add(row * Columns + col);
        return slots;
    }

    /// <summary>The route a Pokémon takes from one kind of side to another.</summary>
    public static PairedRoute Route(PairedSideKind from, PairedSideKind to) => (from, to) switch
    {
        (PairedSideKind.Bank, PairedSideKind.Bank) => PairedRoute.WithinBank,
        (PairedSideKind.Game, PairedSideKind.Game) => PairedRoute.WithinGame,
        (PairedSideKind.Game, PairedSideKind.Bank) => PairedRoute.GameToBank,
        (PairedSideKind.Bank, PairedSideKind.Game) => PairedRoute.BankToGame,
        (PairedSideKind.Home, PairedSideKind.Bank) => PairedRoute.HomeToBank,
        (PairedSideKind.Transfer, PairedSideKind.Bank) => PairedRoute.TransferToBank,
        (PairedSideKind.Pokeldn, PairedSideKind.Pokeldn) => PairedRoute.WithinPokeldn,
        (PairedSideKind.Bank, PairedSideKind.Pokeldn) => PairedRoute.BankToPokeldn,
        (PairedSideKind.Pokeldn, PairedSideKind.Bank) => PairedRoute.PokeldnToBank,
        _ => PairedRoute.Refused,
    };

    /// <summary>Why a route is refused, in the screen's words; null when it is allowed.</summary>
    public static string? Refusal(PairedSideKind from, PairedSideKind to) => (from, to) switch
    {
        (_, PairedSideKind.Home) => "HOME is read only: nothing can be put into it from here.",
        (_, PairedSideKind.Transfer) => "These boxes are read only: they fill themselves from HOME's last check.",
        (_, PairedSideKind.Empty) or (PairedSideKind.Empty, _) => "Choose a game for that side first.",
        (_, PairedSideKind.Pokeldn) when from != PairedSideKind.Bank && from != PairedSideKind.Pokeldn => "Only the Bank's Pokémon go into the PokeLDN bank.",
        _ => Route(from, to) == PairedRoute.Refused ? "That cannot be moved there." : null,
    };
}
