using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.App.ViewModels;
using PKForge.Chrome;
using PKForge.Domain;
using PKForge.Engine;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace PKForge.App.Views;

/// <summary>
/// The storage screen in Pokémon HOME's layout: the Bank on the left, the open game (or HOME, read
/// only) on the right, one cursor that crosses between them, and HOME's controls:
/// <list type="bullet">
/// <item>ZL/ZR (the triggers) pick the cursor mode on the top tabs: Swap (A picks up at once),
/// Normal (A opens the Pokémon's menu), Range (A starts a rectangle, A again lifts it).</item>
/// <item>L/R (the bumpers) page the box on the cursor's side; Left/Right past a panel's edge cross over.</item>
/// <item>Y swaps: an empty hand picks up, a full one trades places with the slot under the cursor.</item>
/// <item>B puts back what is in hand, then leaves; − shows the controls; + is the quit menu.</item>
/// </list>
/// Every move goes through the paths the classic screens use: a Bank index write, a save write
/// with a restore point first, a deposit that the Bank holds before the save lets go. The classic
/// screens stay whole: + opens the game's tools (its box screen) and the Bank's organizer.
/// </summary>
public sealed class PairedBoxPage : ContentPage, IPadPagingHandler
{
    private const float DesignWidth = 1872f;
    private static readonly string[] StatNames = ["HP", "Atk", "Def", "SpA", "SpD", "Spe"];

    private readonly IServiceProvider _services;
    private readonly ISpriteService _sprites;
    private readonly BankSide _bank;
    private PairedSide _right;
    private readonly SKCanvasView _canvas;
    private readonly FrameInvalidator _frame;
    private readonly Grid _hostGrid;
    private readonly StatusToast _toast = new();
    private readonly CarryHand[] _hands = [new(), new()];
    private readonly WellLayer[] _wells = [new(), new()];

    private PairedCursorMode _mode = PairedCursorMode.Swap;
    private PairedSpot _cursor = new(PairedSpot.Right, 0);
    private (int Side, int Box, int Slot)? _rangeAnchor;
    private Held? _held;
    private readonly bool[] _spaces = [false, false];
    private readonly int[] _spacesPage = [0, 0];
    private bool _busy;
    private MonSummary? _info;
    private int _infoVersion;
    private readonly Dictionary<Guid, bool> _cannotGo = [];

    // Painted regions, in canvas pixels, for touch.
    private readonly SKRect[] _wellRects = new SKRect[2];
    private readonly SKRect[] _headerRects = new SKRect[2];
    private readonly SKRect[] _spacesButtons = new SKRect[2];
    private readonly SKRect[] _modeTabs = new SKRect[3];
    private float _unit = 1;

    /// <summary>What is in the hand: the slots it was lifted from, on one side and box.</summary>
    private sealed record Held(int Side, int Box, IReadOnlyList<int> Slots, IReadOnlyList<SlotSummary> Pokemon);

    public static PairedBoxPage ForGame(IServiceProvider services)
    {
        var game = services.GetRequiredService<BoxBrowserViewModel>();
        var title = string.IsNullOrEmpty(game.ConnectedName) ? "Game" : game.ConnectedName;
        LastGame = services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId;
        return new PairedBoxPage(services, new GameSide(game, services.GetRequiredService<ISaveSessionService>(),
            services.GetRequiredService<IMonSummaryService>(), title));
    }

    /// <summary>The Bank card: the right side on the game open in the app, else HOME once read, else a game to choose.</summary>
    public static PairedBoxPage ForBank(IServiceProvider services)
    {
        var sessions = services.GetRequiredService<ISaveSessionService>();
        if (sessions.Current is not null && sessions.CurrentSession is not null) return ForGame(services);
        var home = services.GetRequiredService<HomeTrackerService>();
        if (home.Store.Entries().Count > 0) return ForHome(services);
        return new PairedBoxPage(services, new EmptySide());
    }

    public static PairedBoxPage ForHome(IServiceProvider services) =>
        new(services, new HomeSide(new HomeBankView(services.GetRequiredService<HomeTrackerService>(), services.GetRequiredService<ISaveEngine>()),
            services.GetRequiredService<IGameDataService>(), services.GetRequiredService<ISaveEngine>(), services.GetRequiredService<IMonSummaryService>()));

    /// <summary>The document of the game last opened here.</summary>
    internal static string? LastGame { get; private set; }

    private PairedBoxPage(IServiceProvider services, PairedSide right)
    {
        _services = services;
        _sprites = services.GetRequiredService<ISpriteService>();
        _bank = new BankSide(services.GetRequiredService<IBankService>(), services.GetRequiredService<IGameDataService>(),
            services.GetRequiredService<ISaveEngine>(), services.GetRequiredService<IMonSummaryService>());
        _right = right;
        if (right.Kind == PairedSideKind.Empty) _cursor = new PairedSpot(PairedSpot.Left, 0);
        if (right is GameSide game) right.Box = Math.Clamp(game.ViewModel.BoxIndex, 0, right.BoxCount - 1);
        Title = "Pokémon";
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = UiTokens.Housing;

        _canvas = new SKCanvasView { EnableTouchEvents = true };
        _frame = new FrameInvalidator(_canvas);
        _canvas.PaintSurface += PaintGuard.Wrap("PairedBoxPage.Paint", Paint);
        _canvas.Touch += Touch;

        var footer = DsChrome.Footer(
            (Trigger("ZL"), "Mode", () => OnPadButton(PadButton.ZL)),
            ("A", "Select", () => OnPadButton(PadButton.A)),
            ("Y", "Swap", () => OnPadButton(PadButton.Y)),
            ("B", "Back", () => OnPadButton(PadButton.B)),
            (Bumpers, "Box", () => OnPadButton(PadButton.R)),
            (PlatformFeatures.IsDesktop ? "View" : "-", "Help", () => OnPadButton(PadButton.Select)),
            (PlatformFeatures.IsDesktop ? "Menu" : "+", "Quit", () => OnPadButton(PadButton.Start)));

        var root = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Children = { DsChrome.TitleBar("Pokémon"), new Grid { Children = { DsChrome.GridBackground(), _canvas } }, footer },
        };
        Grid.SetRow((View)root.Children[1], 1);
        Grid.SetRow(footer, 2);
        _hostGrid = new Grid { Children = { root } };
        _hostGrid.Add(_toast);
        Content = _hostGrid;
        LoadInfo();
    }

    // The buttons by the names printed on the pad in use: an Xbox-style pad (the ROG Ally's, any
    // Windows handheld's) says LT/RT, LB/RB; a Nintendo-style handheld says ZL/ZR, L/R.
    private static string Trigger(string nintendo) => PlatformFeatures.IsDesktop ? (nintendo == "ZL" ? "LT/RT" : "RT") : "ZL/ZR";
    private static string Bumpers => PlatformFeatures.IsDesktop ? "LB/RB" : "LR";

    private PairedSide Side(int index) => index == PairedSpot.Left ? _bank : _right;

    private bool HasRight => _right.Kind != PairedSideKind.Empty;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        MusicMenu.Enter(MusicPlace.Bank);
        _services.GetService<GamepadRouter>()?.Push(this);
        if (_right is GameSide game) game.ViewModel.PropertyChanged += OnGameChanged;
        _right.Refresh();
        _cannotGo.Clear();
        ClampBoxes();
        Repaint();
        LoadInfo();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        MusicMenu.Leave(MusicPlace.Bank);
        _services.GetService<GamepadRouter>()?.Remove(this);
        if (_right is GameSide game) game.ViewModel.PropertyChanged -= OnGameChanged;
    }

    private void OnGameChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoxBrowserViewModel.VisibleSlots) or nameof(BoxBrowserViewModel.Save)) Repaint();
    }

    private void ClampBoxes()
    {
        _bank.Box = Math.Clamp(_bank.Box, 0, _bank.BoxCount - 1);
        _right.Box = Math.Clamp(_right.Box, 0, _right.BoxCount - 1);
    }

    private void Repaint() => _canvas.InvalidateSurface();

    // ── The pad ──────────────────────────────────────────────────────────────

    public bool OnPadButton(PadButton button)
    {
        if (_busy) return true;
        if (_spaces[_cursor.Side]) return OnSpacesButton(button);
        switch (button)
        {
            case PadButton.Up: MoveCursor(0, -1); return true;
            case PadButton.Down: MoveCursor(0, 1); return true;
            case PadButton.Left:
                if (_cursor.Slot == PairedSpot.Banner) ChangeBox(_cursor.Side, -1); else MoveCursor(-1, 0);
                return true;
            case PadButton.Right:
                if (_cursor.Slot == PairedSpot.Banner) ChangeBox(_cursor.Side, 1); else MoveCursor(1, 0);
                return true;
            // The bumpers page boxes; the triggers pick the cursor mode (never the other way round).
            case PadButton.L: ChangeBox(_cursor.Side, -1); return true;
            case PadButton.R: ChangeBox(_cursor.Side, 1); return true;
            case PadButton.ZL: SetMode(PairedStorage.Next(_mode, -1)); return true;
            case PadButton.ZR: SetMode(PairedStorage.Next(_mode, 1)); return true;
            case PadButton.A: _ = ConfirmAsync(); return true;
            case PadButton.Y: _ = SwapAsync(); return true;
            case PadButton.B:
                if (_held is not null) { PutBack(); return true; }
                if (_rangeAnchor is not null) { _rangeAnchor = null; Repaint(); return true; }
                _ = Navigation.PopAsync();
                return true;
            case PadButton.Select: _ = HelpAsync(); return true;
            case PadButton.Start: _ = QuitMenuAsync(); return true;
            case PadButton.X: return true; // HOME's List View: left out on purpose
            default: return false;
        }
    }

    private void MoveCursor(int dx, int dy)
    {
        _cursor = PairedStorage.Step(_cursor, dx, dy, HasRight);
        Repaint();
        LoadInfo();
    }

    private void SetMode(PairedCursorMode mode)
    {
        if (mode == _mode) return;
        _mode = mode;
        _rangeAnchor = null;
        _toast.Show(mode switch
        {
            PairedCursorMode.Swap => "Swap mode: A picks up and puts down.",
            PairedCursorMode.Normal => "Normal mode: A opens the Pokémon's menu.",
            _ => "Range mode: A starts a rectangle, A again picks it up.",
        });
        Repaint();
    }

    private void ChangeBox(int side, int delta)
    {
        var s = Side(side);
        if (s.BoxCount <= 1) return;
        s.Box = (s.Box + delta + s.BoxCount) % s.BoxCount;
        if (_rangeAnchor is { } anchor && anchor.Side == side) _rangeAnchor = null;
        _hands[side].Reset();
        Repaint();
        LoadInfo();
    }

    // ── Picking up, putting down ─────────────────────────────────────────────

    private async Task ConfirmAsync()
    {
        if (_cursor.Slot == PairedSpot.Banner || _cursor.Slot == PairedSpot.SpacesButton)
        {
            OpenSpaces(_cursor.Side);
            return;
        }
        if (_held is not null)
        {
            await DropAsync(swap: true);
            return;
        }
        var side = Side(_cursor.Side);
        switch (_mode)
        {
            case PairedCursorMode.Swap:
                PickUp([_cursor.Slot]);
                return;
            case PairedCursorMode.Normal:
                if (side.Slots(side.Box)[_cursor.Slot].Species is not null) await MenuAsync();
                return;
            case PairedCursorMode.Range:
                if (_rangeAnchor is not { } anchor || anchor.Side != _cursor.Side || anchor.Box != side.Box)
                {
                    _rangeAnchor = (_cursor.Side, side.Box, _cursor.Slot);
                    _toast.Show("Move to the far corner, then A.");
                    Repaint();
                    return;
                }
                var slots = PairedStorage.Rectangle(anchor.Slot, _cursor.Slot);
                _rangeAnchor = null;
                PickUp(slots);
                return;
        }
    }

    /// <summary>Lifts the Pokémon in <paramref name="slots"/> of the cursor's box (empty ones are skipped).</summary>
    private void PickUp(IReadOnlyList<int> slots)
    {
        var side = Side(_cursor.Side);
        var box = side.Slots(side.Box);
        var full = slots.Where(s => box[s].Species is not null).ToArray();
        if (full.Length == 0) { Repaint(); return; }
        _held = new Held(_cursor.Side, side.Box, full, [.. full.Select(s => box[s])]);
        Repaint();
    }

    private void PutBack()
    {
        _held = null;
        _hands[0].Reset();
        _hands[1].Reset();
        Repaint();
    }

    /// <summary>Y: an empty hand picks up; a full one trades places with the slot under the cursor.</summary>
    private async Task SwapAsync()
    {
        if (!_cursor.InGrid) return;
        if (_held is null) { PickUp([_cursor.Slot]); return; }
        await DropAsync(swap: true);
    }

    /// <summary>Puts what is in hand down at the cursor, by the route the two sides call for.</summary>
    private async Task DropAsync(bool swap)
    {
        if (_held is not { } held || !_cursor.InGrid) return;
        var from = Side(held.Side);
        var to = Side(_cursor.Side);
        if (PairedStorage.Refusal(from.Kind, to.Kind) is { } refusal)
        {
            _toast.Show(refusal);
            return;
        }
        if (held.Side == _cursor.Side && held.Box == to.Box && held.Slots.Count == 1 && held.Slots[0] == _cursor.Slot)
        {
            PutBack(); // put down where it was lifted
            return;
        }
        _busy = true;
        try
        {
            var message = held.Slots.Count == 1
                ? await MoveOneAsync(held, from, to, to.Box, _cursor.Slot, swap)
                : await MoveGroupAsync(held, from, to, to.Box, _cursor.Slot);
            if (message is not null) _toast.Show(message);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            AppLog.Error("paired", "A move failed", error);
            _toast.Show(ErrorText.Plain(error));
        }
        finally
        {
            _busy = false;
            _held = null;
            _hands[0].Reset();
            _hands[1].Reset();
            _cannotGo.Clear();
            _right.Refresh();
            ClampBoxes();
            Repaint();
            LoadInfo();
        }
    }

    private BoxBrowserViewModel Game => ((GameSide)_right).ViewModel;

    /// <summary>One Pokémon to one slot (an occupied slot trades places). Returns what to tell the player.</summary>
    private async Task<string?> MoveOneAsync(Held held, PairedSide from, PairedSide to, int toBox, int toSlot, bool swap)
    {
        var fromSlot = held.Slots[0];
        var target = to.Read(toBox, toSlot);
        switch (PairedStorage.Route(from.Kind, to.Kind))
        {
            case PairedRoute.WithinBank:
            {
                var moving = _bank.Entry(held.Box, fromSlot)!;
                if (_bank.Entry(toBox, toSlot) is { } there)
                    _bank.Bank.Place([(moving.Id, toBox, toSlot), (there.Id, held.Box, fromSlot)]);
                else _bank.Bank.Move(moving.Id, toBox, toSlot);
                return null;
            }
            case PairedRoute.WithinGame:
            {
                var ok = await Game.RunMutationAsync(session =>
                {
                    session.MoveSlot(held.Box, fromSlot, toBox, toSlot);
                    return new GenerationOutcome(true, target is null ? "Moved." : "Swapped.");
                }, toSlot, changeDescription: $"Move {held.Pokemon[0].Nickname}: {BoxBrowserViewModel.SlotLabel(held.Box, fromSlot)} -> {BoxBrowserViewModel.SlotLabel(toBox, toSlot)}",
                    action: SaveAction.Move);
                return ok ? null : Game.Status;
            }
            case PairedRoute.GameToBank:
                return target is null
                    ? await DepositAsync([(held.Box, fromSlot)], [(toBox, toSlot)])
                    : swap ? await SwapAcrossAsync(_bank.Entry(toBox, toSlot)!, held.Box, fromSlot) : "That slot is taken.";
            case PairedRoute.BankToGame:
            {
                var entry = _bank.Entry(held.Box, fromSlot)!;
                return target is null
                    ? await SendToGameAsync([entry], [(toBox, toSlot)])
                    : swap ? await SwapAcrossAsync(entry, toBox, toSlot) : "That slot is taken.";
            }
            case PairedRoute.HomeToBank:
            {
                if (target is not null) return "Put HOME's copy in an empty Bank slot.";
                if (_right is not HomeSide home || home.View.TrackerOf(home.Entry(held.Box, fromSlot)!.Id) is not { } tracker) return null;
                var tracking = _services.GetRequiredService<HomeTrackerService>();
                if (tracking.Store.Entries().FirstOrDefault(e => e.Tracker == tracker) is not { } info) return null;
                if (tracking.CopyToBank(info) is not { } added) return "This HOME Pokémon could not be copied.";
                if (added.Box != toBox || added.Slot != toSlot) _bank.Bank.Move(added.Id, toBox, toSlot);
                return $"{info.Nickname} copied from HOME (HOME keeps its own).";
            }
            default:
                return PairedStorage.Refusal(from.Kind, to.Kind);
        }
    }

    /// <summary>A group goes into the free slots from the cursor on, in that box; all of it or none.</summary>
    private async Task<string?> MoveGroupAsync(Held held, PairedSide from, PairedSide to, int toBox, int toSlot)
    {
        var slots = to.Slots(toBox);
        var lifted = held.Side == _cursor.Side && held.Box == toBox ? held.Slots.ToHashSet() : [];
        var free = Enumerable.Range(toSlot, PairedStorage.SlotsPerBox - toSlot)
            .Where(s => slots[s].Species is null || lifted.Contains(s)).Where(s => !lifted.Contains(s)).Take(held.Slots.Count).ToList();
        if (free.Count < held.Slots.Count)
            return $"Not enough empty slots from here in this box ({free.Count} of {held.Slots.Count}).";
        var targets = free.Select(s => (toBox, s)).ToList();
        switch (PairedStorage.Route(from.Kind, to.Kind))
        {
            case PairedRoute.WithinBank:
                _bank.Bank.Place([.. held.Slots.Select((s, i) => (_bank.Entry(held.Box, s)!.Id, toBox, free[i]))]);
                return $"Moved {held.Slots.Count} Pokémon.";
            case PairedRoute.WithinGame:
            {
                var ok = await Game.RunMutationAsync(session =>
                {
                    for (var i = 0; i < held.Slots.Count; i++) session.MoveSlot(held.Box, held.Slots[i], toBox, free[i]);
                    return new GenerationOutcome(true, $"Moved {held.Slots.Count} Pokémon.");
                }, free[0], changeDescription: $"Move {held.Slots.Count} Pokémon to {BoxBrowserViewModel.SlotLabel(toBox, free[0])}", action: SaveAction.Move);
                return ok ? null : Game.Status;
            }
            case PairedRoute.GameToBank:
                return await DepositAsync([.. held.Slots.Select(s => (held.Box, s))], targets);
            case PairedRoute.BankToGame:
                return await SendToGameAsync([.. held.Slots.Select(s => _bank.Entry(held.Box, s)!)], targets);
            case PairedRoute.HomeToBank:
            {
                var copied = 0;
                for (var i = 0; i < held.Slots.Count; i++)
                {
                    _held = held with { Slots = [held.Slots[i]], Pokemon = [held.Pokemon[i]] };
                    if (await MoveOneAsync(_held, from, to, toBox, free[i], swap: false) is { } said && !said.Contains("copied", StringComparison.Ordinal)) return said;
                    copied++;
                }
                return $"{copied} Pokémon copied from HOME (HOME keeps its own).";
            }
            default:
                return PairedStorage.Refusal(from.Kind, to.Kind);
        }
    }

    /// <summary>Game → Bank: the Bank holds the copies first, then the save lets them go in one write.</summary>
    private async Task<string?> DepositAsync(IReadOnlyList<(int Box, int Slot)> source, IReadOnlyList<(int Box, int Slot)> targets)
    {
        var engine = _services.GetRequiredService<ISaveEngine>();
        var deposits = new List<BankDeposit>();
        for (var i = 0; i < source.Count; i++)
        {
            if (_right.Read(source[i].Box, source[i].Slot) is not { } mon) return "A Pokémon could not be read. Nothing was moved.";
            if (engine.TryDescribeEntity(mon.Data, _right.Title, mon.Format) is not { } info)
                return $"{mon.Nickname} could not be read for the Bank. Nothing was moved.";
            deposits.Add(new BankDeposit(mon.Data, info, targets[i].Box, targets[i].Slot));
        }
        // The save lets go in one write, as a move (Hardcore mode allows moves, not releases).
        var outcome = await BankTransfers.DepositAsync(_bank.Bank, deposits,
            async () => await Game.RunMutationAsync(session =>
            {
                SlotReleases.ReleaseAll(session, source);
                return new GenerationOutcome(true, source.Count == 1 ? "Deposited in the Bank." : $"{source.Count} Pokémon deposited in the Bank.");
            }, source[0].Slot, changeDescription: $"{_right.Title} → Bank: {source.Count} Pokémon", action: SaveAction.Move) ? null : Game.Status);
        return outcome.Success ? (source.Count == 1 ? null : outcome.Message) : outcome.Message;
    }

    /// <summary>Bank → game: converted into the game's format (a downgrade asks first), one save write, then the Bank lets them go.</summary>
    private async Task<string?> SendToGameAsync(IReadOnlyList<BankEntry> entries, IReadOnlyList<(int Box, int Slot)> targets)
    {
        var transfer = _services.GetRequiredService<TransferService>();
        // HOME's moves need no confirmation; a conversion that loses something does.
        for (var i = 0; i < entries.Count; i++)
        {
            var data = _bank.Bank.GetData(entries[i].Id);
            var preview = transfer.PreviewIntoConnected(data, entries[i].Info.Nickname, targets[i].Box, targets[i].Slot, entries[i].Info.Format);
            if (!preview.Success) return preview.Message;
            if (preview.Preview is { } p && (p.Backwards || p.Warnings.Count > 0)
                && !await TransferPreviewPrompt.ConfirmAsync(_hostGrid, preview, entries[i].Info.Nickname, _right.Title))
                return null;
        }
        var ok = await Game.RunMutationAsync(session =>
        {
            for (var i = 0; i < entries.Count; i++)
            {
                if (!session.ReadEntity(targets[i].Box, targets[i].Slot).IsEmpty)
                    return new GenerationOutcome(false, $"{BoxBrowserViewModel.SlotLabel(targets[i].Box, targets[i].Slot)} is no longer empty.");
                if (!TransferService.TryImport(session, targets[i].Box, targets[i].Slot, _bank.Bank.GetData(entries[i].Id), out var refusal, entries[i].Info.Format))
                    return new GenerationOutcome(false, refusal ?? $"{entries[i].Info.Nickname} cannot go to {_right.Title}.");
            }
            return new GenerationOutcome(true, entries.Count == 1 ? $"{entries[0].Info.Nickname} joined {_right.Title}." : $"{entries.Count} Pokémon joined {_right.Title}.");
        }, targets[0].Slot, changeDescription: $"Bank → {_right.Title}: {entries.Count} Pokémon", action: SaveAction.Move);
        if (!ok) return Game.Status;
        _bank.Bank.RemoveMany([.. entries.Select(e => e.Id)]);
        return null;
    }

    /// <summary>
    /// A Bank Pokémon and a game Pokémon trade places. The game's one goes into the Bank first (a
    /// new entry), the save is written with the Bank's one in its slot, and only then do the Bank
    /// entries settle; a failed save write takes the new entry back out, so nothing is lost.
    /// </summary>
    private async Task<string?> SwapAcrossAsync(BankEntry bankEntry, int gameBox, int gameSlot)
    {
        var engine = _services.GetRequiredService<ISaveEngine>();
        if (_right.Read(gameBox, gameSlot) is not { } gameMon || engine.TryDescribeEntity(gameMon.Data, _right.Title, gameMon.Format) is not { } info)
            return "The game's Pokémon could not be read. Nothing was moved.";
        var transfer = _services.GetRequiredService<TransferService>();
        var bankData = _bank.Bank.GetData(bankEntry.Id);
        var preview = transfer.PreviewIntoConnected(bankData, bankEntry.Info.Nickname, gameBox, gameSlot, bankEntry.Info.Format);
        if (!preview.Success) return preview.Message;
        if (preview.Preview is { } p && (p.Backwards || p.Warnings.Count > 0)
            && !await TransferPreviewPrompt.ConfirmAsync(_hostGrid, preview, bankEntry.Info.Nickname, _right.Title))
            return null;

        var (bankBox, bankSlot) = (bankEntry.Box, bankEntry.Slot);
        var parked = _bank.Bank.Add(gameMon.Data, info);
        var ok = await Game.RunMutationAsync(session =>
        {
            session.ReleaseSlot(gameBox, gameSlot);
            return TransferService.TryImport(session, gameBox, gameSlot, bankData, out var refusal, bankEntry.Info.Format)
                ? new GenerationOutcome(true, $"{bankEntry.Info.Nickname} and {gameMon.Nickname} swapped.")
                : new GenerationOutcome(false, refusal ?? $"{bankEntry.Info.Nickname} cannot go to {_right.Title}.");
        }, gameSlot, changeDescription: $"Swap {gameMon.Nickname} with the Bank's {bankEntry.Info.Nickname}", action: SaveAction.Move);
        if (!ok)
        {
            _bank.Bank.Remove(parked.Id);
            return Game.Status;
        }
        _bank.Bank.Remove(bankEntry.Id);
        _bank.Bank.Move(parked.Id, bankBox, bankSlot);
        return null;
    }

    // ── The Pokémon menu (Normal mode) ───────────────────────────────────────

    private async Task MenuAsync()
    {
        var side = Side(_cursor.Side);
        var (box, slot) = (side.Box, _cursor.Slot);
        var summary = side.Slots(box)[slot];
        var options = new List<PadOption>
        {
            new("Move", IconPath: "move"),
            new("Check Summary", IconPath: "info"),
            new("View markings", IconPath: "fashion"),
        };
        if (side.Kind == PairedSideKind.Game) options.Add(new("Edit…", IconPath: "editor", Detail: "In the game's full editor."));
        if (side.Kind == PairedSideKind.Home) options.Add(new("HOME actions…", IconPath: "storage", Detail: "Copy to a game, compare, links."));
        if (!side.ReadOnly) options.Add(new("Release", IconPath: "release"));
        var choice = await PadMenu.ShowAsync(_hostGrid, $"{summary.Nickname ?? "Pokémon"}", null, [.. options]);
        switch (choice)
        {
            case "Move": PickUp([slot]); break;
            case "Check Summary": await SummaryAsync(side, box, slot); break;
            case "View markings":
            {
                var info = await side.SummaryAsync(box, slot);
                var marks = info?.Markings.Where(m => m.Value > 0).Select(m => m.Name).ToArray() ?? [];
                await PadMenu.ShowAsync(_hostGrid, "Markings", marks.Length == 0 ? "No markings." : string.Join(", ", marks), "OK");
                break;
            }
            case "Edit…":
                Game.BoxIndex = box;
                Game.SelectSlot(slot);
                await Navigation.PushAsync(_services.GetRequiredService<BoxBrowserPage>());
                break;
            case "HOME actions…" when side is HomeSide home && home.View.TrackerOf(home.Entry(box, slot)!.Id) is { } tracker:
                await HomeTrackerMenu.OpenTrackerAsync(_hostGrid, tracker, text => _toast.Show(text));
                break;
            case "Release":
                await ReleaseAsync(side, box, slot, summary.Nickname ?? "this Pokémon");
                break;
        }
        _right.Refresh();
        _cannotGo.Clear();
        Repaint();
        LoadInfo();
    }

    private async Task SummaryAsync(PairedSide side, int box, int slot)
    {
        var slots = side.Slots(box);
        var deck = new SummaryDeck(PairedStorage.SlotsPerBox, i => slots[i].Species is not null, slot,
            (i, _) => side.SummaryAsync(box, i), $"{side.Title} · {side.BoxName(box)}");
        await MonSummaryScreen.ShowAsync(_hostGrid, _sprites, deck);
    }

    private async Task ReleaseAsync(PairedSide side, int box, int slot, string name)
    {
        if (!await PadMenu.ConfirmAsync(_hostGrid, "Release?", $"{name} will be released. " +
                (side.Kind == PairedSideKind.Game ? "A restore point of the save is kept first." : "The Bank has no undo."), "Release"))
            return;
        if (side is BankSide { Kind: PairedSideKind.Bank } && _bank.Entry(box, slot) is { } entry)
        {
            _bank.Bank.Remove(entry.Id);
            _toast.Show($"{name} was released.");
        }
        else if (side.Kind == PairedSideKind.Game)
            await Game.RunMutationAsync(session =>
            {
                session.ReleaseSlot(box, slot);
                return new GenerationOutcome(true, $"{name} was released.");
            }, slot, changeDescription: $"Release {name}", action: SaveAction.Release);
    }

    // ── Box Spaces ───────────────────────────────────────────────────────────

    private void OpenSpaces(int side)
    {
        _spaces[side] = true;
        _spacesPage[side] = Side(side).Box / PairedStorage.SlotsPerBox;
        _cursor = new PairedSpot(side, Side(side).Box % PairedStorage.SlotsPerBox);
        Repaint();
    }

    private bool OnSpacesButton(PadButton button)
    {
        var side = _cursor.Side;
        var count = Side(side).BoxCount;
        var pages = (count + PairedStorage.SlotsPerBox - 1) / PairedStorage.SlotsPerBox;
        int Clamp(int slot) => Math.Clamp(slot, 0, Math.Max(0, Math.Min(PairedStorage.SlotsPerBox, count - _spacesPage[side] * PairedStorage.SlotsPerBox) - 1));
        switch (button)
        {
            case PadButton.Up: _cursor = _cursor with { Slot = Clamp(_cursor.Slot - PairedStorage.Columns) }; break;
            case PadButton.Down: _cursor = _cursor with { Slot = Clamp(_cursor.Slot + PairedStorage.Columns) }; break;
            case PadButton.Left: _cursor = _cursor with { Slot = Clamp(_cursor.Slot - 1) }; break;
            case PadButton.Right: _cursor = _cursor with { Slot = Clamp(_cursor.Slot + 1) }; break;
            case PadButton.L or PadButton.R:
                _spacesPage[side] = (_spacesPage[side] + (button == PadButton.R ? 1 : -1) + pages) % pages;
                _cursor = _cursor with { Slot = Clamp(_cursor.Slot) };
                break;
            case PadButton.A:
                Side(side).Box = _spacesPage[side] * PairedStorage.SlotsPerBox + _cursor.Slot;
                _spaces[side] = false;
                _cursor = _cursor with { Slot = 0 };
                LoadInfo();
                break;
            case PadButton.B:
                _spaces[side] = false;
                _cursor = _cursor with { Slot = 0 };
                break;
            default: return true;
        }
        Repaint();
        return true;
    }

    // ── Help and the quit menu ───────────────────────────────────────────────

    private Task HelpAsync()
    {
        var desktop = PlatformFeatures.IsDesktop;
        var text = string.Join("\n",
            $"{(desktop ? "LT / RT" : "ZL / ZR")}: cursor mode (Swap, Normal, Range)",
            $"{(desktop ? "LB / RB" : "L / R")}: previous / next box on the cursor's side",
            "A: Swap mode picks up and puts down; Normal opens the menu; Range: corner, then A again",
            "Y: pick up, or swap what you hold with the slot under the cursor",
            "B: put back what you hold, then leave",
            "Left / Right past the edge: the other side",
            $"{(desktop ? "Menu" : "+")}: change game, game tools, Bank tools",
            "Touch: tap to select, tap again to act; drag a Pokémon to any slot");
        return PadMenu.ShowAsync(_hostGrid, "Controls", text, "OK");
    }

    private async Task QuitMenuAsync()
    {
        var options = new List<PadOption> { new("Change game…", IconPath: "game", Detail: "Put another game, or HOME, on the right.") };
        if (_right.Kind == PairedSideKind.Game) options.Add(new("Game tools…", IconPath: "editor", Detail: "The game's own screen: editor, bag, trainer, save data."));
        options.Add(new("Bank tools…", IconPath: "bank", Detail: "Search, living dex, boxes, archives, Item Bank."));
        options.Add(new("Leave", IconPath: "back"));
        var choice = await PadMenu.ShowAsync(_hostGrid, "Pokémon", null, [.. options]);
        switch (choice)
        {
            case "Change game…": await ChangeGameAsync(); break;
            case "Game tools…": await Navigation.PushAsync(_services.GetRequiredService<BoxBrowserPage>()); break;
            case "Bank tools…": await Navigation.PushAsync(_services.GetRequiredService<BankPage>()); break;
            case "Leave": await Navigation.PopAsync(); break;
        }
    }

    private async Task ChangeGameAsync()
    {
        var saves = SaveTargets.LiveFirst(_services.GetService<SavePickerViewModel>()?.Saves ?? []);
        var labels = SaveTargets.Labels(saves);
        var home = _services.GetRequiredService<HomeTrackerService>().Store.Entries().Count > 0;
        var options = labels.Select((l, i) => new PadOption(l, IconPath: "game", Detail: SaveTargets.Detail(saves[i]))).ToList();
        if (home) options.Insert(0, new PadOption("HOME", IconPath: "storage", Detail: "Read only: HOME's boxes."));
        var choice = await PadMenu.ShowAsync(_hostGrid, "On the right", null, [.. options]);
        if (choice is null) return;
        if (choice == "HOME")
        {
            var page = ForHome(_services);
            Navigation.InsertPageBefore(page, this);
            await Navigation.PopAsync();
            return;
        }
        var index = Array.IndexOf(labels, choice);
        if (index < 0 || StorageScreens.OpenGame is not { } open) return;
        // Home opens it as it always does (the edition question, the emulated-storage warning),
        // and the new game's screen takes this one's place.
        await Navigation.PopAsync();
        await open(saves[index]);
    }

    // ── The info bar ─────────────────────────────────────────────────────────

    private void LoadInfo()
    {
        var version = ++_infoVersion;
        var side = Side(_cursor.Side);
        if (!_cursor.InGrid || _spaces[_cursor.Side] || side.Slots(side.Box)[_cursor.Slot].Species is null)
        {
            _info = null;
            Repaint();
            return;
        }
        var load = side.SummaryAsync(side.Box, _cursor.Slot);
        _ = load.ContinueWith(task =>
        {
            if (version != _infoVersion) return;
            _info = task.IsCompletedSuccessfully ? task.Result : null;
            MainThread.BeginInvokeOnMainThread(Repaint);
        }, TaskScheduler.Default);
    }

    // ── Painting ─────────────────────────────────────────────────────────────

    private void Paint(object? sender, SKPaintSurfaceEventArgs args)
    {
        var canvas = args.Surface.Canvas;
        var w = args.Info.Width;
        var h = args.Info.Height;
        var u = _unit = w / DesignWidth;
        canvas.Clear(SKColors.Transparent);
        using var typeface = BoxBrowserPage.PixelTypeface();
        using var font = new SKFont(typeface, 30 * u);
        using var small = new SKFont(typeface, 24 * u);
        using var ink = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
        using var dim = new SKPaint { Color = Pksm.Ink.WithAlpha(170), IsAntialias = true };

        // The top bar: the three mode tabs between ZL and ZR.
        var top = new SKRect(0, 0, w, 74 * u);
        PaintTabs(canvas, top, font, u);

        var infoHeight = 168 * u;
        var panelsTop = top.Bottom + 8 * u;
        var panelsBottom = h - infoHeight - 10 * u;
        var gap = 24 * u;
        var left = new SKRect(gap, panelsTop, w / 2f - gap / 2, panelsBottom);
        var right = new SKRect(w / 2f + gap / 2, panelsTop, w - gap, panelsBottom);
        PaintPanel(canvas, args.Info, PairedSpot.Left, left, font, small, u);
        PaintPanel(canvas, args.Info, PairedSpot.Right, right, font, small, u);

        PaintInfoBar(canvas, new SKRect(0, h - infoHeight, w, h), font, small, ink, dim, u);
    }

    private void PaintTabs(SKCanvas canvas, SKRect bar, SKFont font, float u)
    {
        using var fill = new SKPaint { Color = PksmPaint.Mix(Pksm.LogoDeck, SKColors.Black, 0.2f), IsAntialias = true };
        canvas.DrawRect(bar, fill);
        using var text = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
        canvas.DrawText("Pokémon", bar.Left + 32 * u, bar.MidY + font.Size * 0.35f, SKTextAlign.Left, font, text);
        var tab = 92 * u;
        var x0 = bar.MidX - tab * 1.5f;
        using var trigger = new SKFont(font.Typeface, 22 * u);
        canvas.DrawText(PlatformFeatures.IsDesktop ? "LT" : "ZL", x0 - 44 * u, bar.MidY + trigger.Size * 0.35f, SKTextAlign.Center, trigger, text);
        canvas.DrawText(PlatformFeatures.IsDesktop ? "RT" : "ZR", x0 + tab * 3 + 44 * u, bar.MidY + trigger.Size * 0.35f, SKTextAlign.Center, trigger, text);
        for (var i = 0; i < 3; i++)
        {
            var r = new SKRect(x0 + i * tab + 6 * u, bar.Top + 10 * u, x0 + (i + 1) * tab - 6 * u, bar.Bottom - 10 * u);
            _modeTabs[i] = r;
            var on = (int)_mode == i;
            using var back = new SKPaint { Color = on ? Pksm.LogoCyan : Pksm.LogoDeck, IsAntialias = true };
            canvas.DrawRoundRect(r, 10 * u, 10 * u, back);
            if (on)
            {
                using var frame = new SKPaint { Color = SKColors.Red, IsStroke = true, StrokeWidth = 4 * u, IsAntialias = true };
                canvas.DrawRoundRect(r, 10 * u, 10 * u, frame);
            }
            PaintModeIcon(canvas, (PairedCursorMode)i, r, on ? Pksm.LogoVoid : Pksm.Ink, u);
        }
    }

    /// <summary>The three tab icons: two balls with arrows (Swap), a Poké Ball (Normal), corner brackets (Range).</summary>
    private static void PaintModeIcon(SKCanvas canvas, PairedCursorMode mode, SKRect r, SKColor color, float u)
    {
        using var pen = new SKPaint { Color = color, IsStroke = true, StrokeWidth = 4 * u, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        var c = new SKPoint(r.MidX, r.MidY);
        var s = Math.Min(r.Width, r.Height) * 0.32f;
        switch (mode)
        {
            case PairedCursorMode.Swap:
                canvas.DrawCircle(c.X - s * 0.55f, c.Y + s * 0.45f, s * 0.42f, pen);
                canvas.DrawCircle(c.X + s * 0.55f, c.Y - s * 0.45f, s * 0.42f, pen);
                canvas.DrawLine(c.X - s * 0.9f, c.Y - s * 0.6f, c.X - s * 0.1f, c.Y - s * 0.6f, pen);
                canvas.DrawLine(c.X + s * 0.9f, c.Y + s * 0.6f, c.X + s * 0.1f, c.Y + s * 0.6f, pen);
                break;
            case PairedCursorMode.Normal:
                canvas.DrawCircle(c, s, pen);
                canvas.DrawLine(c.X - s, c.Y, c.X + s, c.Y, pen);
                canvas.DrawCircle(c, s * 0.28f, pen);
                break;
            default:
                var k = s * 0.45f;
                foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                {
                    var corner = new SKPoint(c.X + sx * s, c.Y + sy * s);
                    canvas.DrawLine(corner.X, corner.Y, corner.X - sx * k, corner.Y, pen);
                    canvas.DrawLine(corner.X, corner.Y, corner.X, corner.Y - sy * k, pen);
                }
                break;
        }
    }

    private void PaintPanel(SKCanvas canvas, SKImageInfo page, int index, SKRect panel, SKFont font, SKFont small, float u)
    {
        var side = Side(index);
        var focused = _cursor.Side == index;
        using var frame = new SKPaint { Color = focused ? Pksm.LogoCyan : PksmPaint.Mix(Pksm.LogoDeck, Pksm.LogoCyan, 0.35f), IsAntialias = true };
        canvas.DrawRoundRect(panel, 22 * u, 22 * u, frame);

        // The banner: the box's name between ‹ L and R › (the bumpers, on the side the cursor is on).
        var header = new SKRect(panel.Left, panel.Top + 8 * u, panel.Right, panel.Top + 84 * u);
        _headerRects[index] = header;
        var spaces = _spaces[index];
        var label = spaces
            ? $"Box Space {_spacesPage[index] + 1}/{(side.BoxCount + PairedStorage.SlotsPerBox - 1) / PairedStorage.SlotsPerBox}"
            : side.BoxName(side.Box);
        StoragePaint.BoxHeader(canvas, header, label, font, side.BoxCount > 1, side.BoxCount > 1, u);
        if (focused)
        {
            using var bumpers = new SKFont(font.Typeface, 22 * u);
            using var ink = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
            canvas.DrawText(PlatformFeatures.IsDesktop ? "LB" : "L", header.Left + 70 * u, header.MidY + bumpers.Size * 0.35f, SKTextAlign.Center, bumpers, ink);
            canvas.DrawText(PlatformFeatures.IsDesktop ? "RB" : "R", header.Right - 70 * u, header.MidY + bumpers.Size * 0.35f, SKTextAlign.Center, bumpers, ink);
        }
        if (focused && _cursor.Slot == PairedSpot.Banner)
        {
            using var mark = new SKPaint { Color = SKColors.Red, IsStroke = true, StrokeWidth = 4 * u, IsAntialias = true };
            canvas.DrawRoundRect(SKRect.Inflate(StoragePaint.BannerRect(header, u), 4 * u, 4 * u), 14 * u, 14 * u, mark);
        }

        // The well: the box (or Box Spaces), under the banner and above the foot row.
        var well = new SKRect(panel.Left + 10 * u, header.Bottom + 6 * u, panel.Right - 10 * u, panel.Bottom - 64 * u);
        _wellRects[index] = well;
        canvas.Save();
        canvas.ClipRect(well);
        canvas.Translate(well.Left, well.Top);
        var info = new SKImageInfo((int)well.Width, (int)well.Height);
        if (spaces) PaintSpaces(canvas, info, index, small, u);
        else if (side.Kind == PairedSideKind.Empty)
        {
            StoragePaint.WellPanel(canvas, new SKRect(0, 0, info.Width, info.Height), u);
            using var ink = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
            canvas.DrawText($"Choose a game: {(PlatformFeatures.IsDesktop ? "Menu" : "+")} › Change game", info.Width / 2f, info.Height / 2f, SKTextAlign.Center, font, ink);
        }
        else PaintBox(canvas, info, index, small, u);
        canvas.Restore();

        // The foot row: the count, the side's name, and Box Spaces.
        var foot = new SKRect(panel.Left + 16 * u, well.Bottom + 8 * u, panel.Right - 16 * u, panel.Bottom - 8 * u);
        using (var ink = new SKPaint { Color = Pksm.Ink, IsAntialias = true })
        {
            canvas.DrawText($"{side.Title} · {side.CountText}", foot.Left, foot.MidY + small.Size * 0.35f, SKTextAlign.Left, small, ink);
            var button = new SKRect(foot.Right - 260 * u, foot.Top, foot.Right, foot.Bottom);
            _spacesButtons[index] = button;
            using var pill = new SKPaint { Color = focused && _cursor.Slot == PairedSpot.SpacesButton ? Pksm.LogoCyan : PksmPaint.Mix(Pksm.LogoDeck, SKColors.White, 0.15f), IsAntialias = true };
            canvas.DrawRoundRect(button, button.Height / 2, button.Height / 2, pill);
            canvas.DrawText(spaces ? "Back" : "Box Spaces", button.MidX, button.MidY + small.Size * 0.35f, SKTextAlign.Center, small, ink);
        }
    }

    private void PaintBox(SKCanvas canvas, SKImageInfo info, int index, SKFont small, float u)
    {
        var side = Side(index);
        var slots = side.Slots(side.Box);
        var focused = _cursor.Side == index && _cursor.InGrid;
        var held = _held;
        var carriedHere = held is not null && focused;
        var originHere = held is { } h && h.Side == index && h.Box == side.Box ? h.Slots : (IReadOnlyList<int>)[];
        var range = _rangeAnchor is { } anchor && anchor.Side == index && anchor.Box == side.Box && focused
            ? PairedStorage.Rectangle(anchor.Slot, _cursor.Slot).ToHashSet()
            : null;
        var scene = new BoxGridRenderer.StorageScene(
            slots,
            focused ? _cursor.Slot : -1,
            originHere.Count > 0 ? originHere[0] : null,
            carriedHere ? held!.Pokemon[0] : null,
            Marking: _mode == PairedCursorMode.Range,
            i => originHere.Contains(i),
            i => range?.Contains(i) == true ? true : null,
            side.Box,
            CarriedGroup: carriedHere && held!.Pokemon.Count > 1 ? held.Pokemon.Count : 0,
            CarriedGroupFront: carriedHere && held!.Pokemon.Count > 1 ? held.Pokemon.Take(4).ToList() : null);
        var tone = side.Kind == PairedSideKind.Bank ? BankBoxArt.Tone(side.Box) : Pksm.BoxWallpapers[side.Box % Pksm.BoxWallpapers.Length];
        BoxGridRenderer.PaintScene(canvas, info, scene, _sprites, _frame.Request, _hands[index], (c, well, unit) =>
        {
            var inner = SKRect.Inflate(well, -3 * unit, -3 * unit);
            using var tint = new SKPaint { Color = PksmPaint.Mix(tone, StoragePaint.Well, 0.7f), IsAntialias = true };
            c.DrawRoundRect(inner, 25 * unit, 25 * unit, tint);
        }, _wells[index], tone);

        // ⛔ on the Bank's Pokémon the game on the right cannot take.
        var layout = BoxGridRenderer.StorageMetrics(new SKSize(info.Width, info.Height));
        // HOME's own boxes: whether each Pokémon's game copy is in sync with it.
        if (side is HomeSide homeSide)
            PaintSyncBadges(canvas, layout, homeSide.View, side.Box, slots, held, index);
        if (side.Kind == PairedSideKind.Bank && _right.Kind == PairedSideKind.Game)
            for (var i = 0; i < slots.Length; i++)
                if (slots[i].Species is not null && CannotGoRight(side.Box, i))
                    PaintNoEntry(canvas, layout.Cell(i), u);

        // The name label over the cursor ("Gligar (Lv. 43)").
        if (focused && slots[_cursor.Slot].Species is not null && held is null)
        {
            var cell = layout.Cell(_cursor.Slot);
            // The summary already loaded for the info bar: nothing is read again for each frame.
            var name = _info is { } shown ? $"{shown.DisplayName} (Lv. {shown.Level})" : slots[_cursor.Slot].Nickname ?? "";
            var width = small.MeasureText(name) + 28 * u;
            var label = new SKRect(cell.MidX - width / 2, cell.Top - 6 * u, cell.MidX + width / 2, cell.Top + 34 * u);
            if (label.Left < 0) label.Offset(-label.Left, 0);
            if (label.Right > info.Width) label.Offset(info.Width - label.Right, 0);
            using var back = new SKPaint { Color = new SKColor(20, 22, 30, 225), IsAntialias = true };
            using var line = new SKPaint { Color = SKColors.Red, StrokeWidth = 3 * u };
            using var ink = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
            canvas.DrawRect(label, back);
            canvas.DrawLine(label.Left, label.Bottom, label.Right, label.Bottom, line);
            canvas.DrawText(name, label.MidX, label.MidY + small.Size * 0.35f, SKTextAlign.Center, small, ink);
        }
    }

    /// <summary>The HOME sync badge on every linked HOME Pokémon (green: in sync; amber: one side behind).</summary>
    private void PaintSyncBadges(SKCanvas canvas, BoxGridRenderer.StorageLayout layout, HomeBankView view, int box,
        SlotSummary[] slots, Held? held, int index)
    {
        var sync = HomeSyncStates(_services);
        for (var i = 0; i < slots.Length; i++)
        {
            if (slots[i].Species is null) continue;
            if (held is { } h && h.Side == index && h.Box == box && h.Slots.Contains(i)) continue;
            if (view.GetAll().FirstOrDefault(e => e.Box == box && e.Slot == i) is not { } entry) continue;
            if (view.TrackerOf(entry.Id) is { } tracker && sync.TryGetValue(tracker, out var inSync))
                StoragePaint.HomeSyncBadge(canvas, layout.Cell(i), inSync, layout.Unit);
        }
    }

    /// <summary>
    /// Each linked HOME Pokémon's sync, from the last check: true when every game copy agrees with
    /// HOME, false when any is behind (or ahead of) it. Pokémon with no link, or only links still to
    /// confirm or whose copy is gone, are left out: they get no badge.
    /// </summary>
    internal static IReadOnlyDictionary<ulong, bool> HomeSyncStates(IServiceProvider services)
    {
        var statuses = services.GetService<HomeTrackerService>()?.Statuses ?? [];
        var result = new Dictionary<ulong, bool>();
        foreach (var group in statuses.GroupBy(s => s.Link.Tracker))
        {
            var behind = group.Any(s => s.State is HomeLinkState.ChangedInGame or HomeLinkState.HomeAhead or HomeLinkState.Diverged);
            var agrees = group.Any(s => s.State == HomeLinkState.UpToDate);
            if (behind) result[group.Key] = false;
            else if (agrees) result[group.Key] = true;
        }
        return result;
    }

    private bool CannotGoRight(int box, int slot)
    {
        if (_bank.Entry(box, slot) is not { } entry) return false;
        if (_cannotGo.TryGetValue(entry.Id, out var known)) return known;
        var snapshot = _services.GetService<ISaveSessionService>()?.Current?.Snapshot;
        var refused = snapshot is not null && TransferCompatibility.ExplainRefusal(_bank.Bank.GetData(entry.Id), entry.Info.Nickname,
            snapshot.Format, snapshot.Generation, _right.Title, entry.Info.Format) is not null;
        _cannotGo[entry.Id] = refused;
        return refused;
    }

    private static void PaintNoEntry(SKCanvas canvas, SKRect cell, float u)
    {
        var r = 13 * u;
        var c = new SKPoint(cell.Right - r - 6 * u, cell.Top + r + 6 * u);
        using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var ring = new SKPaint { Color = new SKColor(230, 40, 90), IsStroke = true, StrokeWidth = 4 * u, IsAntialias = true };
        canvas.DrawCircle(c, r, fill);
        canvas.DrawCircle(c, r, ring);
        canvas.DrawLine(c.X - r * 0.7f, c.Y - r * 0.7f, c.X + r * 0.7f, c.Y + r * 0.7f, ring);
    }

    /// <summary>Box Spaces: every box of the side as a tile (filled ones marked), the chosen one framed.</summary>
    private void PaintSpaces(SKCanvas canvas, SKImageInfo info, int index, SKFont small, float u)
    {
        var side = Side(index);
        StoragePaint.WellPanel(canvas, new SKRect(0, 0, info.Width, info.Height), u);
        var layout = BoxGridRenderer.StorageMetrics(new SKSize(info.Width, info.Height));
        var first = _spacesPage[index] * PairedStorage.SlotsPerBox;
        using var ink = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
        for (var i = 0; i < PairedStorage.SlotsPerBox && first + i < side.BoxCount; i++)
        {
            var box = first + i;
            var filled = side.Slots(box).Count(s => s.Species is not null);
            var cell = SKRect.Inflate(layout.Cell(i), -8 * u, -8 * u);
            using var tile = new SKPaint { Color = filled == 0 ? PksmPaint.Mix(Pksm.LogoDeck, SKColors.White, 0.12f) : PksmPaint.Mix(Pksm.LogoCyan, Pksm.LogoDeck, 0.35f), IsAntialias = true };
            canvas.DrawRoundRect(cell, 14 * u, 14 * u, tile);
            if (filled == PairedStorage.SlotsPerBox)
            {
                using var full = new SKPaint { Color = new SKColor(230, 50, 60), IsAntialias = true };
                canvas.DrawCircle(cell.MidX, cell.Top + 4 * u, 12 * u, full);
            }
            canvas.DrawText($"{box + 1}", cell.MidX, cell.MidY + small.Size * 0.35f, SKTextAlign.Center, small, ink);
            if (_cursor.Side == index && _cursor.Slot == i)
            {
                using var mark = new SKPaint { Color = SKColors.Red, IsStroke = true, StrokeWidth = 4 * u, IsAntialias = true };
                canvas.DrawRoundRect(cell, 14 * u, 14 * u, mark);
                var name = $"{side.BoxName(box)} · {filled}/{PairedStorage.SlotsPerBox}";
                var width = small.MeasureText(name) + 28 * u;
                var label = new SKRect(cell.MidX - width / 2, cell.Bottom + 4 * u, cell.MidX + width / 2, cell.Bottom + 42 * u);
                if (label.Left < 0) label.Offset(-label.Left, 0);
                if (label.Right > info.Width) label.Offset(info.Width - label.Right, 0);
                if (label.Bottom > info.Height) label.Offset(0, cell.Top - label.Bottom - 4 * u);
                using var back = new SKPaint { Color = new SKColor(20, 22, 30, 225), IsAntialias = true };
                canvas.DrawRect(label, back);
                canvas.DrawText(name, label.MidX, label.MidY + small.Size * 0.35f, SKTextAlign.Center, small, ink);
            }
        }
    }

    /// <summary>The bar along the foot, as HOME's: who the Pokémon under the cursor is, its trainer, nature, ability, stats and moves.</summary>
    private void PaintInfoBar(SKCanvas canvas, SKRect bar, SKFont font, SKFont small, SKPaint ink, SKPaint dim, float u)
    {
        using var back = new SKPaint { Color = PksmPaint.Mix(Pksm.LogoDeck, SKColors.Black, 0.25f), IsAntialias = true };
        canvas.DrawRect(bar, back);
        using var band = new SKPaint { Color = Pksm.LogoCyan.WithAlpha(90) };
        canvas.DrawRect(new SKRect(bar.Left, bar.Top, bar.Right, bar.Top + 52 * u), band);
        if (_info is not { } s)
        {
            canvas.DrawText(_held is { } held ? $"Holding {held.Pokemon.Count} Pokémon: A or Y to put down, B to put back" : "",
                bar.Left + 32 * u, bar.Top + 36 * u, SKTextAlign.Left, small, dim);
            return;
        }
        var x = bar.Left + 32 * u;
        var row1 = bar.Top + 36 * u;
        var gender = s.Gender switch { 0 => " (M)", 1 => " (F)", _ => "" };
        canvas.DrawText($"{s.DisplayName}{gender}{(s.IsShiny ? " ★" : "")}", x, row1, SKTextAlign.Left, font, ink);
        canvas.DrawText($"Lv. {s.Level}", bar.Left + 520 * u, row1, SKTextAlign.Left, font, ink);
        canvas.DrawText($"OT {s.OriginalTrainer}", bar.Left + 760 * u, row1, SKTextAlign.Left, small, ink);
        if (s.Met is { } met) canvas.DrawText($"{met.LanguageName} · {met.VersionName}", bar.Left + 1080 * u, row1, SKTextAlign.Left, small, dim);
        var marks = s.Markings.Count(m => m.Value > 0);
        if (marks > 0) canvas.DrawText($"{marks} marking{(marks == 1 ? "" : "s")}", bar.Right - 32 * u, row1, SKTextAlign.Right, small, dim);

        var row2 = bar.Top + 92 * u;
        var row3 = bar.Top + 138 * u;
        canvas.DrawText($"Nature  {s.NatureName ?? "-"}", x, row2, SKTextAlign.Left, small, ink);
        canvas.DrawText($"Ability  {s.AbilityName ?? "-"}", x, row3, SKTextAlign.Left, small, ink);
        for (var i = 0; i < Math.Min(6, s.Stats.Count); i++)
        {
            var col = bar.Left + 460 * u + (i % 3) * 190 * u;
            var y = i < 3 ? row2 : row3;
            canvas.DrawText(StatNames[i], col, y, SKTextAlign.Left, small, dim);
            canvas.DrawText($"{s.Stats[i]}", col + 150 * u, y, SKTextAlign.Right, small, ink);
        }
        var moves = s.Moves.Where(m => m.Id != 0).Select(m => m.Name).ToArray();
        for (var i = 0; i < moves.Length; i++)
            canvas.DrawText(moves[i], bar.Left + 1080 * u + (i / 2) * 330 * u, i % 2 == 0 ? row2 : row3, SKTextAlign.Left, small, ink);
    }

    // ── Touch: tap to select, tap again to act, drag to move ─────────────────

    private SKPoint? _pressAt;
    private PairedSpot? _pressSpot;
    private bool _dragging;

    private void Touch(object? sender, SKTouchEventArgs args)
    {
        args.Handled = true;
        if (_busy) return;
        var p = args.Location;
        switch (args.ActionType)
        {
            case SKTouchAction.Pressed:
                _pressAt = p;
                _pressSpot = SpotAt(p);
                _dragging = false;
                return;
            case SKTouchAction.Moved:
                // A drag starts only past a few pixels: a tap on a 7" screen never becomes one.
                if (_pressAt is { } start && !_dragging && SKPoint.Distance(start, p) > 18 * _unit
                    && _pressSpot is { InGrid: true } from && _held is null && !_spaces[from.Side])
                {
                    _cursor = from;
                    PickUp([from.Slot]);
                    _dragging = _held is not null;
                }
                if (_dragging && SpotAt(p) is { InGrid: true } over && over != _cursor)
                {
                    _cursor = over;
                    Repaint();
                }
                return;
            case SKTouchAction.Released:
                var spot = SpotAt(p);
                if (_dragging)
                {
                    _dragging = false;
                    if (spot is { InGrid: true } drop) { _cursor = drop; _ = DropAsync(swap: true); }
                    else PutBack();
                    return;
                }
                TapAt(p, spot);
                return;
        }
    }

    private void TapAt(SKPoint p, PairedSpot? spot)
    {
        for (var i = 0; i < 3; i++)
            if (_modeTabs[i].Contains(p)) { SetMode((PairedCursorMode)i); return; }
        for (var side = 0; side < 2; side++)
        {
            if (_spacesButtons[side].Contains(p))
            {
                if (_spaces[side]) { _spaces[side] = false; Repaint(); }
                else OpenSpaces(side);
                return;
            }
            if (_headerRects[side].Contains(p))
            {
                var third = _headerRects[side].Width / 3;
                if (p.X < _headerRects[side].Left + third) ChangeBox(side, -1);
                else if (p.X > _headerRects[side].Right - third) ChangeBox(side, 1);
                else OpenSpaces(side);
                return;
            }
        }
        if (spot is not { } at) return;
        if (_spaces[at.Side])
        {
            var box = _spacesPage[at.Side] * PairedStorage.SlotsPerBox + at.Slot;
            if (box < Side(at.Side).BoxCount)
            {
                Side(at.Side).Box = box;
                _spaces[at.Side] = false;
                _cursor = at with { Slot = 0 };
                Repaint();
                LoadInfo();
            }
            return;
        }
        var again = _cursor == at;
        _cursor = at;
        Repaint();
        LoadInfo();
        if (again || _held is not null) _ = ConfirmAsync();
    }

    private PairedSpot? SpotAt(SKPoint p)
    {
        for (var side = 0; side < 2; side++)
        {
            var well = _wellRects[side];
            if (!well.Contains(p)) continue;
            if (side == PairedSpot.Right && !HasRight) return null;
            var slot = BoxGridRenderer.StorageSlotFromTouch(new SKSize(well.Width, well.Height), new SKPoint(p.X - well.Left, p.Y - well.Top));
            return slot < 0 ? null : new PairedSpot(side, slot);
        }
        return null;
    }
}
