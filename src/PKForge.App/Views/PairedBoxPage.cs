using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.App.ViewModels;
using PKForge.Chrome;
using PKForge.Domain;
using PKForge.Engine;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;
using static PKForge.App.Views.EditorRows;

namespace PKForge.App.Views;

/// <summary>
/// The storage screen in Pokémon HOME's layout: the Bank on the left, the open game (or HOME, read
/// only) on the right, one cursor that crosses between them, and HOME's controls:
/// <list type="bullet">
/// <item>ZL/ZR (the triggers) pick the cursor mode on the tabs above the boxes: Swap (A picks up at
/// once), Normal (A opens the Pokémon's menu), Range (A starts a rectangle, A again lifts it). The
/// pointer and the line under the name label wear the mode's colour.</item>
/// <item>L/R (the bumpers) page the box on the cursor's side; Left/Right past a panel's edge cross over.</item>
/// <item>Y swaps: an empty hand picks up, a full one trades places with the slot under the cursor.</item>
/// <item>B puts back what is in hand, then leaves; − shows the controls; + is the quit menu.</item>
/// </list>
/// Each side is the app's own box view (the banner, the box painter, the box's wallpaper, as the
/// Bank and the game's box screen draw them), and the LCD readout under them names the Pokémon under
/// the cursor. Every move goes through the paths the classic screens use. The classic screens stay
/// whole: the menus open them for the game's tools, the Bank's organizer and their full menus.
/// </summary>
public sealed class PairedBoxPage : ContentPage, IPadPagingHandler, IPadSoundOwner
{
    private const float HeaderDesignHeight = 72f;

    private readonly IServiceProvider _services;
    private readonly ISpriteService _sprites;
    private readonly BankSide _bank;
    private PairedSide _right;
    private readonly Grid _hostGrid;
    private readonly SKCanvasView _tabs;
    private readonly SKCanvasView[] _bars = new SKCanvasView[2];
    private readonly SKCanvasView[] _boxes = new SKCanvasView[2];
    private readonly FrameInvalidator[] _frames = new FrameInvalidator[2];
    private readonly SKCanvasView[] _titles = new SKCanvasView[2];
    private readonly SKCanvasView[] _spacesRows = new SKCanvasView[2];
    private readonly SKRect[] _spacesChips = new SKRect[2];
    private readonly SKRect[] _modeTabs = new SKRect[3];
    private readonly float[] _headroom = new float[2];
    private readonly Label _readout;
    private readonly CarryHand[] _hands = [new(), new()];
    private readonly WellLayer[] _wells = [new(), new()];

    private PairedCursorMode _mode = PairedCursorMode.Normal;
    private PairedSpot _cursor = new(PairedSpot.Right, 0);
    private (int Side, int Box, int Slot)? _rangeAnchor;
    private Held? _held;
    private readonly bool[] _spaces = [false, false];
    private readonly int[] _spacesPage = [0, 0];
    private bool _busy;
    private MonSummary? _info;
    private int _infoVersion;
    private string? _said;
    private int _saidVersion;
    private readonly Dictionary<Guid, bool> _cannotGo = [];

    /// <summary>What is in the hand: the slots it was lifted from, on one side and box, and the
    /// slot the cursor was on then (<paramref name="Anchor"/>): a group keeps its arrangement
    /// around the cursor, and lands in it.</summary>
    private sealed record Held(int Side, int Box, IReadOnlyList<int> Slots, IReadOnlyList<SlotSummary> Pokemon, int Anchor);

    public static PairedBoxPage ForGame(IServiceProvider services)
    {
        var game = services.GetRequiredService<BoxBrowserViewModel>();
        var title = string.IsNullOrEmpty(game.ConnectedName) ? "Game" : game.ConnectedName;
        LastGame = services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId;
        return new PairedBoxPage(services, new GameSide(game, services.GetRequiredService<ISaveSessionService>(),
            services.GetRequiredService<IMonSummaryService>(), title));
    }

    /// <summary>
    /// The open save beside the Bank with a live trade running on it (Start a Live Trade, from the save's menu): a
    /// Pokémon of the save offered for trade opens the trade, and what comes over takes its slot.
    /// </summary>
    public static PairedBoxPage ForGameLive(IServiceProvider services, OnlineTradeSession trade)
    {
        var game = services.GetRequiredService<BoxBrowserViewModel>();
        var title = string.IsNullOrEmpty(game.ConnectedName) ? "Game" : game.ConnectedName;
        LastGame = services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId;
        var page = new PairedBoxPage(services, new GameSide(game, services.GetRequiredService<ISaveSessionService>(),
            services.GetRequiredService<IMonSummaryService>(), title), saveLive: true);
        page.StartTrade(trade);
        var panel = new OnlineTradePanel(page._hostGrid, trade, page.Say, page.RefreshRight, page.TradeEndedAsync);
        panel.Changed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            page._panel?.InvalidateSurface();
            page._tabs.InvalidateSurface();
        });
        page._tradePanel = panel;
        return page;
    }

    /// <summary>
    /// The Bank card: the Bank's one box with the classic Bank screen's side panel beside it, and
    /// the same cursor, modes and controls. + › Change game puts a game (or HOME) on the right.
    /// </summary>
    public static PairedBoxPage ForBank(IServiceProvider services) => new(services, new EmptySide(), bankView: true);

    public static PairedBoxPage ForHome(IServiceProvider services) =>
        new(services, new HomeSide(new HomeBankView(services.GetRequiredService<HomeTrackerService>(), services.GetRequiredService<ISaveEngine>()),
            services.GetRequiredService<IGameDataService>(), services.GetRequiredService<ISaveEngine>(), services.GetRequiredService<IMonSummaryService>()));

    /// <summary>The Transfer Bank (built already: the HOME menu builds it behind its loading screen) beside the Bank.</summary>
    public static PairedBoxPage ForTransferBank(IServiceProvider services, TransferBankView transfer) => ForReadOnly(services, transfer);

    /// <summary>The Bank beside the Pokémon not in HOME, by game.</summary>
    public static PairedBoxPage ForNotInHome(IServiceProvider services, NotInHomeView missing) => ForReadOnly(services, missing);

    /// <summary>The Bank beside the PokeLDN bank (pokeldn's Bank). With <paramref name="trade"/>, the trade
    /// screen instead: the PokeLDN bank alone, with the trade in the side panel beside it; a Pokémon picked there and
    /// offered opens the trade (<see cref="OnlineTradePanel"/>).</summary>
    public static PairedBoxPage ForPokeldnBank(IServiceProvider services, PokeldnBankView received, OnlineTradeSession? trade)
    {
        if (trade is null) return ForReadOnly(services, received);
        received.AttachTransfer(services.GetRequiredService<HomeTrackerService>(), services.GetRequiredService<ISaveEngine>());
        var left = new TransferSide(received, services.GetRequiredService<IGameDataService>(),
            services.GetRequiredService<ISaveEngine>(), services.GetRequiredService<IMonSummaryService>());
        var page = new PairedBoxPage(services, new EmptySide(), bankView: true, left: left);
        page.StartTrade(trade);
        var panel = new OnlineTradePanel(page._hostGrid, trade, page.Say, page.RefreshRight, page.TradeEndedAsync);
        panel.Changed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            page._panel?.InvalidateSurface();
            page._tabs.InvalidateSurface();
        });
        page._tradePanel = panel;
        return page;
    }

    private OnlineTradeSession? _trade;

    private readonly Grid _root;
    private View _footer;

    /// <summary>The hint bar. In a trade, the cursor modes and Swap aren't there to use, so they aren't shown.</summary>
    private View Footer(bool trading)
    {
        var desktop = PlatformFeatures.IsDesktop;
        var hints = new List<(string, string, Action?)>();
        if (!trading) hints.Add((desktop ? "LT/RT" : "ZL/ZR", "Mode", () => OnPadButton(PadButton.ZR)));
        hints.Add(("A", "Select", () => OnPadButton(PadButton.A)));
        if (!trading) hints.Add(("Y", "Swap", () => OnPadButton(PadButton.Y)));
        hints.Add(("B", "Back", () => OnPadButton(PadButton.B)));
        hints.Add((desktop ? "LB/RB" : "LR", "Box", () => OnPadButton(PadButton.R)));
        hints.Add((desktop ? "View" : "-", "Help", () => OnPadButton(PadButton.Select)));
        hints.Add((desktop ? "Menu" : "+", "Quit", () => OnPadButton(PadButton.Start)));
        return DsChrome.Footer([.. hints]);
    }

    /// <summary>The page set up for <paramref name="trade"/>: its hint bar without what a trade doesn't use.</summary>
    private void StartTrade(OnlineTradeSession trade)
    {
        _trade = trade;
        var footer = Footer(trading: true);
        _root.Children.Remove(_footer);
        Grid.SetRow(footer, 3);
        _root.Children.Add(footer);
        _footer = footer;
    }

    /// <summary>The live trade ended: why, when it wasn't ended here, then the whole trade screen closes.</summary>
    private async Task TradeEndedAsync(string why)
    {
        if (!Navigation.NavigationStack.Contains(this)) return;
        if (why != "The trade ended.") await PadMenu.ShowAsync(_hostGrid, "The trade ended", why, "OK");
        if (Navigation.NavigationStack.LastOrDefault() != this) return;
        SoundEffects.Play(SoundCue.StorageLeave);
        await Navigation.PopAsync();
    }
    private OnlineTradePanel? _tradePanel;

    /// <summary>
    /// Start a Trade for a game other than Sword/Shield: the PokeLDN bank alone, with the game and the Pokémon under
    /// the cursor in the side panel. Trade it on a Pokémon has PKForge join the Switch and trade it
    /// (<see cref="TradeFlow.FromPokeldnBankAsync"/>); what comes back takes its slot.
    /// </summary>
    public static PairedBoxPage ForPokeldnPick(IServiceProvider services, PokeldnBankView received, TradeGame game)
    {
        received.AttachTransfer(services.GetRequiredService<HomeTrackerService>(), services.GetRequiredService<ISaveEngine>());
        var left = new TransferSide(received, services.GetRequiredService<IGameDataService>(),
            services.GetRequiredService<ISaveEngine>(), services.GetRequiredService<IMonSummaryService>());
        var page = new PairedBoxPage(services, new EmptySide(), bankView: true, left: left)
        {
            _pickGame = game,
            _pickView = received,
        };
        page._pickCard = new TradeCard(page._sprites, () => MainThread.BeginInvokeOnMainThread(() => page._panel?.InvalidateSurface()));
        return page;
    }

    private TradeGame? _pickGame;
    private PokeldnBankView? _pickView;
    private TradeCard? _pickCard;

    /// <summary>The pick page's side panel: the game, what to do, and the Pokémon under the cursor.</summary>
    private void PaintPick(SKCanvas canvas, SKImageInfo surface, TradeGame game)
    {
        canvas.Clear(SKColors.Transparent);
        var unit = surface.Width / EditorPaint.DesignWidth;
        StoragePaint.WellPanel(canvas, new SKRect(0, 0, surface.Width, surface.Height), unit);
        canvas.Save();
        canvas.Scale(unit);
        var width = EditorPaint.DesignWidth;
        var height = surface.Height / unit;
        var face = BoxBrowserPage.PixelTypeface();
        const float text = 30;
        EditorPaint.PaintSection(canvas, new SKRect(0, 28, width, 92), $"Trade with {game.Name}", face, 1);
        var y = 92f;
        foreach (var line in SummaryInk.Wrap("Pick the Pokémon to trade, then choose Trade it. PKForge then links with your Switch.",
                     text, width - 64))
        {
            y += SummaryInk.Leading(text);
            SummaryInk.Draw(canvas, line, 32, SummaryInk.Center(y, text), text, EditorPaint.ExpInk);
        }
        var top = y + 40;
        EditorPaint.PaintSection(canvas, new SKRect(0, top, width, top + 64), "Selected", face, 1);
        _pickCard?.Paint(canvas, new SKRect(0, top + 64, width, Math.Min(height - 12, top + 64 + 260)), PanelEntry, _bank.Bank,
            "Move to a Pokémon to see it here.");
        canvas.Restore();
    }

    /// <summary>Trade it: PKForge joins the Switch and trades <paramref name="entry"/> with the pick page's game.</summary>
    private async Task TradePickAsync(BankEntry entry)
    {
        if (_pickGame is not { } game || _pickView is not { } view) return;
        if (!await PadMenu.ConfirmAsync(_hostGrid, $"Trade {entry.Info.Nickname}?",
                $"PKForge links with {game.Name} and offers {entry.Info.Nickname}. What comes back takes its place here.", "Trade it"))
            return;
        var said = await TradeFlow.FromPokeldnBankAsync(_hostGrid, view, entry, game);
        RefreshRight();
        if (said is not null) Say(said);
    }

    /// <summary>The PokeLDN bank read again after a trade, and shown.</summary>
    private void RefreshRight() => MainThread.BeginInvokeOnMainThread(() =>
    {
        _cursorEntry = null;
        _right.Refresh();
        _bank.Refresh();
        ClampBoxes();
        Repaint();
    });

    private static PairedBoxPage ForReadOnly(IServiceProvider services, IBankService source) =>
        new(services, new TransferSide(source, services.GetRequiredService<IGameDataService>(),
            services.GetRequiredService<ISaveEngine>(), services.GetRequiredService<IMonSummaryService>()));

    /// <summary>The document of the game last opened here.</summary>
    internal static string? LastGame { get; private set; }

    /// <param name="left">The left side when it is not the Bank (the PokeLDN bank, on the trade screen).</param>
    /// <param name="saveLive">A live trade with the save (<see cref="ForGameLive"/>): the live trade screen's layout, the
    /// save's box where the PokeLDN bank's is and the trade's panel beside it; the Bank side is left out.</param>
    private PairedBoxPage(IServiceProvider services, PairedSide right, bool bankView = false, BankSide? left = null, bool saveLive = false)
    {
        _bankView = bankView;
        _saveLive = saveLive;
        _services = services;
        _sprites = services.GetRequiredService<ISpriteService>();
        _bank = left ?? new BankSide(services.GetRequiredService<IBankService>(), services.GetRequiredService<IGameDataService>(),
            services.GetRequiredService<ISaveEngine>(), services.GetRequiredService<IMonSummaryService>());
        _right = right;
        if (right.Kind == PairedSideKind.Empty) _cursor = new PairedSpot(PairedSpot.Left, 0);
        if (right is GameSide game) right.Box = Math.Clamp(game.ViewModel.BoxIndex, 0, right.BoxCount - 1);
        if (bankView || saveLive)
        {
            _panel = new SKCanvasView { InputTransparent = true };
            _panel.PaintSurface += PaintGuard.Wrap("PairedBoxPage.Panel", PaintPanel);
            if (bankView)
                _monPanel = new BankMonPanel(_bank.Bank, _sprites, services.GetRequiredService<IGameDataService>(), () => _panel.InvalidateSurface());
        }
        Title = "Pokémon";
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = UiTokens.Housing;

        // The top bar: the three cursor-mode tabs between LT and RT (ZL and ZR).
        _tabs = new SKCanvasView { HeightRequest = Design(74), EnableTouchEvents = true };
        _tabs.PaintSurface += PaintGuard.Wrap("PairedBoxPage.Tabs", PaintTabs);
        _tabs.Touch += TouchTabs;

        var columns = new Grid
        {
            Padding = new Thickness(Design(40), Design(6), Design(40), Design(4)),
            ColumnSpacing = Design(36),
            // The Bank view keeps the classic Bank's proportions: the box, then the narrower panel.
            ColumnDefinitions = bankView || saveLive
                ? [new(new GridLength(1072, GridUnitType.Star)), new(new GridLength(740, GridUnitType.Star))]
                : [new(GridLength.Star), new(GridLength.Star)],
        };
        if (saveLive)
        {
            // The save's box first, then the trade's panel; the Bank side is built but not shown.
            columns.Add(BuildSide(PairedSpot.Right), 0, 0);
            BuildSide(PairedSpot.Left);
            columns.Add(PanelSide(), 1, 0);
        }
        else
            for (var i = 0; i < 2; i++) columns.Add(BuildSide(i), i, 0);

        _readout = Kit.LcdLabel(UiTokens.TextBody);
        _readout.FontFamily = DsChrome.PixelFont;
        var readoutHost = Kit.LcdPanel(_readout, padding: 6);
        readoutHost.Margin = new Thickness(12, 0, 12, 6);

        var footer = Footer(trading: false);

        var body = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            Children = { _tabs, columns },
        };
        Grid.SetRow(columns, 1);
        var root = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
            Children = { DsChrome.TitleBar("Pokémon"), new Grid { Children = { DsChrome.GridBackground(), body } }, readoutHost, footer },
        };
        Grid.SetRow((View)root.Children[1], 1);
        Grid.SetRow(readoutHost, 2);
        Grid.SetRow(footer, 3);
        _root = root;
        _footer = footer;
        _hostGrid = new Grid { Children = { root } };
        Content = _hostGrid;
        LoadInfo();
    }

    /// <summary>One side as the app's box view: its source in the outer top corner, the box
    /// banner, the box, and the Box Spaces button centred under it (Down from the bottom row).</summary>
    private View BuildSide(int index)
    {
        var title = new SKCanvasView { HeightRequest = Design(42), Margin = new Thickness(0, 0, 0, Design(4)) };
        title.PaintSurface += PaintGuard.Wrap("PairedBoxPage.Title", (_, a) => PaintTitle(index, a));
        var spaces = new SKCanvasView { HeightRequest = Design(58), Margin = new Thickness(0, Design(2), 0, 0), EnableTouchEvents = true };
        spaces.PaintSurface += PaintGuard.Wrap("PairedBoxPage.Spaces", (_, a) => PaintSpacesButton(index, a));
        spaces.Touch += (_, a) => TouchSpacesButton(index, a);
        var bar = new SKCanvasView { HeightRequest = Design(HeaderDesignHeight), EnableTouchEvents = true };
        bar.PaintSurface += PaintGuard.Wrap("PairedBoxPage.Bar", (_, a) => PaintBar(index, a));
        bar.Touch += (_, a) => TouchBar(index, a);
        var box = new SKCanvasView { EnableTouchEvents = true };
        box.PaintSurface += PaintGuard.Wrap("PairedBoxPage.Box", (_, a) => PaintBox(index, a));
        box.Touch += (_, a) => TouchBox(index, a);
        _titles[index] = title;
        _spacesRows[index] = spaces;
        _bars[index] = bar;
        _boxes[index] = box;
        _frames[index] = new FrameInvalidator(box);
        var side = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Children = { title, bar, box, spaces },
        };
        Grid.SetRow(bar, 1);
        Grid.SetRow(box, 2);
        Grid.SetRow(spaces, 3);
        // The Bank view: the classic side panel where the second box would be.
        return index == PairedSpot.Right && _bankView ? PanelSide() : side;
    }

    /// <summary>The side panel (the Bank's, or a live trade's) where the second box would be, level with the box.</summary>
    private Grid PanelSide()
    {
        var panelSide = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            Children = { new BoxView { HeightRequest = Design(42), Margin = new Thickness(0, 0, 0, Design(4)), Color = Colors.Transparent }, _panel! },
        };
        _panel!.Margin = new Thickness(0, 0, 0, Design(60));
        Grid.SetRow(_panel, 1);
        return panelSide;
    }

    // ── The Bank view's side panel ───────────────────────────────────────────

    private readonly bool _bankView;
    private readonly bool _saveLive;
    // A live trade with the save: the Pokémon under the cursor, as the trade panel shows it (read once per slot).
    private readonly TradeScreen.ScreenBank _cursorBank = new();
    private (int Box, int Slot, BankEntry? Entry)? _cursorEntry;
    private readonly SKCanvasView? _panel;
    private readonly BankMonPanel? _monPanel;
    private IDispatcherTimer? _factTimer;

    /// <summary>The Bank entry the panel shows: the one under the cursor (none on the banner, Box Spaces, or an empty slot).</summary>
    private BankEntry? PanelEntry => _saveLive ? SaveEntry()
        : _cursor is { Side: PairedSpot.Left, InGrid: true } && !_spaces[PairedSpot.Left] ? _bank.Entry(_bank.Box, _cursor.Slot) : null;

    /// <summary>The save's Pokémon under the cursor, for the trade panel (none on the banner, Box Spaces or an empty slot).</summary>
    private BankEntry? SaveEntry()
    {
        if (_cursor is not { Side: PairedSpot.Right, InGrid: true } || _spaces[PairedSpot.Right]) return null;
        var (box, slot) = (_right.Box, _cursor.Slot);
        if (_cursorEntry is { } known && known.Box == box && known.Slot == slot) return known.Entry;
        BankEntry? entry = null;
        if (_right.Read(box, slot) is { } mon
            && _services.GetRequiredService<ISaveEngine>().TryDescribeEntity(mon.Data, _right.Title, mon.Format) is { } info)
            entry = _cursorBank.Put(new TradeScreen.Mon(mon.Data, info));
        _cursorEntry = (box, slot, entry);
        return entry;
    }

    private void PaintPanel(object? sender, SKPaintSurfaceEventArgs args)
    {
        if (_tradePanel is not null)
        {
            _tradePanel.PaintSummary(args.Surface.Canvas, args.Info, PanelEntry, _saveLive ? _cursorBank : _bank.Bank);
            return;
        }
        if (_pickGame is { } game)
        {
            PaintPick(args.Surface.Canvas, args.Info, game);
            return;
        }
        if (_monPanel is null) return;
        var box = _bank.Box;
        _monPanel.Paint(args.Surface.Canvas, args.Info, PanelEntry, _bank.BoxName(box), _bank.Slots(box).Count(s => s.Species is not null));
    }

    /// <summary>A new Pokédex entry every little while, as on the Bank screen.</summary>
    private void RotateFact(object? sender, EventArgs e)
    {
        if (PanelEntry is null) return;
        _monPanel?.NextFact();
        _panel?.InvalidateSurface();
    }

    /// <summary>The mode's colour: the pointer's and the line under the name label's. Swap is the
    /// app's move hand (blue), Range the marking hand (green), Normal red as HOME's.</summary>
    private SKColor ModeColor => ColorOf(_mode);

    private static SKColor ColorOf(PairedCursorMode mode) => mode switch
    {
        PairedCursorMode.Swap => new SKColor(0x3A, 0x8C, 0xF5),
        PairedCursorMode.Normal => new SKColor(0xE8, 0x3A, 0x48),
        _ => Pksm.CursorGreen,
    };

    private PairedSide Side(int index) => index == PairedSpot.Left ? _bank : _right;

    private bool HasRight => _right.Kind != PairedSideKind.Empty;

    private BoxBrowserViewModel Game => ((GameSide)_right).ViewModel;

    // The PC sound plays when the screen opens, not each time it shows again after another page.
    private bool _entered;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_entered)
        {
            _entered = true;
            SoundEffects.Play(SoundCue.StorageEnter);
        }
        MusicMenu.Enter(MusicPlace.Bank);
        _services.GetService<GamepadRouter>()?.Push(this);
        if (_right is GameSide game) game.ViewModel.PropertyChanged += OnGameChanged;
        if (_services.GetService<HomeTrackerService>() is { } tracking) tracking.Changed += OnHomeSyncChanged;
        _bank.Bank.Changed += OnBankChanged;
        _right.Refresh();
        _cannotGo.Clear();
        _monPanel?.Forget(); // an edit made on another screen shows here
        ClampBoxes();
        Repaint();
        LoadInfo();
        if (_bankView)
        {
            _factTimer ??= Dispatcher.CreateTimer();
            _factTimer.Interval = TimeSpan.FromSeconds(14);
            _factTimer.Tick -= RotateFact;
            _factTimer.Tick += RotateFact;
            _factTimer.Start();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        MusicMenu.Leave(MusicPlace.Bank);
        _services.GetService<GamepadRouter>()?.Remove(this);
        _factTimer?.Stop();
        if (_services.GetService<HomeTrackerService>() is { } tracking) tracking.Changed -= OnHomeSyncChanged;
        _bank.Bank.Changed -= OnBankChanged;
        if (_right is GameSide game) game.ViewModel.PropertyChanged -= OnGameChanged;
        // Leaving the page (not opening a summary over it) ends a trade running on it.
        if (_trade is { } trade)
            Dispatcher.Dispatch(() =>
            {
                if (Navigation.NavigationStack.Contains(this) || trade.Ended is not null) return;
                _ = trade.DisposeAsync().AsTask();
            });
    }

    private int _bankRepaintQueued;

    /// <summary>
    /// The Bank changed under this screen (a sync brought Pokémon in from another PC): it shows that at once.
    /// A burst of changes repaints once; a move under way repaints when it ends, so it is left to finish.
    /// </summary>
    private void OnBankChanged()
    {
        if (Interlocked.Exchange(ref _bankRepaintQueued, 1) == 1) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Interlocked.Exchange(ref _bankRepaintQueued, 0);
            if (_busy) return;
            ClampBoxes();
            Repaint();
            LoadInfo();
        });
    }

    /// <summary>A HOME check or one Pokémon's refresh finished: the sync badges follow.</summary>
    private void OnHomeSyncChanged() => MainThread.BeginInvokeOnMainThread(Repaint);

    private void OnGameChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(BoxBrowserViewModel.VisibleSlots) or nameof(BoxBrowserViewModel.Save))) return;
        _cursorEntry = null;
        Repaint();
        _panel?.InvalidateSurface();
    }

    private void ClampBoxes()
    {
        _bank.Box = Math.Clamp(_bank.Box, 0, _bank.BoxCount - 1);
        _right.Box = Math.Clamp(_right.Box, _right is GameSide { HasParty: true } ? PairedStorage.PartyBox : 0, _right.BoxCount - 1);
    }

    /// <summary>True when side <paramref name="index"/> shows the game's party.</summary>
    /// <summary>The save's box and slot for a cell of the game's box (the game is always on the right).</summary>
    private (int Box, int Slot) GameAt(int box, int cell) => _right is GameSide game ? game.Engine(box, cell) : (box, cell);

    /// <summary>Whether a cell of the side's box is a place: the party's row, or a smaller box's block.</summary>
    private bool Usable(int index, int cell) => Side(index) is not GameSide game || game.Has(game.Box, cell);

    /// <summary>The right side's box shape when it is a game's box smaller than the grid.</summary>
    private BoxShape? RightShape => _right is GameSide { Box: >= 0 } game ? game.Shape : null;

    /// <summary>The side's box drawn as its own smaller grid (a Game Boy save's), or null for the full grid.</summary>
    private BoxShape? ShapeOf(int index) =>
        !_spaces[index] && Side(index) is GameSide { Box: >= 0, Shape: { IsFull: false } shape } ? shape : null;

    /// <summary>How many Pokémon one of the side's boxes holds (20 in a Game Boy save's).</summary>
    private static int Capacity(PairedSide side) => side is GameSide game ? game.Shape.Size : PairedStorage.SlotsPerBox;

    private bool ShowsParty(int index) => Side(index) is GameSide { HasParty: true, Box: PairedStorage.PartyBox };

    private void Repaint()
    {
        _tabs.InvalidateSurface();
        for (var i = 0; i < 2; i++)
        {
            _titles[i].InvalidateSurface();
            _spacesRows[i].InvalidateSurface();
            _bars[i].InvalidateSurface();
            _boxes[i].InvalidateSurface();
        }
        _panel?.InvalidateSurface();
        UpdateReadout();
    }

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
                MoveCursor(-1, 0); // on the banner row: onto its ‹ arrow (A presses it)
                return true;
            case PadButton.Right:
                MoveCursor(1, 0);
                return true;
            // The bumpers page boxes; the triggers pick the cursor mode (never the other way round).
            case PadButton.L: ChangeBox(_cursor.Side, -1); return true;
            case PadButton.R: ChangeBox(_cursor.Side, 1); return true;
            // A trade has no cursor modes: the triggers do nothing there.
            case PadButton.ZL: if (_tradePanel is null) SetMode(PairedStorage.Next(_mode, -1)); return true;
            case PadButton.ZR: if (_tradePanel is null) SetMode(PairedStorage.Next(_mode, 1)); return true;
            case PadButton.A: _ = ConfirmAsync(); return true;
            case PadButton.Y: _ = SwapAsync(); return true;
            case PadButton.B:
                if (_held is not null) { PutBack(); return true; }
                if (_rangeAnchor is not null) { _rangeAnchor = null; SoundEffects.Play(SoundCue.Back); Repaint(); return true; }
                SoundEffects.Play(SoundCue.StorageLeave);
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
        var was = _cursor;
        _cursor = PairedStorage.Step(_cursor, dx, dy, HasRight, ShowsParty(PairedSpot.Right), RightShape);
        // A live trade with the save shows only the save: the cursor stays on it.
        if (_saveLive && _cursor.Side == PairedSpot.Left) _cursor = was;
        if (_cursor != was) SoundEffects.Play(SoundCue.CursorMove);
        Repaint();
        LoadInfo();
    }

    /// <summary>The tabs, the pointer and the name label's line change colour: nothing covers the screen to say so.</summary>
    private void SetMode(PairedCursorMode mode)
    {
        if (mode == _mode) return;
        _mode = mode;
        _rangeAnchor = null;
        SoundEffects.Play(SoundCue.ModeChange);
        Repaint();
    }

    private void ChangeBox(int side, int delta)
    {
        var s = Side(side);
        // A game with a party pages through it as its box screen does: after the last box comes
        // the party, then the first box again.
        var first = s is GameSide { HasParty: true } ? PairedStorage.PartyBox : 0;
        var count = s.BoxCount - first;
        if (count <= 1) return;
        s.Box = ((s.Box - first + delta) % count + count) % count + first;
        SoundEffects.Play(SoundCue.BoxChange);
        if (_cursor.Side == side && _cursor.InGrid && ShowsParty(side))
            _cursor = _cursor with { Slot = PairedStorage.PartyCell(_cursor.Slot % PairedStorage.Columns) };
        else if (_cursor.Side == side && _cursor.InGrid && side == PairedSpot.Right && RightShape is { } shape && !shape.Has(_cursor.Slot))
            _cursor = _cursor with { Slot = shape.Nearest(_cursor.Slot) };
        if (_rangeAnchor is { } anchor && anchor.Side == side) _rangeAnchor = null;
        _hands[side].Reset();
        Repaint();
        LoadInfo();
    }

    /// <summary>A word for the player, in the readout under the boxes (never over them); the
    /// Pokémon under the cursor comes back after a few seconds.</summary>
    private void Say(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _said = text;
        var version = ++_saidVersion;
        UpdateReadout();
        Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(4), () =>
        {
            if (version != _saidVersion) return;
            _said = null;
            UpdateReadout();
        });
    }

    // ── Picking up, putting down ─────────────────────────────────────────────

    private async Task ConfirmAsync()
    {
        // A on the banner renames the box where the side can; elsewhere (and on the Box Spaces
        // icon) it opens Box Spaces.
        if (_cursor.Slot is PairedSpot.PrevArrow or PairedSpot.NextArrow)
        {
            ChangeBox(_cursor.Side, _cursor.Slot == PairedSpot.PrevArrow ? -1 : 1);
            return;
        }
        if (_cursor.Slot == PairedSpot.Banner && CanRename(_cursor.Side))
        {
            SoundEffects.Play(SoundCue.Confirm);
            await RenameAsync(_cursor.Side);
            return;
        }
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
                    SoundEffects.Play(SoundCue.Confirm);
                    Say("Move to the far corner, then A.");
                    Repaint();
                    return;
                }
                var slots = PairedStorage.Rectangle(anchor.Slot, _cursor.Slot);
                _rangeAnchor = null;
                // The cursor goes to the rectangle's first slot (its top-left): the group is held from there.
                _cursor = _cursor with { Slot = slots[0] };
                PickUp(slots);
                LoadInfo();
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
        _held = new Held(_cursor.Side, side.Box, full, [.. full.Select(s => box[s])], _cursor.Slot);
        SoundEffects.Play(SoundCue.PickUp);
        Repaint();
    }

    private void PutBack()
    {
        if (_held is not null) SoundEffects.Play(SoundCue.PutDown);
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
            SoundEffects.Play(SoundCue.Error);
            Say(refusal);
            return;
        }
        // Put down where it was lifted: nothing moves.
        if (held.Side == _cursor.Side && held.Box == to.Box && _cursor.Slot == held.Anchor
            && (held.Slots.Count > 1 || held.Slots[0] == _cursor.Slot))
        {
            PutBack();
            return;
        }
        if (PartyRefusal(held, to) is { } partyRule)
        {
            SoundEffects.Play(SoundCue.Error);
            Say(partyRule);
            return;
        }
        _busy = true;
        string? message = null;
        var failed = false;
        try
        {
            message = held.Slots.Count == 1
                ? await MoveOneAsync(held, from, to, to.Box, _cursor.Slot, swap)
                : await MoveGroupAsync(held, from, to, to.Box, _cursor.Slot);
            if (message is not null) Say(message);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            AppLog.Error("paired", "A move failed", error);
            Say(ErrorText.Plain(error));
            failed = true;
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
        SoundEffects.Play(failed ? SoundCue.Error : MoveSound(held, from, to, message));
    }

    /// <summary>
    /// The sound of a finished move: the put-down sound wherever it landed (as putting it back
    /// where it was), the error sound when it did not happen. Whether it moved is read from where it was lifted (HOME's never changes:
    /// its word says).
    /// </summary>
    private SoundCue MoveSound(Held held, PairedSide from, PairedSide to, string? message)
    {
        var route = PairedStorage.Route(from.Kind, to.Kind);
        bool landed;
        if (route == PairedRoute.HomeToBank)
            landed = message is not null && (message.Contains("HOME keeps its own", StringComparison.Ordinal)
                || message.Contains("up to date with HOME", StringComparison.Ordinal));
        else
        {
            var now = Side(held.Side).Slots(held.Box)[held.Slots[0]];
            var was = held.Pokemon[0];
            landed = now.Species != was.Species || now.Nickname != was.Nickname;
        }
        // Wherever it lands (another slot, the other side, back where it was) it sounds the same.
        return landed ? SoundCue.PutDown : SoundCue.Error;
    }

    // ── The party's rules, as the games keep them ───────────────────────────

    private int PartyCount => _right is GameSide game ? game.PartyCount : 0;

    /// <summary>
    /// Why the held Pokémon cannot go to <paramref name="to"/>'s shown box for the party's sake,
    /// or null. The party never empties, never takes a seventh, and Pokémon join it at the end;
    /// a group is put in or taken out of it, not shuffled inside it.
    /// </summary>
    private string? PartyRefusal(Held held, PairedSide to)
    {
        var fromParty = held.Side == PairedSpot.Right && held.Box == PairedStorage.PartyBox && _right is GameSide;
        var toParty = to is GameSide && to.Box == PairedStorage.PartyBox;
        if (fromParty && toParty)
            return held.Slots.Count > 1 ? "Reorder the party one Pokémon at a time." : null;
        if (toParty)
        {
            // Onto a party Pokémon from the game's own boxes the two trade places; else they join the end.
            var trades = held.Slots.Count == 1 && Side(held.Side) is GameSide && to.Slots(to.Box)[_cursor.Slot].Species is not null;
            if (trades) return PartyCount >= PairedStorage.PartySize ? "The party is full: put one of its Pokémon in a box first to swap." : null;
            if (Side(held.Side) is not GameSide && to.Slots(to.Box)[_cursor.Slot].Species is not null)
                return "Put it on an empty place in the party: Pokémon join the party at the end.";
            var room = PairedStorage.PartySize - PartyCount;
            return held.Slots.Count > room
                ? room == 0 ? "The party is full." : $"The party has room for {room} more."
                : null;
        }
        if (fromParty)
        {
            // Swapped with a box Pokémon of the same game, one comes back in.
            var comesBack = held.Slots.Count == 1 && to is GameSide && to.Slots(to.Box)[_cursor.Slot].Species is not null;
            if (comesBack && PartyCount >= PairedStorage.PartySize) return "The party is full: put one of its Pokémon in a box first to swap.";
            if (!comesBack && PartyCount - held.Slots.Count < 1) return "The party needs at least one Pokémon.";
            if (to is not GameSide && to.Slots(to.Box)[_cursor.Slot].Species is not null && held.Slots.Count == 1)
                return "Put it on an empty slot: the party and the Bank don't swap.";
        }
        return null;
    }

    /// <summary>The party places Pokémon from outside it take: the next free ones, from the end of the party.</summary>
    private IReadOnlyList<(int Box, int Slot)> PartyAppend(int count) =>
        [.. Enumerable.Range(PartyCount, count).Select(i => (PairedStorage.PartyBox, i))];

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
                var source = GameAt(held.Box, fromSlot);
                var destination = GameAt(toBox, toSlot);
                // A box Pokémon onto a party one: the save only swaps them the other way round
                // (the party's goes to the box slot, the box's joins the party).
                if (target is not null && destination.Box == PairedStorage.PartyBox && source.Box != PairedStorage.PartyBox)
                    (source, destination) = (destination, source);
                var ok = await Game.RunMutationAsync(session =>
                {
                    session.MoveSlot(source.Box, source.Slot, destination.Box, destination.Slot);
                    return new GenerationOutcome(true, target is null ? "Moved." : "Swapped.");
                }, Math.Max(0, destination.Slot), changeDescription: $"Move {held.Pokemon[0].Nickname}: {BoxBrowserViewModel.SlotLabel(source.Box, source.Slot)} -> {BoxBrowserViewModel.SlotLabel(destination.Box, destination.Slot)}",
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
                if (toBox == PairedStorage.PartyBox) return await SendToGameAsync([entry], PartyAppend(1));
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
                // Already in the Bank: HOME's newer data is merged into its Bank copy, where it is
                // (its met data stays); no second copy.
                if (tracking.Store.Links().FirstOrDefault(l => l.Tracker == tracker && l.DocumentId == HomeLink.BankDocument) is { } bankLink
                    && await tracking.FindCopyAsync(bankLink) is not null)
                {
                    var (_, said) = await tracking.MergeFromHomeAsync(bankLink);
                    return said;
                }
                if (tracking.CopyToBank(info) is not { } added) return "This HOME Pokémon could not be copied.";
                if (added.Box != toBox || added.Slot != toSlot) _bank.Bank.Move(added.Id, toBox, toSlot);
                return $"{info.Nickname} copied from HOME (HOME keeps its own).";
            }
            case PairedRoute.WithinPokeldn when from is TransferSide { Received: { } within } ldn:
            {
                var moving = ldn.Entry(held.Box, fromSlot)!;
                if (within.PathOf(moving.Id) is null) return "The Transfer Bank's Pokémon stay in their own boxes.";
                if (toBox >= within.OwnBoxCount) return "Those are the Transfer Bank's boxes.";
                if (ldn.Entry(toBox, toSlot) is { } there)
                {
                    if (within.PathOf(there.Id) is null) return "That slot is the Transfer Bank's.";
                    within.Place([(moving.Id, toBox, toSlot), (there.Id, held.Box, fromSlot)]);
                }
                else within.Move(moving.Id, toBox, toSlot);
                return null;
            }
            case PairedRoute.BankToPokeldn when to is TransferSide { Received: { } into }:
            {
                if (target is not null) return "Put it on an empty slot: the Bank and the PokeLDN bank don't swap.";
                if (toBox >= into.OwnBoxCount) return "Those are the Transfer Bank's boxes.";
                return MoveToPokeldn(into, _bank.Entry(held.Box, fromSlot)!, toBox, toSlot);
            }
            case PairedRoute.PokeldnToBank when from is TransferSide { Received: { } outOf } ldn:
            {
                if (target is not null) return "Put it on an empty Bank slot: the Bank and the PokeLDN bank don't swap.";
                var entry = ldn.Entry(held.Box, fromSlot)!;
                // The Transfer Bank's, in a trade: a copy, as from the Transfer Bank.
                if (outOf.PathOf(entry.Id) is null) return CopyTransferToBank(ldn, entry, toBox, toSlot);
                return MoveFromPokeldn(outOf, entry, toBox, toSlot);
            }
            case PairedRoute.TransferToBank:
            {
                if (target is not null) return "Put the copy in an empty Bank slot.";
                if (_right is not TransferSide transfer || transfer.Entry(held.Box, fromSlot) is not { } entry) return null;
                return CopyTransferToBank(transfer, entry, toBox, toSlot);
            }
            default:
                return PairedStorage.Refusal(from.Kind, to.Kind);
        }
    }

    /// <summary>
    /// A group lands in the arrangement it was lifted in, around the cursor (into the party: at
    /// its end); all of it or none.
    /// </summary>
    private async Task<string?> MoveGroupAsync(Held held, PairedSide from, PairedSide to, int toBox, int toSlot)
    {
        var toParty = to is GameSide && toBox == PairedStorage.PartyBox;
        List<int> landing;
        if (toParty) landing = [.. Enumerable.Range(PartyCount, held.Slots.Count).Select(PairedStorage.PartyCell)];
        else
        {
            if (PairedStorage.Shifted(held.Slots, held.Anchor, toSlot) is not { } shifted)
                return "The group doesn't fit there: it keeps its shape, so move the cursor further in.";
            var slots = to.Slots(toBox);
            var lifted = held.Side == _cursor.Side && held.Box == toBox ? held.Slots.ToHashSet() : [];
            if (shifted.Any(s => slots[s].Species is not null && !lifted.Contains(s)))
                return "Every place under the group must be empty.";
            if (shifted.Any(s => !Usable(_cursor.Side, s)))
                return "The group doesn't fit there.";
            landing = [.. shifted];
        }
        var targets = landing.Select(s => (toBox, s)).ToList();
        switch (PairedStorage.Route(from.Kind, to.Kind))
        {
            case PairedRoute.WithinBank:
                _bank.Bank.Place([.. held.Slots.Select((s, i) => (_bank.Entry(held.Box, s)!.Id, toBox, landing[i]))]);
                return $"Moved {held.Slots.Count} Pokémon.";
            case PairedRoute.WithinGame:
            {
                var sameBox = held.Box == toBox;
                var fromParty = held.Box == PairedStorage.PartyBox;
                // The order the one-by-one moves go in: the far end first when the group slides in
                // its own box; out of the party from the first one, each time one less, as it closes up.
                var order = sameBox ? PairedStorage.MoveOrder(held.Slots, landing)
                    : fromParty ? [.. Enumerable.Range(0, held.Slots.Count).OrderBy(i => held.Slots[i])]
                    : (IReadOnlyList<int>)[.. Enumerable.Range(0, held.Slots.Count)];
                var ok = await Game.RunMutationAsync(session =>
                {
                    var left = 0;
                    foreach (var i in order)
                    {
                        var (box, slot) = GameAt(held.Box, held.Slots[i]);
                        if (fromParty) slot -= left++;
                        var destination = toParty ? (PairedStorage.PartyBox, 0) : GameAt(toBox, landing[i]);
                        session.MoveSlot(box, slot, destination.Item1, destination.Item2);
                    }
                    return new GenerationOutcome(true, $"Moved {held.Slots.Count} Pokémon.");
                }, Math.Max(0, landing[0]), changeDescription: $"Move {held.Slots.Count} Pokémon", action: SaveAction.Move);
                return ok ? null : Game.Status;
            }
            case PairedRoute.GameToBank:
                return await DepositAsync([.. held.Slots.Select(s => (held.Box, s))], targets);
            case PairedRoute.BankToGame:
                return await SendToGameAsync([.. held.Slots.Select(s => _bank.Entry(held.Box, s)!)],
                    toParty ? PartyAppend(held.Slots.Count) : targets);
            case PairedRoute.WithinPokeldn when from is TransferSide { Received: { } within } ldn:
            {
                var moving = held.Slots.Select(s => ldn.Entry(held.Box, s)!).ToList();
                if (moving.Any(e => within.PathOf(e.Id) is null)) return "The Transfer Bank's Pokémon stay in their own boxes.";
                if (toBox >= within.OwnBoxCount) return "Those are the Transfer Bank's boxes.";
                within.Place([.. moving.Select((e, i) => (e.Id, toBox, landing[i]))]);
                return $"Moved {held.Slots.Count} Pokémon.";
            }
            case PairedRoute.BankToPokeldn or PairedRoute.PokeldnToBank:
            {
                // One at a time: each is written before the next, and one that can't go stops the rest.
                var entries = held.Slots.Select(s => ((BankSide)from).Entry(held.Box, s)).ToList();
                for (var i = 0; i < entries.Count; i++)
                {
                    if (entries[i] is not { } entry) continue;
                    string? said;
                    if (to is TransferSide { Received: { } into })
                        said = toBox >= into.OwnBoxCount ? "Those are the Transfer Bank's boxes." : MoveToPokeldn(into, entry, toBox, landing[i]);
                    else if (from is TransferSide { Received: { } outOf } ldn)
                        said = outOf.PathOf(entry.Id) is null ? CopyTransferToBank(ldn, entry, toBox, landing[i]) : MoveFromPokeldn(outOf, entry, toBox, landing[i]);
                    else said = null;
                    if (said is not null && !said.Contains("copied", StringComparison.Ordinal)) return said;
                }
                return $"Moved {held.Slots.Count} Pokémon.";
            }
            case PairedRoute.TransferToBank when _right is TransferSide transfer:
            {
                var said = "";
                for (var i = 0; i < held.Slots.Count; i++)
                    if (transfer.Entry(held.Box, held.Slots[i]) is { } entry)
                        said = CopyTransferToBank(transfer, entry, toBox, landing[i]);
                return held.Slots.Count == 1 ? said : $"{held.Slots.Count} copies put in the Bank ({transfer.Title} keeps them).";
            }
            case PairedRoute.HomeToBank:
            {
                // Each one in turn: a new one is copied, one already in the Bank is brought up to
                // date there. One that cannot come does not stop the rest.
                var (copied, updated, left) = (0, 0, 0);
                for (var i = 0; i < held.Slots.Count; i++)
                {
                    _held = held with { Slots = [held.Slots[i]], Pokemon = [held.Pokemon[i]] };
                    var said = await MoveOneAsync(_held, from, to, toBox, landing[i], swap: false) ?? "";
                    if (said.Contains("copied from HOME", StringComparison.Ordinal)) copied++;
                    else if (said.Contains("up to date with HOME", StringComparison.Ordinal)) updated++;
                    else left++;
                }
                var parts = new List<string>();
                if (copied > 0) parts.Add($"{copied} copied from HOME");
                if (updated > 0) parts.Add($"{updated} brought up to date in the Bank");
                if (left > 0) parts.Add($"{left} left as they were");
                return string.Join(", ", parts) + " (HOME keeps its own).";
            }
            default:
                return PairedStorage.Refusal(from.Kind, to.Kind);
        }
    }

    /// <summary>A Bank Pokémon moved into the PokeLDN bank: its file written there, then it leaves the Bank. Null when it moved.</summary>
    private string? MoveToPokeldn(PokeldnBankView into, BankEntry entry, int toBox, int toSlot)
    {
        if (_bank.Bank.LockedBoxes.Contains(entry.Box)) return "That Bank box is locked.";
        var (data, format, refusal) = TradeFlow.ForPokeldnBank(_services.GetRequiredService<ISaveEngine>(), entry, _bank.Bank.GetData(entry.Id));
        if (data is null) return refusal;
        try
        {
            var added = into.Add(data, entry.Info with { Format = format });
            into.Move(added.Id, toBox, toSlot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"{entry.Info.Nickname} couldn't go to the PokeLDN bank: {error.Message}";
        }
        _bank.Bank.Remove(entry.Id);
        return null;
    }

    /// <summary>A PokeLDN bank Pokémon moved into the Bank: it joins the Bank, then its file is deleted. Null when it moved.</summary>
    private string? MoveFromPokeldn(PokeldnBankView outOf, BankEntry entry, int toBox, int toSlot)
    {
        var added = _bank.Bank.Add(outOf.GetData(entry.Id), entry.Info);
        if (added.Box != toBox || added.Slot != toSlot) _bank.Bank.Move(added.Id, toBox, toSlot);
        try { outOf.Remove(entry.Id); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"{entry.Info.Nickname} is in the Bank, but its file couldn't be deleted from the PokeLDN bank: {error.Message}";
        }
        return null;
    }

    /// <summary>A copy from the Transfer Bank or Not in HOME into a Bank slot: the copy is new data,
    /// so Hardcore mode's no-duplicates rule applies.</summary>
    private string CopyTransferToBank(TransferSide transfer, BankEntry entry, int toBox, int toSlot)
    {
        if (HardcoreMode.Blocks(SaveAction.Duplicate, out var reason)) return reason;
        var added = _bank.Bank.Add(transfer.Source.GetData(entry.Id), entry.Info);
        if (added.Box != toBox || added.Slot != toSlot) _bank.Bank.Move(added.Id, toBox, toSlot);
        return transfer switch
        {
            { Missing: not null } => $"{entry.Info.Nickname} copied to the Bank (its game keeps it).",
            { Received: not null } => $"{entry.Info.Nickname} copied to the Bank (the PokeLDN bank keeps it).",
            _ => $"{entry.Info.Nickname} copied to the Bank (the Transfer Bank keeps it).",
        };
    }

    /// <summary>Offers a PokeLDN bank Pokémon in the trade running here: made the live game's and checked first, so
    /// one that wouldn't be legal there is never sent.</summary>
    private async Task OfferForTradeAsync(PokeldnBankView received, BankEntry entry)
    {
        var engine = _services.GetRequiredService<ISaveEngine>();
        var legality = _services.GetRequiredService<ILegalityService>();
        var game = _trade!.Game;
        var (record, refusal) = await Task.Run(() => TradeFlow.ForGame(engine, legality, entry, received.GetData(entry.Id), game));
        if (record is null)
        {
            await PadMenu.ShowAsync(_hostGrid, "It can't be traded", refusal ?? $"{entry.Info.Nickname} can't go to {game.Name}.", "OK");
            return;
        }
        var format = game.Format;
        _tradePanel!.Offer(record, entry.Info, async got =>
        {
            // What came over joins pokeldn's Bank and takes the offered one's slot.
            var kept = received.Keep(got, "." + format.ToLowerInvariant(), "PKForge trade");
            await received.SwapInAsync(entry.Id, kept);
            var name = engine.TryDescribeEntity(got, game.Name, format)?.Nickname ?? "It";
            return $"{name} is in the PokeLDN bank.";
        });
    }

    /// <summary>Offers a Pokémon of the open save in the live trade running here; what comes over takes its slot (box -1:
    /// the party). A locked one stays.</summary>
    private async Task OfferFromSaveAsync(ISaveEngineSession session, int box, int slot, string nickname)
    {
        var game = _trade!.Game;
        if (HardcoreMode.Blocks(SaveAction.Move, out var blocked))
        {
            Say(blocked);
            return;
        }
        var documentId = _services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId;
        if (documentId is not null && _services.GetService<ProtectionStore>() is { } protection
            && !protection.CanRelease(documentId, box, slot, session.GetRngInfo(box, slot).Pid))
        {
            Say($"{nickname} is locked. Unlock it first.");
            return;
        }
        var export = session.ExportSlot(box, slot);
        var engine = _services.GetRequiredService<ISaveEngine>();
        if (engine.TryDescribeEntity(export.Data, Game.ConnectedName, export.Format) is not { } info)
        {
            Say($"{nickname} couldn't be read.");
            return;
        }
        var bank = _services.GetRequiredService<IBankService>();
        var save = Game;
        _tradePanel!.Offer(export.Data, info,
            got => TradeFlow.IntoSaveSlotAsync(save, bank, engine, game, box, slot, nickname, got, game.Format), TradeFlow.Receiver(session));
    }

    /// <summary>Game → Bank (<paramref name="source"/> in grid slots): the Bank holds the copies
    /// first, then the save lets them go in one write.</summary>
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
        // The save's own slots: the party closes up, which ReleaseAll allows for.
        var leaving = source.Select(s => GameAt(s.Box, s.Slot)).ToList();
        // The save lets go in one write, as a move (Hardcore mode allows moves, not releases).
        var outcome = await BankTransfers.DepositAsync(_bank.Bank, deposits,
            async () => await Game.RunMutationAsync(session =>
            {
                SlotReleases.ReleaseAll(session, leaving);
                return new GenerationOutcome(true, source.Count == 1 ? "Deposited in the Bank." : $"{source.Count} Pokémon deposited in the Bank.");
            }, Math.Max(0, leaving[0].Slot), changeDescription: $"{_right.Title} → Bank: {source.Count} Pokémon", action: SaveAction.Move) ? null : Game.Status);
        return outcome.Success ? (source.Count == 1 ? null : outcome.Message) : outcome.Message;
    }

    /// <summary>Bank → game (<paramref name="targets"/> in grid slots, or the party's own places
    /// from <see cref="PartyAppend"/>): converted into the game's format (a downgrade asks first),
    /// one save write, then the Bank lets them go.</summary>
    private async Task<string?> SendToGameAsync(IReadOnlyList<BankEntry> entries, IReadOnlyList<(int Box, int Slot)> targets)
    {
        var places = targets.Select(t => t.Box == PairedStorage.PartyBox ? t : GameAt(t.Box, t.Slot)).ToList();
        // A Switch game gets each Pokémon's HOME form; an older game its exact bytes.
        var generation = _services.GetService<ISaveSessionService>()?.Current?.Snapshot.Generation ?? 0;
        var sent = entries.Select(e => BankHomeForms.ForGame(e, _bank.Bank.GetData(e.Id), generation, _right.Title)).ToList();
        var transfer = _services.GetRequiredService<TransferService>();
        // HOME's moves need no confirmation; a conversion that loses something does.
        for (var i = 0; i < entries.Count; i++)
        {
            var preview = transfer.PreviewIntoConnected(sent[i].Data, entries[i].Info.Nickname, places[i].Box, places[i].Slot, sent[i].Format);
            if (!preview.Success) return preview.Message;
            if (preview.Preview is { } p && (p.Backwards || p.Warnings.Count > 0)
                && !await TransferPreviewPrompt.ConfirmAsync(_hostGrid, preview, entries[i].Info.Nickname, _right.Title))
                return null;
        }
        var ok = await Game.RunMutationAsync(session =>
        {
            for (var i = 0; i < entries.Count; i++)
            {
                if (!session.ReadEntity(places[i].Box, places[i].Slot).IsEmpty)
                    return new GenerationOutcome(false, $"{BoxBrowserViewModel.SlotLabel(places[i].Box, places[i].Slot)} is no longer empty.");
                if (!TransferService.TryImport(session, places[i].Box, places[i].Slot, sent[i].Data, out var refusal, sent[i].Format))
                    return new GenerationOutcome(false, refusal ?? $"{entries[i].Info.Nickname} cannot go to {_right.Title}.");
            }
            return new GenerationOutcome(true, entries.Count == 1 ? $"{entries[0].Info.Nickname} joined {_right.Title}." : $"{entries.Count} Pokémon joined {_right.Title}.");
        }, Math.Max(0, places[0].Slot), changeDescription: $"Bank → {_right.Title}: {entries.Count} Pokémon", action: SaveAction.Move);
        if (!ok) return Game.Status;
        _bank.Bank.RemoveMany([.. entries.Select(e => e.Id)]);
        return null;
    }

    /// <summary>
    /// A Bank Pokémon and a game Pokémon (in a box, never the party) trade places. The game's one
    /// goes into the Bank first (a new entry), the save is written with the Bank's one in its slot,
    /// and only then do the Bank entries settle; a failed save write takes the new entry back out,
    /// so nothing is lost.
    /// </summary>
    private async Task<string?> SwapAcrossAsync(BankEntry bankEntry, int gameBox, int gameSlot)
    {
        if (gameBox == PairedStorage.PartyBox) return "Put it on an empty slot: the party and the Bank don't swap.";
        var engine = _services.GetRequiredService<ISaveEngine>();
        if (_right.Read(gameBox, gameSlot) is not { } gameMon || engine.TryDescribeEntity(gameMon.Data, _right.Title, gameMon.Format) is not { } info)
            return "The game's Pokémon could not be read. Nothing was moved.";
        var transfer = _services.GetRequiredService<TransferService>();
        var generation = _services.GetService<ISaveSessionService>()?.Current?.Snapshot.Generation ?? 0;
        var (bankData, bankFormat) = BankHomeForms.ForGame(bankEntry, _bank.Bank.GetData(bankEntry.Id), generation, _right.Title);
        var preview = transfer.PreviewIntoConnected(bankData, bankEntry.Info.Nickname, gameBox, gameSlot, bankFormat);
        if (!preview.Success) return preview.Message;
        if (preview.Preview is { } p && (p.Backwards || p.Warnings.Count > 0)
            && !await TransferPreviewPrompt.ConfirmAsync(_hostGrid, preview, bankEntry.Info.Nickname, _right.Title))
            return null;

        var (bankBox, bankSlot) = (bankEntry.Box, bankEntry.Slot);
        var parked = _bank.Bank.Add(gameMon.Data, info);
        var ok = await Game.RunMutationAsync(session =>
        {
            session.ReleaseSlot(gameBox, gameSlot);
            return TransferService.TryImport(session, gameBox, gameSlot, bankData, out var refusal, bankFormat)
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
        var name = summary.Nickname is { Length: > 0 } nick ? nick : "Pokémon";
        // The save's own box and slot (the party's row is party 1-6) for what goes to the save.
        var (gameBox, gameSlot) = side is GameSide ? GameAt(box, slot) : (box, slot);
        var inParty = side is GameSide && box == PairedStorage.PartyBox;
        // During a live trade a Pokémon that can be offered has the trade's own menu: offer it, look at it, or not.
        if (_trade is { Ended: null } && _tradePanel is not null)
        {
            var offerable = side is GameSide { Session: { } } ? "save"
                : side is TransferSide { Received: not null } pokeldnSide && pokeldnSide.Entry(box, slot) is not null ? "bank" : null;
            if (offerable is not null)
            {
                switch (await PadMenu.ShowAsync(_hostGrid, name, null,
                            new PadOption("Trade it", IconPath: "trade"), new PadOption("Check summary", IconPath: "info"),
                            new PadOption("Never mind", IconPath: "back")))
                {
                    case "Trade it" when side is GameSide { Session: { } offerSession }:
                        await OfferFromSaveAsync(offerSession, gameBox, gameSlot, name);
                        break;
                    case "Trade it" when side is TransferSide { Received: { } offerBank } bankSide && bankSide.Entry(box, slot) is { } offerEntry:
                        await OfferForTradeAsync(offerBank, offerEntry);
                        break;
                    case "Check summary":
                        await SummaryAsync(side, box, slot);
                        break;
                }
                return;
            }
        }
        var options = new List<PadOption>
        {
            new("Move", IconPath: "move"),
            new("Check Summary", IconPath: "info"),
            new("View markings", IconPath: "fashion"),
        };
        if (side.Kind == PairedSideKind.Game) options.Add(new("Edit…", IconPath: "editor", Detail: "In the game's full editor."));
        var transferEntry = side is TransferSide transferSide ? transferSide.Entry(box, slot) : null;
        if (transferEntry is not null && side is TransferSide { Received: not null })
        {
            if (_trade is { Ended: null })
                options.Insert(0, new("Offer for trade", IconPath: "trade", Detail: "The Switch sees it; the trade goes ahead once you both press Trade."));
            if (_pickGame is { } pickGame)
                options.Insert(0, new("Trade it", IconPath: "trade", Detail: $"PKForge links with {pickGame.Name} and offers it."));
            if (_trade is null && _pickGame is null) options.Add(new("Copy it to the Bank", IconPath: "bank", Detail: "The PokeLDN bank keeps it."));
            options.Add(new("Export the .pk file", IconPath: "export", Detail: "Share it as a file."));
        }
        else if (transferEntry is not null && side is TransferSide { Missing: not null })
        {
            options.Add(new("Copy it to the Bank", IconPath: "bank", Detail: "Its game keeps it."));
            options.Add(new("Export the .pk file", IconPath: "export", Detail: "Share it as a file."));
            options.Add(new("Hide it", IconPath: "hide", Detail: "It isn't meant for HOME: it leaves this list."));
        }
        else if (transferEntry is not null)
        {
            options.Add(new("Send to a game…", IconPath: "send", Detail: "Into a save of its game, to deposit into HOME."));
            if (Pokeldn.Available)
                options.Add(new("Trade…", IconPath: "trade", Detail: "Into a Switch game, to deposit into HOME from there."));
            options.Add(new("Copy it to the Bank", IconPath: "bank", Detail: "The Transfer Bank keeps it."));
            options.Add(new("Export the .pk file", IconPath: "export", Detail: "Share the updated copy as a file."));
            options.Add(new("HOME actions…", IconPath: "storage", Detail: "Compare, links, HOME's own copy."));
        }
        if (side.Kind == PairedSideKind.Home)
        {
            options.Add(new("HOME actions…", IconPath: "storage", Detail: "Copy to a game, compare, links."));
            options.Add(new("Send to Poképark", IconPath: "park", Detail: "It comes to live in the park. HOME is not changed."));
        }
        if (!side.ReadOnly) options.Add(new("Release", IconPath: "release"));
        // The PokeLDN bank's own Pokémon (pokeldn's Bank) can go; the Transfer Bank's beside them can't.
        if (side is TransferSide { Received: { } releasing } && transferEntry is not null && releasing.PathOf(transferEntry.Id) is not null)
            options.Add(new("Release", IconPath: "release", Detail: "Its file is deleted. Can't be undone."));

        // Below HOME's own: the everyday actions of the classic screens' menus, and the way to
        // the rest of them.
        var bankEntry = side.Kind == PairedSideKind.Bank ? _bank.Entry(box, slot) : null;
        var session = side is GameSide game ? game.Session : null;
        var canCopy = !HardcoreMode.Blocks(SaveAction.Duplicate, out _);
        // A copy whose HOME Pokémon moved on (played on the Switch) can take HOME's newer data.
        var homeUpdate = HomeUpdateFor(side, box, slot);
        if (homeUpdate is not null)
            options.Add(new("Update from HOME…", IconPath: "download",
                Detail: "HOME's copy is newer: its level, moves and more come here; met date and place stay."));
        if (bankEntry is not null || session is not null)
        {
            options.Add(CompareFlow.Option(ComparePlace(bankEntry, gameBox, gameSlot)));
            options.Add(new("Send to Poképark", IconPath: "park",
                Detail: session is not null ? "A visit only: the save is not changed." : "It joins the Poképark visitors. The Bank is not changed."));
            if (canCopy && !inParty)
                options.Add(new("Duplicate", IconPath: "copy",
                    Detail: session is not null ? "Into the next empty slot of this box." : "An exact copy goes into the first free Bank slot."));
            if (canCopy && session is not null) options.Add(new("Copy to Bank", IconPath: "copy", Detail: "The original stays here."));
            options.Add(new("Export .pk file", IconPath: "export", Detail: "Share it as a file."));
            if (bankEntry is not null && _right is TransferSide { Received: not null })
                options.Add(new("Copy to the PokeLDN bank", IconPath: "copy", Detail: "To offer it in a trade. The Bank keeps it."));
            if (bankEntry is not null && Pokeldn.Available && !_bank.Bank.LockedBoxes.Contains(bankEntry.Box))
                options.Add(new("Trade…", IconPath: "trade", Detail: "With a Switch game. What comes back takes its slot."));
            if (session is not null && _trade is { Ended: null } && side is GameSide)
                options.Insert(0, new("Offer for trade", IconPath: "trade", Detail: "The Switch sees it; the trade goes ahead once you both press Trade."));
            if (session is not null && _trade is null && TradeFlow.GameOfSave(session) is { } saveGame)
                options.Add(new("Trade…", IconPath: "trade",
                    Detail: $"With {saveGame.Game.Name} on your Switch, through pokeldn. What comes back takes its slot."));
            options.Add(new("More options…", IconPath: session is not null ? "game" : "bank",
                Detail: session is not null ? "The game's box screen, on this Pokémon's full menu." : "The Bank's own screen, on this Pokémon's full menu."));
        }

        var choice = await PadMenu.ShowAsync(_hostGrid, name, null, [.. options]);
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
                Game.BoxIndex = gameBox;
                Game.SelectSlot(gameSlot);
                await Navigation.PushAsync(_services.GetRequiredService<BoxBrowserPage>());
                break;
            case "HOME actions…" when side is HomeSide home && home.View.TrackerOf(home.Entry(box, slot)!.Id) is { } tracker:
                await HomeTrackerMenu.OpenTrackerAsync(_hostGrid, tracker, Say);
                break;
            case "HOME actions…" when side is TransferSide { Updates: { } transferHome } && transferEntry is not null && transferHome.TrackerOf(transferEntry.Id) is { } transferTracker:
                await HomeTrackerMenu.OpenTrackerAsync(_hostGrid, transferTracker, Say);
                break;
            case "Trade…" when side is TransferSide { Updates: { } lan } && transferEntry is not null && lan.ItemOf(transferEntry.Id) is { } lanItem:
                if (await TradeFlow.FromTransferAsync(_hostGrid, _bank.Bank, lan, _services.GetRequiredService<HomeTrackerService>(), lanItem) is { } sentOverLan)
                    Say(sentOverLan);
                break;
            case "Trade…" when bankEntry is not null:
                if (await TradeFlow.FromBankAsync(_hostGrid, _bank.Bank, [bankEntry]) is { } tradedOverLan)
                    Say(tradedOverLan);
                break;
            case "Trade…" when session is not null:
                if (await TradeFlow.FromSaveSlotAsync(_hostGrid, Game, session,
                        _services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId, gameBox, gameSlot, name) is { } tradedFromSave)
                    Say(tradedFromSave);
                break;
            case "Send to a game…" when side is TransferSide { Updates: { } sending } && transferEntry is not null && sending.ItemOf(transferEntry.Id) is { } item:
                if (await HomeTrackerMenu.SendTransferAsync(_hostGrid, item, Say)) sending.Drop(item.Tracker);
                break;
            case "Copy to the PokeLDN bank" when bankEntry is not null && _right is TransferSide { Received: { } depositing }:
                if (HardcoreMode.Blocks(SaveAction.Duplicate, out var noCopy)) { Say(noCopy); break; }
                try
                {
                    var engine = _services.GetRequiredService<ISaveEngine>();
                    var (copy, copyFormat, refused) = await Task.Run(() => TradeFlow.ForPokeldnBank(engine, bankEntry, _bank.Bank.GetData(bankEntry.Id)));
                    if (copy is null) { Say(refused ?? $"{bankEntry.Info.Nickname} can't go into pokeldn's Bank."); break; }
                    await depositing.DepositAsync(copy, copyFormat!);
                    RefreshRight();
                    Say($"{bankEntry.Info.Nickname} copied to the PokeLDN bank.");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Say($"{bankEntry.Info.Nickname} couldn't be copied: {error.Message}");
                }
                break;
            case "Trade it" when transferEntry is not null && _pickGame is not null:
                await TradePickAsync(transferEntry);
                break;
            case "Offer for trade" when side is GameSide && session is not null && _trade is not null && _tradePanel is not null:
                await OfferFromSaveAsync(session, gameBox, gameSlot, name);
                break;
            case "Offer for trade" when side is TransferSide { Received: { } offering } && transferEntry is not null && _trade is not null && _tradePanel is not null:
                await OfferForTradeAsync(offering, transferEntry);
                break;
            case "Hide it" when side is TransferSide { Missing: { } hiding } && transferEntry is not null && hiding.MissingOf(transferEntry.Id) is { } leaving:
                _services.GetRequiredService<HomeTrackerService>().LeaveOut(leaving);
                hiding.Drop(transferEntry.Id);
                Say($"{transferEntry.Info.Nickname} is off the Not in HOME list.");
                break;
            case "Copy it to the Bank" when side is TransferSide copying && transferEntry is not null:
            {
                var taken = _bank.Bank.GetAll().Where(e => e.Box == _bank.Box).Select(e => e.Slot).ToHashSet();
                var into = Enumerable.Range(0, IBankService.SlotsPerBox).FirstOrDefault(n => !taken.Contains(n), -1);
                Say(into < 0 ? "The Bank's open box is full: pick another box on the left first."
                    : CopyTransferToBank(copying, transferEntry, _bank.Box, into));
                break;
            }
            case "Export the .pk file" when side is TransferSide exporting && transferEntry is not null:
                await ShareFileAsync(exporting.Source.GetData(transferEntry.Id),
                    $"{transferEntry.Info.Species:000} - {transferEntry.Info.Nickname}{BankEntryFiles.ExtensionFor(transferEntry.Info)}");
                break;
            case "Release" when side is TransferSide { Received: { } released } && transferEntry is not null:
                if (!await PadMenu.ConfirmAsync(_hostGrid, $"Release {transferEntry.Info.Nickname}?",
                        "It is deleted from pokeldn's Bank. This can't be undone.", "Release"))
                    break;
                try
                {
                    await released.ReleaseAsync(transferEntry.Id);
                    RefreshRight();
                    Repaint();
                    Say($"{transferEntry.Info.Nickname} was released.");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Say($"{transferEntry.Info.Nickname} couldn't be released: {error.Message}");
                }
                break;
            case "Release":
                await ReleaseAsync(side, box, slot, name);
                break;
            case "Update from HOME…" when homeUpdate is not null:
                if (await HomeTrackerMenu.UpdateGameAsync(_hostGrid, homeUpdate.Link, Say))
                {
                    SoundEffects.Play(SoundCue.LevelUp);
                    // The sync badges follow: the update worked its sync out again as it was written.
                }
                break;
            case var compare when CompareFlow.Is(compare):
                Say(await CompareFlow.ChooseAsync(_hostGrid, _sprites, () => FullSummary(bankEntry, session, gameBox, gameSlot),
                    $"{side.Title} · {side.BoxName(box)}", ComparePlace(bankEntry, gameBox, gameSlot)));
                break;
            case "Send to Poképark" when side is HomeSide homeParkSide:
            {
                if (homeParkSide.Entry(box, slot) is { } homeEntry && homeParkSide.View.TrackerOf(homeEntry.Id) is { } homeTracker)
                    Say(_services.GetRequiredService<PokeparkService>().AddHomeVisitor(homeTracker));
                break;
            }
            case "Send to Poképark":
            {
                var park = _services.GetRequiredService<PokeparkService>();
                Say((bankEntry is not null ? park.AddBankVisitors([bankEntry.Id]) : park.AddSaveVisitors([(gameBox, gameSlot)])).Message);
                break;
            }
            case "Duplicate" when bankEntry is not null:
            {
                var clone = _bank.Bank.Add(_bank.Bank.GetData(bankEntry.Id), bankEntry.Info);
                Say($"{name} cloned in the Bank (box {clone.Box + 1:00}).");
                break;
            }
            case "Duplicate" when session is not null:
                await DuplicateInGameAsync(session, box, slot, name);
                break;
            case "Copy to Bank" when session is not null:
                CopyToBank(session, gameBox, gameSlot, name);
                break;
            case "Export .pk file":
                await ExportAsync(bankEntry, session, gameBox, gameSlot);
                break;
            case "More options…":
                await MoreOptionsAsync(bankEntry, gameBox, gameSlot);
                return;
        }
        _right.Refresh();
        _cannotGo.Clear();
        Repaint();
        LoadInfo();
    }

    /// <summary>
    /// The HOME link of the game or Bank Pokémon at <paramref name="slot"/> when HOME's copy is
    /// the newer one (or both moved on); null otherwise. Found by the Pokémon's identity, not its
    /// slot, so a Pokémon moved since the last check still finds it.
    /// </summary>
    private HomeLinkStatus? HomeUpdateFor(PairedSide side, int box, int slot)
    {
        if (side is not GameSide && side.Kind != PairedSideKind.Bank) return null;
        if (_services.GetService<HomeTrackerService>() is not { } tracking) return null;
        var document = side is GameSide ? _services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId : HomeLink.BankDocument;
        var behind = tracking.Statuses
            .Where(s => s.Link.DocumentId == document && s.State is HomeLinkState.HomeAhead or HomeLinkState.Diverged).ToList();
        if (behind.Count == 0 || side.Read(box, slot) is not { } mon) return null;
        var soul = PKForge.Engine.Home.HomeTracking.SoulOf(mon.Data, mon.Format);
        return soul is null ? null : behind.FirstOrDefault(s => s.Link.Soul == soul);
    }

    /// <summary>Where the Pokémon lives, as <see cref="CompareFlow"/> names places (the classic screens' own keys).</summary>
    private string ComparePlace(BankEntry? entry, int box, int slot) => entry is not null
        ? $"bank:{entry.Id}"
        : $"save:{_services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId}|{box}|{slot}";

    /// <summary>The summary with its legality read, for comparing.</summary>
    private Task<MonSummary?> FullSummary(BankEntry? entry, ISaveEngineSession? session, int box, int slot)
    {
        var summaries = _services.GetRequiredService<IMonSummaryService>();
        if (entry is not null)
            return SummaryLoaders.FromBank(_bank.Bank, _services.GetRequiredService<ISaveEngine>(), summaries, entry, true);
        return session is not null ? SummaryLoaders.FromSlot(session, summaries, box, slot, true) : Task.FromResult<MonSummary?>(null);
    }

    /// <summary>A copy into the box's next empty slot, as the game's own Duplicate does.</summary>
    private async Task DuplicateInGameAsync(ISaveEngineSession session, int box, int slot, string name)
    {
        var destination = Game.AllSlots.Where(s => s.Box == box).Select(s => s.Slot)
            .FirstOrDefault(i => i != slot && session.ReadEntity(box, i).IsEmpty, -1);
        if (destination < 0)
        {
            Say("This box is full: there is no room to duplicate.");
            return;
        }
        var ok = await Game.RunMutationAsync(s =>
            s.DuplicateSlot(box, slot, box, destination)
                ? new GenerationOutcome(true, $"{name} duplicated.")
                : new GenerationOutcome(false, "Could not duplicate into that slot."), destination, action: SaveAction.Duplicate);
        Say(ok ? $"{name} duplicated into slot {destination + 1}." : Game.Status);
    }

    /// <summary>"Copy to Bank": the Bank gets a copy; the game keeps its own.</summary>
    private void CopyToBank(ISaveEngineSession session, int box, int slot, string name)
    {
        var export = session.ExportSlot(box, slot);
        var info = _services.GetRequiredService<ISaveEngine>().TryDescribeEntity(export.Data, Game.ConnectedName, export.Format);
        if (info is null)
        {
            Say($"{name} could not be read for the Bank. Nothing was copied.");
            return;
        }
        var copy = _bank.Bank.Add(export.Data, info);
        Say($"{name} copied to the Bank (box {copy.Box + 1:00}).");
    }

    private async Task ExportAsync(BankEntry? entry, ISaveEngineSession? session, int box, int slot)
    {
        try
        {
            string fileName;
            byte[] data;
            if (entry is not null)
            {
                data = _bank.Bank.GetData(entry.Id);
                fileName = $"{entry.Info.Species:000} - {entry.Info.Nickname}{BankEntryFiles.ExtensionFor(entry.Info)}";
            }
            else if (session is not null)
            {
                var export = session.ExportSlot(box, slot);
                (data, fileName) = (export.Data, export.FileName);
            }
            else return;
            await ShareFileAsync(data, fileName);
        }
        catch (Exception error)
        {
            Say($"Export failed. {ErrorText.Plain(error)}");
        }
    }

    /// <summary>Writes a Pokémon file to the cache and offers it to share.</summary>
    private async Task ShareFileAsync(byte[] data, string fileName)
    {
        try
        {
            var path = System.IO.Path.Combine(FileSystem.CacheDirectory, fileName);
            await File.WriteAllBytesAsync(path, data);
            await Sharing.RequestAsync(new ShareFileRequest { Title = fileName, File = new ShareFile(path) });
            Say($"Exported {fileName}.");
        }
        catch (Exception error)
        {
            Say($"Export failed. {ErrorText.Plain(error)}");
        }
    }

    /// <summary>The classic screen of the Pokémon's side, opened on it with its full menu up.</summary>
    private Task MoreOptionsAsync(BankEntry? entry, int box, int slot)
    {
        if (entry is not null)
        {
            var bank = _services.GetRequiredService<BankPage>();
            bank.OpenMenuOnAppear(box, slot);
            return Navigation.PushAsync(bank);
        }
        Game.BoxIndex = box;
        Game.SelectSlot(slot);
        var page = _services.GetRequiredService<BoxBrowserPage>();
        page.OpenMenuOnAppear(slot);
        return Navigation.PushAsync(page);
    }

    private async Task SummaryAsync(PairedSide side, int box, int slot)
    {
        var slots = side.Slots(box);
        var deck = new SummaryDeck(PairedStorage.SlotsPerBox, i => slots[i].Species is not null, slot,
            (i, legality) => side.SummaryAsync(box, i, legality), $"{side.Title} · {side.BoxName(box)}", Games: side.Games(box));
        await MonSummaryScreen.ShowAsync(_hostGrid, _sprites, deck);
    }

    private async Task ReleaseAsync(PairedSide side, int box, int slot, string name)
    {
        if (side is GameSide && box == PairedStorage.PartyBox && PartyCount <= 1)
        {
            Say("The party needs at least one Pokémon.");
            return;
        }
        if (!await PadMenu.ConfirmAsync(_hostGrid, "Release?", $"{name} will be released. " +
                (side.Kind == PairedSideKind.Game ? "A restore point of the save is kept first." : "The Bank has no undo."), "Release"))
            return;
        if (side.Kind == PairedSideKind.Bank && _bank.Entry(box, slot) is { } entry)
        {
            _bank.Bank.Remove(entry.Id);
            SoundEffects.Play(SoundCue.Release);
            Say($"{name} was released.");
        }
        else if (side.Kind == PairedSideKind.Game)
        {
            var (gameBox, gameSlot) = GameAt(box, slot);
            var released = await Game.RunMutationAsync(session =>
            {
                session.ReleaseSlot(gameBox, gameSlot);
                return new GenerationOutcome(true, $"{name} was released.");
            }, slot, changeDescription: $"Release {name}", action: SaveAction.Release);
            SoundEffects.Play(released ? SoundCue.Release : SoundCue.Error);
            Say(Game.Status);
        }
    }

    // ── Renaming a box (tap its name, or A on the banner) ────────────────────

    private bool CanRename(int index)
    {
        switch (Side(index))
        {
            case HomeSide or TransferSide: return false;
            case BankSide: return true;
            case GameSide { Session: { } session } game:
                if (game.Box < 0) return false; // the party has no name to change
                try { return BoxLayoutService.SupportsNames(session); }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
            default: return false;
        }
    }

    private async Task RenameAsync(int index)
    {
        var side = Side(index);
        var box = side.Box;
        _busy = true;
        try
        {
            if (side is GameSide { Session: { } session } game)
            {
                await BoxLayoutEditor.RenameAsync(_hostGrid, session, game.ViewModel, box);
                Say(game.ViewModel.Status);
                return;
            }
            if (side.Kind != PairedSideKind.Bank) return;
            // As the Bank's own rename: up to 24 characters, empty for the box's number again.
            var name = await TextPopup.ShowLineAsync(_hostGrid, $"Rename box {box + 1:00}", "Up to 24 characters · empty for its number",
                BankBoxDecor.Names.Get(box) ?? "");
            if (name is null) return;
            name = name.Trim();
            if (name.Length > 24) name = name[..24];
            BankBoxDecor.Names.SetMany([(box, name)]);
            Say(name.Length == 0 ? $"Box {box + 1:00} shows its number again." : $"Box {box + 1:00} is now \"{name}\".");
        }
        finally
        {
            _busy = false;
            Repaint();
        }
    }

    // ── Box Spaces ───────────────────────────────────────────────────────────

    private void OpenSpaces(int side)
    {
        _spaces[side] = true;
        SoundEffects.Play(SoundCue.BoxChange);
        var box = Math.Max(0, Side(side).Box); // from the party: the first box
        _spacesPage[side] = box / PairedStorage.SlotsPerBox;
        _cursor = new PairedSpot(side, box % PairedStorage.SlotsPerBox);
        Repaint();
    }

    private bool OnSpacesButton(PadButton button)
    {
        var side = _cursor.Side;
        var count = Side(side).BoxCount;
        var pages = (count + PairedStorage.SlotsPerBox - 1) / PairedStorage.SlotsPerBox;
        int Clamp(int slot) => Math.Clamp(slot, 0, Math.Max(0, Math.Min(PairedStorage.SlotsPerBox, count - _spacesPage[side] * PairedStorage.SlotsPerBox) - 1));
        SoundCue? sound = button switch
        {
            PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right => SoundCue.CursorMove,
            PadButton.L or PadButton.R or PadButton.A => SoundCue.BoxChange,
            PadButton.B => SoundCue.Back,
            _ => null,
        };
        if (sound is { } cue) SoundEffects.Play(cue);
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
        if (_trade is { } trade) return TradeHelpAsync(trade);
        var desktop = PlatformFeatures.IsDesktop;
        var text = string.Join("\n",
            $"{(desktop ? "LT / RT" : "ZL / ZR")}: cursor mode (Swap, Normal, Range)",
            $"{(desktop ? "LB / RB" : "L / R")}: previous / next box on the cursor's side",
            "A: Swap mode picks up and puts down; Normal opens the menu; Range: corner, then A again",
            "A on the box name: rename the box (Bank and most games); tap the name too",
            "Y: pick up, or swap what you hold with the slot under the cursor",
            "B: put back what you hold, then leave",
            "Left / Right past the edge: the other side",
            $"{(desktop ? "Menu" : "+")}: change game, game tools, Bank tools",
            "Touch: tap to select, tap again to act; drag a Pokémon to any slot");
        return PadMenu.ShowAsync(_hostGrid, "Controls", text, "OK");
    }

    private async Task QuitMenuAsync()
    {
        if (_trade is { } trade)
        {
            await TradeQuitMenuAsync(trade);
            return;
        }
        if (_pickGame is not null)
        {
            if (await PadMenu.ShowAsync(_hostGrid, "Start a Trade", null, new PadOption("Leave", IconPath: "back")) == "Leave")
            {
                SoundEffects.Play(SoundCue.StorageLeave);
                await Navigation.PopAsync();
            }
            return;
        }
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
            case "Leave":
                SoundEffects.Play(SoundCue.StorageLeave);
                await Navigation.PopAsync();
                break;
        }
    }

    /// <summary>The trade screen's menu: leave, which ends the trade (backing out with B does too).</summary>
    /// <summary>
    /// The Link Trade guide, paged like the games' own help (the Poké Portal's, the Union Room's): linking the Switch,
    /// making a trade, the controls, and what's good to know.
    /// </summary>
    private async Task TradeHelpAsync(OnlineTradeSession trade)
    {
        var desktop = PlatformFeatures.IsDesktop;
        var steps = OnlineTradePanel.LinkSteps(trade);
        var pages = new (string Title, string Text)[]
        {
            ("Linking up",
                $"PKForge joins in as another player nearby, so {trade.Game.Name} links with it the way it links with a friend.\n"
                + string.Join("\n", steps.Select((step, i) => $"{i + 1}. {step}"))),
            ("Making a trade", string.Join("\n",
                "1. Pick a Pokémon in your boxes and choose Trade it: it goes up on the left.",
                "2. The other player's offer shows on the right. Check its summary before you agree.",
                "3. Choose Trade it. PKForge waits for the other player's decision.",
                "4. Once you both agree, it says Communicating. The Pokémon swap over, and what came over takes your Pokémon's place.")),
            ("Controls", string.Join("\n",
                "D-pad or stick: move the cursor",
                "A: choose a Pokémon to offer; choose on the trade menu",
                "B: back; backing all the way out ends the trade",
                $"{(desktop ? "LB / RB" : "L / R")}: previous / next box",
                $"{(desktop ? "View" : "-")}: this guide",
                $"{(desktop ? "Menu" : "+")}: leave the trade")),
            ("Good to know", string.Join("\n",
                "Change offer puts up another Pokémon; the other player then decides again.",
                "Don't trade backs out while waiting for their decision.",
                "An offer PKHeX finds not legal is marked under it. The game may refuse it.",
                "Pokémon that evolve by trade evolve as they come over.",
                "Keep the Switch close to the Wi-Fi adapter until the trade finishes.")),
        };
        var at = 0;
        while (true)
        {
            var options = new List<PadOption>();
            if (at < pages.Length - 1) options.Add(new PadOption("Next", IconPath: "next"));
            if (at > 0) options.Add(new PadOption("Back", IconPath: "back"));
            options.Add(new PadOption("Close"));
            var (title, text) = pages[at];
            switch (await PadMenu.ShowAsync(_hostGrid, $"Link Trade Guide · {title} ({at + 1}/{pages.Length})", text, [.. options]))
            {
                case "Next": at++; break;
                case "Back": at--; break;
                default: return;
            }
        }
    }

    private async Task TradeQuitMenuAsync(OnlineTradeSession trade)
    {
        var leave = new PadOption("Leave", IconPath: "back", Detail: trade.Ended is null ? "The trade ends too." : null);
        if (await PadMenu.ShowAsync(_hostGrid, "Link Trade", null, leave) == "Leave")
        {
            SoundEffects.Play(SoundCue.StorageLeave);
            await Navigation.PopAsync();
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
        // Home opens it as it always does (the edition question),
        // and the new game's screen takes this one's place.
        await Navigation.PopAsync();
        await open(saves[index]);
    }

    private void ToggleSpaces(int side)
    {
        if (Side(side).Kind == PairedSideKind.Empty) return;
        if (_spaces[side])
        {
            _spaces[side] = false;
            _cursor = new PairedSpot(side, 0);
            Repaint();
            LoadInfo();
        }
        else OpenSpaces(side);
    }

    // ── The readout under the boxes ──────────────────────────────────────────

    // The slot the loaded summary belongs to: the name label never shows another one's name.
    private (int Side, int Box, int Slot)? _infoAt;

    private void LoadInfo()
    {
        _monPanel?.Request(PanelEntry, Repaint);
        var version = ++_infoVersion;
        var side = Side(_cursor.Side);
        if (!_cursor.InGrid || _spaces[_cursor.Side] || side.Slots(side.Box)[_cursor.Slot].Species is null)
        {
            _info = null;
            _infoAt = null;
            Repaint();
            return;
        }
        var at = (_cursor.Side, side.Box, _cursor.Slot);
        var load = side.SummaryAsync(side.Box, _cursor.Slot);
        _ = load.ContinueWith(task =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (version != _infoVersion) return;
                _info = task.IsCompletedSuccessfully ? task.Result : null;
                _infoAt = at;
                Repaint();
            });
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// The LCD line, as the Bank's readout: a word just said, else what is in hand, else the
    /// Pokémon under the cursor (its name, level, trainer and the game it came from).
    /// </summary>
    private void UpdateReadout()
    {
        string text;
        if (_said is { } said) text = said;
        else if (_held is { } held)
            text = $"Holding {held.Pokemon.Count} Pokémon · A or Y to put down · B to put back";
        else if (_rangeAnchor is not null) text = "Range: move to the far corner, then A";
        else if (_spaces[_cursor.Side]) text = $"{Side(_cursor.Side).Title} · Box Spaces · A to open a box, B to go back";
        else if (_cursor.Slot == PairedSpot.Banner)
            text = CanRename(_cursor.Side) ? "A: rename this box · Left/Right: the arrows" : "A: Box Spaces · Left/Right: the arrows";
        else if (_cursor.Slot == PairedSpot.PrevArrow) text = "A: the previous box";
        else if (_cursor.Slot == PairedSpot.NextArrow) text = "A: the next box";
        else if (_cursor.Slot == PairedSpot.SpacesButton) text = "A: Box Spaces, every box at a glance";
        else if (_info is { } s && _infoAt == (_cursor.Side, Side(_cursor.Side).Box, _cursor.Slot))
        {
            var parts = new List<string> { s.IsShiny ? $"{s.DisplayName} ★" : s.DisplayName, $"Lv. {s.Level}" };
            if (!string.IsNullOrWhiteSpace(s.OriginalTrainer)) parts.Add(s.OriginalTrainer);
            if (s.Met?.VersionName is { Length: > 0 } game) parts.Add(game);
            text = string.Join("  ·  ", parts);
        }
        else text = Side(_cursor.Side).Kind == PairedSideKind.Empty ? "" : $"{Side(_cursor.Side).Title} · {Side(_cursor.Side).BoxName(Side(_cursor.Side).Box)}";
        if (_readout.Text != text) _readout.Text = text;
    }

    // ── Painting: the mode tabs ──────────────────────────────────────────────

    /// <summary>The top bar: the three mode tabs between the triggers, the open one lit in its mode's colour.</summary>
    private void PaintTabs(object? sender, SKPaintSurfaceEventArgs args)
    {
        var canvas = args.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var bar = new SKRect(0, 0, args.Info.Width, args.Info.Height);
        var u = bar.Height / 74f;
        using var fill = new SKPaint { Color = PksmPaint.Mix(Pksm.LogoDeck, SKColors.Black, 0.2f), IsAntialias = true };
        canvas.DrawRect(bar, fill);
        using var font = new SKFont(BoxBrowserPage.PixelTypeface(), 30 * u);
        using var text = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
        // A trade has no cursor modes: the bar says who it is with, on the left.
        if (_tradePanel is { } trading)
        {
            Array.Clear(_modeTabs);
            using var partner = new SKPaint { Color = trading.Linked ? Pksm.Ink : PksmPaint.Mix(Pksm.Ink, Pksm.LogoDeck, 0.4f), IsAntialias = true };
            canvas.DrawText(trading.PartnerLine, 28 * u, bar.MidY + font.Size * 0.35f, SKTextAlign.Left, font, partner);
            return;
        }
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
            using var back = new SKPaint { Color = on ? ColorOf((PairedCursorMode)i) : Pksm.LogoDeck, IsAntialias = true };
            canvas.DrawRoundRect(r, 10 * u, 10 * u, back);
            if (on)
            {
                using var frame = new SKPaint { Color = Pksm.Ink, IsStroke = true, StrokeWidth = 4 * u, IsAntialias = true };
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

    private void TouchTabs(object? sender, SKTouchEventArgs args)
    {
        args.Handled = true;
        if (_busy || args.ActionType != SKTouchAction.Released) return;
        for (var i = 0; i < _modeTabs.Length; i++)
            if (SKRect.Inflate(_modeTabs[i], 4, 4).Contains(args.Location)) { SetMode((PairedCursorMode)i); return; }
    }

    // ── Painting: each side's source, banner and Box Spaces button ───────────

    /// <summary>The side's source in its outer top corner: BANK, HOME, or the game.</summary>
    private void PaintTitle(int index, SKPaintSurfaceEventArgs args)
    {
        var canvas = args.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var side = Side(index);
        if (side.Kind == PairedSideKind.Empty) return;
        var w = args.Info.Width;
        var h = args.Info.Height;
        var u = h / 42f;
        using var font = new SKFont(BoxBrowserPage.PixelTypeface(), 32 * u);
        var title = side.Title.ToUpperInvariant();
        while (title.Length > 4 && font.MeasureText(title) > w - 8 * u) title = title[..^2] + "…";
        var baseline = h / 2 + font.Size * 0.38f;
        if (index == PairedSpot.Left) PksmPaint.ShadowText(canvas, title, 4 * u, baseline, font, Pksm.Ink, Pksm.LogoVoid);
        else PksmPaint.ShadowText(canvas, title, w - 4 * u, baseline, font, Pksm.Ink, Pksm.LogoVoid, SKTextAlign.Right);
    }

    /// <summary>Box Spaces under the middle of the box: lit while open or while the pad cursor is on it.</summary>
    private void PaintSpacesButton(int index, SKPaintSurfaceEventArgs args)
    {
        var canvas = args.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        if (Side(index).Kind == PairedSideKind.Empty) { _spacesChips[index] = SKRect.Empty; return; }
        var w = args.Info.Width;
        var h = args.Info.Height;
        var u = h / 58f;
        var chipHeight = h - 6 * u;
        var chipWidth = chipHeight * 2.1f;
        var chip = new SKRect((w - chipWidth) / 2, 2 * u, (w + chipWidth) / 2, 2 * u + chipHeight);
        _spacesChips[index] = chip;
        var lit = _spaces[index] || (_cursor.Side == index && _cursor.Slot == PairedSpot.SpacesButton);
        if (lit) PksmPaint.SelectedButton(canvas, chip, 10 * u, ModeColor);
        else PksmPaint.BlackButton(canvas, chip, 10 * u);
        PaintSpacesIcon(canvas, chip, u);
    }

    /// <summary>Box Spaces' icon: the boxes as a 3×2 grid of tiles filling the button, centred in it.</summary>
    private static void PaintSpacesIcon(SKCanvas canvas, SKRect chip, float u)
    {
        using var fill = new SKPaint { Color = Pksm.Ink, IsAntialias = true };
        var inner = SKRect.Inflate(chip, -chip.Height * 0.36f, -chip.Height * 0.22f);
        var gap = Math.Max(2 * u, inner.Height * 0.12f);
        var cellWidth = (inner.Width - gap * 2) / 3;
        var cellHeight = (inner.Height - gap) / 2;
        for (var row = 0; row < 2; row++)
            for (var col = 0; col < 3; col++)
                canvas.DrawRoundRect(SKRect.Create(inner.Left + col * (cellWidth + gap), inner.Top + row * (cellHeight + gap), cellWidth, cellHeight),
                    3 * u, 3 * u, fill);
    }

    private void TouchSpacesButton(int index, SKTouchEventArgs args)
    {
        args.Handled = true;
        if (_busy || args.ActionType != SKTouchAction.Released) return;
        if (SKRect.Inflate(_spacesChips[index], 8, 8).Contains(args.Location)) ToggleSpaces(index);
    }

    /// <summary>The box banner as the Bank and the game's boxes draw it; on the pad cursor, ringed in the mode's colour.</summary>
    private void PaintBar(int index, SKPaintSurfaceEventArgs args)
    {
        var canvas = args.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var side = Side(index);
        var r = new SKRect(0, 0, args.Info.Width, args.Info.Height);
        var unit = args.Info.Height / HeaderDesignHeight;
        using var font = new SKFont(BoxBrowserPage.PixelTypeface(), 34f * unit);
        var pages = Math.Max(1, (side.BoxCount + PairedStorage.SlotsPerBox - 1) / PairedStorage.SlotsPerBox);
        var label = _spaces[index] ? $"Box Spaces {_spacesPage[index] + 1}/{pages}" : side.BoxName(side.Box);
        var many = _spaces[index] ? pages > 1 : side.BoxCount > 1;
        StoragePaint.BoxHeader(canvas, r, label, font, many, many, unit);
        if (_cursor.Side == index && _cursor.Slot == PairedSpot.Banner)
        {
            using var ring = new SKPaint { Color = ModeColor, IsStroke = true, StrokeWidth = 5 * unit, IsAntialias = true };
            canvas.DrawRoundRect(SKRect.Inflate(StoragePaint.BannerRect(r, unit), 3 * unit, 3 * unit), 14 * unit, 14 * unit, ring);
        }
        if (_cursor.Side == index && _cursor.Slot is PairedSpot.PrevArrow or PairedSpot.NextArrow)
        {
            // The arrow under the pad cursor: a ring in the mode's colour round its chevron.
            var prev = _cursor.Slot == PairedSpot.PrevArrow;
            var x = prev ? r.Left + 68f * unit : r.Right - 68f * unit;
            using var ring = new SKPaint { Color = ModeColor, IsStroke = true, StrokeWidth = 5 * unit, IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(x - 46 * unit, r.Top + 8 * unit, x + 46 * unit, r.Bottom - 8 * unit), 14 * unit, 14 * unit, ring);
        }
    }

    /// <summary>Tap the arrows for another box, the name to rename it (or, where boxes have no names, Box Spaces).</summary>
    private void TouchBar(int index, SKTouchEventArgs args)
    {
        args.Handled = true;
        if (_busy || args.ActionType != SKTouchAction.Released) return;
        var view = _bars[index];
        var size = view.CanvasSize;
        var unit = size.Height / HeaderDesignHeight;
        var cap = Math.Max(44 * (size.Width / Math.Max(1f, (float)view.Width)), StoragePaint.BannerRect(new SKRect(0, 0, size.Width, size.Height), unit).Left);
        var x = args.Location.X;
        if (_spaces[index])
        {
            if (x < cap) OnSpacesPage(index, -1);
            else if (x > size.Width - cap) OnSpacesPage(index, 1);
            return;
        }
        if (x < cap) ChangeBox(index, -1);
        else if (x > size.Width - cap) ChangeBox(index, 1);
        else if (CanRename(index)) _ = RenameAsync(index);
        else ToggleSpaces(index);
    }

    private void OnSpacesPage(int index, int delta)
    {
        var count = Side(index).BoxCount;
        var pages = Math.Max(1, (count + PairedStorage.SlotsPerBox - 1) / PairedStorage.SlotsPerBox);
        _spacesPage[index] = (_spacesPage[index] + delta + pages) % pages;
        Repaint();
    }

    // ── Painting: the box ────────────────────────────────────────────────────

    // How far above a cell's top the name label reaches (the pointer, a gap, the label), in box units.
    private const float LabelRise = 74f;

    /// <summary>The room kept above the box for the name label on the top row, so it covers
    /// nothing but the gap under the banner.</summary>
    private static float Headroom(SKImageInfo info)
    {
        var layout = BoxGridRenderer.StorageMetrics(new SKSize(info.Width, info.Height));
        return Math.Max(0, LabelRise * layout.Unit - layout.Area.Top);
    }

    private void PaintBox(int index, SKPaintSurfaceEventArgs args)
    {
        var canvas = args.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var headroom = _headroom[index] = Headroom(args.Info);
        var info = new SKImageInfo(args.Info.Width, Math.Max(1, (int)(args.Info.Height - headroom)));
        canvas.Save();
        canvas.Translate(0, headroom);
        var side = Side(index);
        if (_spaces[index]) PaintSpaces(canvas, info, index);
        else if (side.Kind == PairedSideKind.Empty) PaintEmpty(canvas, info);
        else PaintGrid(canvas, info, index);
        canvas.Restore();
    }

    private void PaintEmpty(SKCanvas canvas, SKImageInfo info)
    {
        var layout = BoxGridRenderer.StorageMetrics(new SKSize(info.Width, info.Height));
        StoragePaint.WellPanel(canvas, new SKRect(0, 0, info.Width, info.Height), layout.Unit);
        using var font = new SKFont(BoxBrowserPage.PixelTypeface(), 34 * layout.Unit);
        PksmPaint.ShadowText(canvas, "No game open on this side", info.Width / 2f, info.Height / 2f - 20 * layout.Unit, font, Pksm.Ink, Pksm.LogoVoid, SKTextAlign.Center);
        PksmPaint.ShadowText(canvas, $"{(PlatformFeatures.IsDesktop ? "Menu" : "+")}  ›  Change game", info.Width / 2f, info.Height / 2f + 30 * layout.Unit, font, Pksm.Ink.WithAlpha(200), Pksm.LogoVoid, SKTextAlign.Center);
    }

    private void PaintGrid(SKCanvas canvas, SKImageInfo info, int index)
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
        // One Pokémon rides in the hand from the slot it left; a group rides together under the
        // pointer, which stays on the slot chosen last (the far corner of a range), each slot it
        // left keeping a faded ghost.
        var group = held is not null && held.Pokemon.Count > 1;
        var scene = new BoxGridRenderer.StorageScene(
            slots,
            focused ? _cursor.Slot : -1,
            !group && originHere.Count > 0 ? originHere[0] : null,
            carriedHere && !group ? held!.Pokemon[0] : null,
            Marking: _mode == PairedCursorMode.Range,
            i => group && originHere.Contains(i),
            i => range?.Contains(i) == true ? true : null,
            side.Box,
            CarriedGroup: carriedHere && group ? held!.Pokemon.Count : 0,
            // The group is drawn here in its own arrangement, not fanned by the painter.
            CarriedGroupFront: null,
            PointerTint: ModeColor,
            Shape: ShapeOf(index));

        // Each side wears its own screen's wallpaper: the Bank's chosen art, the game's own box
        // wallpaper, HOME's flat palette.
        (SKImage Art, SKColor Average)? art = side switch
        {
            HomeSide or TransferSide => null,
            BankSide => BankBoxArt.Art(side.Box, _frames[index].Request) is { } bankArt ? (Services.SpriteImages.Of(bankArt.Art), bankArt.Average) : null,
            GameSide game => GameWallpaper(game, side.Box),
            _ => null,
        };
        var tone = side.Kind == PairedSideKind.Bank ? BankBoxArt.Tone(side.Box) : Pksm.BoxWallpapers[Math.Max(0, side.Box) % Pksm.BoxWallpapers.Length];
        BoxGridRenderer.PaintScene(canvas, info, scene, _sprites, _frames[index].Request, _hands[index], (c, well, unit) =>
        {
            if (art is { } picture)
            {
                StoragePaint.Wallpaper(c, well, picture.Art, picture.Average, BoxBackground.Style, unit);
                return;
            }
            var inner = SKRect.Inflate(well, -3 * unit, -3 * unit);
            using var tint = new SKPaint { Color = PksmPaint.Mix(tone, StoragePaint.Well, 0.7f), IsAntialias = true };
            c.DrawRoundRect(inner, 25 * unit, 25 * unit, tint);
        }, _wells[index], art is { } key ? (object)key : tone);

        var layout = BoxGridRenderer.StorageMetrics(new SKSize(info.Width, info.Height), ShapeOf(index));
        // The party uses the middle row only: the rest of the box is veiled.
        if (ShowsParty(index))
        {
            using var veil = new SKPaint { Color = StoragePaint.Well.WithAlpha(215), IsAntialias = true };
            var top = layout.Cell(PairedStorage.PartyCell(0));
            canvas.DrawRect(new SKRect(layout.Area.Left, layout.Area.Top, layout.Area.Right, top.Top), veil);
            canvas.DrawRect(new SKRect(layout.Area.Left, top.Bottom, layout.Area.Right, layout.Area.Bottom), veil);
        }
        // HOME's own boxes: whether each Pokémon's game copy is in sync with it.
        if (side is HomeSide homeSide) PaintSyncBadges(canvas, layout, homeSide.View, side.Box, slots, held, index);
        // A game's or the Bank's Pokémon linked to HOME, when the setting is on.
        else if (side.Kind is PairedSideKind.Game or PairedSideKind.Bank)
        {
            var document = side.Kind == PairedSideKind.Bank ? HomeLink.BankDocument
                : _services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId;
            var version = side is GameSide game
                ? game.ViewModel.MutationGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Join("|", slots.Select(s => $"{s.Species}:{s.Nickname}"));
            var badges = HomeBadges.For(document, side.Box, version, slots.Length,
                slot => slots[slot].Species is not null && side.Read(side.Box, slot) is { } mon ? (mon.Data, mon.Format) : null);
            if (badges is not null)
                for (var i = 0; i < badges.Length; i++)
                    if (badges[i] is { } state && slots[i].Species is not null
                        && !(held is { } lifted && lifted.Side == index && lifted.Box == side.Box && lifted.Slots.Contains(i)))
                        StoragePaint.HomeSyncBadge(canvas, layout.Cell(i), state, layout.Unit, slots[i].IsShiny);
        }
        // ⛔ in a trade, on the Pokémon that wouldn't be legal in the game the trade is with.
        if (ReferenceEquals(side, _bank) && TradingWith is { } tradeGame)
            for (var i = 0; i < slots.Length; i++)
                if (slots[i].Species is not null && NotLegalIn(tradeGame, side.Box, i))
                    PaintNoEntry(canvas, layout.Cell(i), layout.Unit);
        // ⛔ on the Bank's Pokémon the game on the right cannot take.
        if (side.Kind == PairedSideKind.Bank && _right.Kind == PairedSideKind.Game)
            for (var i = 0; i < slots.Length; i++)
                if (slots[i].Species is not null && CannotGoRight(side.Box, i))
                    PaintNoEntry(canvas, layout.Cell(i), layout.Unit);

        // A lifted group rides under the pointer in the arrangement it was lifted in.
        if (carriedHere && group)
        {
            var at = layout.Cell(_cursor.Slot);
            for (var i = held!.Slots.Count - 1; i >= 0; i--)
            {
                var dc = held.Slots[i] % PairedStorage.Columns - held.Anchor % PairedStorage.Columns;
                var dr = held.Slots[i] / PairedStorage.Columns - held.Anchor / PairedStorage.Columns;
                var seat = SKRect.Create(at.Left + dc * layout.CellWidth, at.Top + dr * layout.CellHeight, layout.CellWidth, layout.CellHeight);
                BoxGridRenderer.DrawCarried(canvas, seat, layout.Unit, held.Pokemon[i], _sprites, _frames[index].Request);
            }
            StoragePaint.Pointer(canvas, at, layout.Unit, _mode == PairedCursorMode.Range, ModeColor);
            StoragePaint.CarryCount(canvas, at, layout.Unit, held.Pokemon.Count, BoxBrowserPage.PixelTypeface());
        }

        if (focused && held is null && slots[_cursor.Slot].Species is not null)
        {
            var name = _info is { } shown && _infoAt == (index, side.Box, _cursor.Slot) ? shown.DisplayName : slots[_cursor.Slot].Nickname ?? "";
            if (name.Length > 0) PaintNameLabel(canvas, info, layout, index, _cursor.Slot, name);
        }
    }

    /// <summary>
    /// The name over the cursor, on the app's panel with a line in the mode's colour along its
    /// foot. It hangs above the pointer, which sits under its left end on the outer half of the
    /// Bank, under its right end on the outer half of the right side, and under its middle on the
    /// two inner halves, so the label always opens towards the middle of the screen.
    /// </summary>
    private void PaintNameLabel(SKCanvas canvas, SKImageInfo info, BoxGridRenderer.StorageLayout layout, int index, int slot, string name)
    {
        var u = layout.Unit;
        var cell = layout.Cell(slot);
        using var font = new SKFont(BoxBrowserPage.PixelTypeface(), 38 * u);
        var width = font.MeasureText(name) + 40 * u;
        var height = 56 * u;
        var bottom = cell.Top - 14 * u;
        var column = slot % PairedStorage.Columns;
        var half = PairedStorage.Columns / 2;
        var pointerHalf = 30 * u;
        float left;
        if (index == PairedSpot.Left && column < half) left = cell.MidX - pointerHalf;
        else if (index == PairedSpot.Right && column >= half) left = cell.MidX + pointerHalf - width;
        else left = cell.MidX - width / 2;
        left = Math.Clamp(left, 2 * u, Math.Max(2 * u, info.Width - width - 5 * u));
        var plate = new SKRect(left, bottom - height, left + width, bottom);
        PaintPlate(canvas, plate, name, font, u);
    }

    /// <summary>A label plate in the app's style: the device panel, ink text, the mode's line under it.</summary>
    private void PaintPlate(SKCanvas canvas, SKRect plate, string text, SKFont font, float u)
    {
        PksmPaint.Panel(canvas, plate, Pksm.Paper, 8 * u);
        var line = new SKRect(plate.Left + 6 * u, plate.Bottom - 10 * u, plate.Right - 6 * u, plate.Bottom - 4 * u);
        using (var accent = new SKPaint { Color = ModeColor, IsAntialias = true })
            canvas.DrawRoundRect(line, 2 * u, 2 * u, accent);
        var textMid = (plate.Top + line.Top) / 2;
        PksmPaint.ShadowText(canvas, text, plate.MidX, textMid + font.Size * 0.36f, font, Pksm.Ink, Pksm.LogoVoid, SKTextAlign.Center);
    }

    /// <summary>The HOME sync badge on every linked HOME Pokémon (green: in sync; amber: one side behind).</summary>
    private void PaintSyncBadges(SKCanvas canvas, BoxGridRenderer.StorageLayout layout, HomeBankView view, int box,
        SlotSummary[] slots, Held? held, int index)
    {
        var sync = HomeSyncStates(_services);
        var entries = view.GetAll().Where(e => e.Box == box).ToDictionary(e => e.Slot);
        for (var i = 0; i < slots.Length; i++)
        {
            if (slots[i].Species is null) continue;
            if (held is { } h && h.Side == index && h.Box == box && h.Slots.Contains(i)) continue;
            if (!entries.TryGetValue(i, out var entry)) continue;
            if (view.TrackerOf(entry.Id) is { } tracker && sync.TryGetValue(tracker, out var state))
                StoragePaint.HomeSyncBadge(canvas, layout.Cell(i), state, layout.Unit, slots[i].IsShiny);
        }
    }

    /// <summary>
    /// Each linked HOME Pokémon's sync, from the last check (see <see cref="HomeBadges.Combine"/>).
    /// Pokémon with no link, or only links still to confirm or whose copy is gone, are left out:
    /// they get no badge.
    /// </summary>
    internal static IReadOnlyDictionary<ulong, HomeSync> HomeSyncStates(IServiceProvider services)
    {
        var statuses = services.GetService<HomeTrackerService>()?.Statuses ?? [];
        var result = new Dictionary<ulong, HomeSync>();
        foreach (var group in statuses.GroupBy(s => s.Link.Tracker))
            if (HomeBadges.Combine(group.Select(s => s.State)) is { } state) result[group.Key] = state;
        return result;
    }

    private bool CannotGoRight(int box, int slot)
    {
        if (_bank.Entry(box, slot) is not { } entry) return false;
        if (_cannotGo.TryGetValue(entry.Id, out var known)) return known;
        var snapshot = _services.GetService<ISaveSessionService>()?.Current?.Snapshot;
        var refused = snapshot is not null && TransferCompatibility.ExplainRefusal(_bank.Bank.GetData(entry.Id), entry.Info.Nickname,
            snapshot, _right.Title, entry.Info.Format) is not null;
        _cannotGo[entry.Id] = refused;
        return refused;
    }

    /// <summary>The game a trade on this page is with: the pick page's, or the live trade's; null otherwise.</summary>
    private TradeGame? TradingWith => _pickGame ?? _trade?.Game;

    private readonly Dictionary<Guid, bool> _notLegal = [];
    private readonly HashSet<Guid> _checkingLegal = [];
    private static readonly SemaphoreSlim LegalGate = new(1, 1);

    /// <summary>Whether the Pokémon in a slot wouldn't be legal in <paramref name="game"/>: known once checked, in the
    /// background one at a time; false until then.</summary>
    private bool NotLegalIn(TradeGame game, int box, int slot)
    {
        if (_bank.Entry(box, slot) is not { } entry) return false;
        if (_notLegal.TryGetValue(entry.Id, out var known)) return known;
        if (_checkingLegal.Add(entry.Id)) _ = CheckLegalAsync(entry, game);
        return false;
    }

    private async Task CheckLegalAsync(BankEntry entry, TradeGame game)
    {
        byte[] data;
        try { data = _bank.Bank.GetData(entry.Id); }
        catch (KeyNotFoundException) { _checkingLegal.Remove(entry.Id); return; }
        var engine = _services.GetRequiredService<ISaveEngine>();
        var legality = _services.GetRequiredService<ILegalityService>();
        await LegalGate.WaitAsync();
        bool legal;
        try
        {
            legal = await Task.Run(() =>
            {
                try { return TradeFlow.LegalIn(engine, legality, data, entry.Info.Format, game); }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
                {
                    AppLog.Warn("trade", $"{entry.Info.Nickname} couldn't be checked for {game.Name}: {error.Message}");
                    return true;
                }
            });
        }
        finally { LegalGate.Release(); }
        _notLegal[entry.Id] = !legal;
        _checkingLegal.Remove(entry.Id);
        if (!legal) MainThread.BeginInvokeOnMainThread(Repaint);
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

    /// <summary>Box Spaces: every box of the side as a tile (filled ones marked), the cursor's framed and named.</summary>
    private void PaintSpaces(SKCanvas canvas, SKImageInfo info, int index)
    {
        var side = Side(index);
        var layout = BoxGridRenderer.StorageMetrics(new SKSize(info.Width, info.Height));
        var u = layout.Unit;
        StoragePaint.WellPanel(canvas, new SKRect(0, 0, info.Width, info.Height), u);
        var first = _spacesPage[index] * PairedStorage.SlotsPerBox;
        using var font = new SKFont(BoxBrowserPage.PixelTypeface(), 30 * u);
        SKRect? chosen = null;
        for (var i = 0; i < PairedStorage.SlotsPerBox && first + i < side.BoxCount; i++)
        {
            var box = first + i;
            var filled = side.Slots(box).Count(s => s.Species is not null);
            var cell = SKRect.Inflate(layout.Cell(i), -10 * u, -10 * u);
            var tone = side.Kind == PairedSideKind.Bank ? BankBoxArt.Tone(box) : Pksm.BoxWallpapers[box % Pksm.BoxWallpapers.Length];
            using var tile = new SKPaint { Color = PksmPaint.Mix(tone, StoragePaint.Well, filled == 0 ? 0.8f : 0.45f), IsAntialias = true };
            canvas.DrawRoundRect(cell, 12 * u, 12 * u, tile);
            // The fill as a bar along the tile's foot; a full box's bar is gold.
            var bar = new SKRect(cell.Left + 10 * u, cell.Bottom - 14 * u, cell.Right - 10 * u, cell.Bottom - 8 * u);
            using (var track = new SKPaint { Color = Pksm.LogoVoid.WithAlpha(150), IsAntialias = true })
                canvas.DrawRoundRect(bar, 3 * u, 3 * u, track);
            if (filled > 0)
            {
                using var amount = new SKPaint { Color = filled >= Capacity(side) ? Pksm.ShinyGold : Pksm.Ink, IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(bar.Left, bar.Top, bar.Left + bar.Width * Math.Min(1f, filled / (float)Capacity(side)), bar.Bottom), 3 * u, 3 * u, amount);
            }
            PksmPaint.ShadowText(canvas, $"{box + 1}", cell.MidX, cell.MidY + font.Size * 0.2f, font, Pksm.Ink, Pksm.LogoVoid, SKTextAlign.Center);
            if (_cursor.Side == index && _cursor.Slot == i) chosen = cell;
        }
        if (chosen is not { } on) return;
        using (var ring = new SKPaint { Color = ModeColor, IsStroke = true, StrokeWidth = 5 * u, IsAntialias = true })
            canvas.DrawRoundRect(on, 12 * u, 12 * u, ring);
        var shownBox = first + _cursor.Slot;
        var name = $"{side.BoxName(shownBox)} · {side.Slots(shownBox).Count(s => s.Species is not null)}/{Capacity(side)}";
        var width = font.MeasureText(name) + 36 * u;
        var plate = new SKRect(on.MidX - width / 2, on.Top - 52 * u, on.MidX + width / 2, on.Top - 6 * u);
        if (plate.Top < -_headroom[index]) plate.Offset(0, on.Bottom + 52 * u - plate.Bottom);
        if (plate.Left < 2 * u) plate.Offset(2 * u - plate.Left, 0);
        if (plate.Right > info.Width - 5 * u) plate.Offset(info.Width - 5 * u - plate.Right, 0);
        PaintPlate(canvas, plate, name, font, u);
    }

    // ── The game's box wallpapers (as its box screen loads them) ─────────────

    private static readonly Dictionary<string, (SKImage Art, SKColor Average)?> GameWallpapers = new(StringComparer.Ordinal);
    private static readonly HashSet<string> GameWallpapersLoading = new(StringComparer.Ordinal);
    private (ISaveEngineSession Session, int Box, long Generation, string Asset)? _wallpaperKey;

    /// <summary>The wallpaper the game stores for the box, or for games that store none the Emerald set in turn.</summary>
    private (SKImage Art, SKColor Average)? GameWallpaper(GameSide game, int box)
    {
        if (game.Session is not { } session || box < 0) return null;
        string asset;
        if (_wallpaperKey is { } key && key.Session == session && key.Box == box && key.Generation == game.ViewModel.MutationGeneration)
            asset = key.Asset;
        else
        {
            string? stored = null;
            try
            {
                if (BoxLayoutService.SupportsWallpapers(session) && box < game.ViewModel.BoxCount)
                    stored = BoxLayoutService.GetBox(session, box).WallpaperAsset;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
            asset = stored ?? $"box_wp{box % 16 + 1:00}e";
            _wallpaperKey = (session, box, game.ViewModel.MutationGeneration, asset);
        }
        if (GameWallpapers.TryGetValue(asset, out var art)) return art;
        if (GameWallpapersLoading.Add(asset)) _ = LoadWallpaperAsync(asset);
        return null;
    }

    private async Task LoadWallpaperAsync(string asset)
    {
        (SKImage, SKColor)? art = null;
        try
        {
            art = await Task.Run(async () =>
            {
                await using var stream = await FileSystem.OpenAppPackageFileAsync($"wallpapers/{asset}.png");
                using var bitmap = SKBitmap.Decode(stream);
                return bitmap is null ? ((SKImage, SKColor)?)null : (SKImage.FromBitmap(bitmap), StoragePaint.AverageColor(bitmap));
            });
        }
        catch (Exception error) when (error is IOException or FileNotFoundException) { }
        GameWallpapers[asset] = art;
        GameWallpapersLoading.Remove(asset);
        _boxes[PairedSpot.Right].InvalidateSurface();
    }

    // ── Touch: tap to select, tap again to act, drag to move ─────────────────

    private SKPoint? _pressAt;
    private PairedSpot? _pressSpot;
    private bool _dragging;

    private void TouchBox(int index, SKTouchEventArgs args)
    {
        args.Handled = true;
        if (_busy) return;
        var p = args.Location;
        var view = _boxes[index];
        var pixels = view.Width > 0 ? view.CanvasSize.Width / (float)view.Width : 1f;
        switch (args.ActionType)
        {
            case SKTouchAction.Pressed:
                _pressAt = p;
                _pressSpot = SpotAt(index, p);
                _dragging = false;
                return;
            case SKTouchAction.Moved:
                // A drag starts only past a few points: a tap on a 7" screen never becomes one.
                if (_pressAt is { } start && !_dragging && SKPoint.Distance(start, p) > 10 * pixels
                    && _pressSpot is { InGrid: true } from && _held is null && !_spaces[from.Side])
                {
                    _cursor = from;
                    PickUp([from.Slot]);
                    _dragging = _held is not null;
                }
                if (_dragging && SpotAt(index, p) is { InGrid: true } over && over != _cursor && !_spaces[over.Side])
                {
                    _cursor = over;
                    Repaint();
                }
                return;
            case SKTouchAction.Released:
                var spot = SpotAt(index, p);
                if (_dragging)
                {
                    _dragging = false;
                    if (spot is { InGrid: true } drop && !_spaces[drop.Side]) { _cursor = drop; _ = DropAsync(swap: true); }
                    else PutBack();
                    return;
                }
                if (_pressSpot is { } pressed && spot == pressed) TapAt(pressed);
                return;
        }
    }

    private void TapAt(PairedSpot at)
    {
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
        if (!again) SoundEffects.Play(SoundCue.CursorMove);
        _cursor = at;
        Repaint();
        LoadInfo();
        if (again || _held is not null) _ = ConfirmAsync();
    }

    /// <summary>
    /// The slot under a touch on side <paramref name="index"/>'s box, on whichever side it is
    /// now over: a finger that started on one box and crossed to the other lands there.
    /// </summary>
    private PairedSpot? SpotAt(int index, SKPoint touch)
    {
        var origin = Placement(_boxes[index]);
        for (var side = 0; side < 2; side++)
        {
            var view = _boxes[side];
            if (view.Width <= 0) continue;
            var pixels = view.CanvasSize.Width / (float)view.Width;
            var at = Placement(view);
            var p = new SKPoint(touch.X + (float)(origin.X - at.X) * pixels, touch.Y + (float)(origin.Y - at.Y) * pixels - _headroom[side]);
            var size = new SKSize(view.CanvasSize.Width, view.CanvasSize.Height - _headroom[side]);
            if (p.X < 0 || p.Y < 0 || p.X > size.Width || p.Y > size.Height) continue;
            if (side == PairedSpot.Right && !HasRight) return null;
            var slot = BoxGridRenderer.StorageSlotFromTouch(size, p, ShapeOf(side));
            if (slot < 0) return null;
            if (!_spaces[side] && !Usable(side, slot)) return null; // the party's row, a smaller box's block
            if (_spaces[side] && _spacesPage[side] * PairedStorage.SlotsPerBox + slot >= Side(side).BoxCount) return null;
            return new PairedSpot(side, slot);
        }
        return null;
    }

    /// <summary>A view's place on the page, in device-independent units.</summary>
    private static Point Placement(VisualElement view)
    {
        double x = 0, y = 0;
        for (Element? e = view; e is VisualElement v && e is not Page; e = e.Parent)
        {
            x += v.X;
            y += v.Y;
        }
        return new Point(x, y);
    }
}
