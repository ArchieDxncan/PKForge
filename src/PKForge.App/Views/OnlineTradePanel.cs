using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.Chrome;
using PKForge.Domain;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace PKForge.App.Views;

/// <summary>
/// The trade, as the games show it, once a Pokémon from the PokeLDN bank is offered (<see cref="OnlineTradeSession"/>):
/// your offer on the left and the Switch's on the right, each on a <see cref="TradeCard"/>; what is happening in a line;
/// a menu of Trade it (asked once more, as the games do), the summaries and Change offer. After Trade it the window
/// waits for the Switch's decision: it confirms and the trade goes ahead, or it backs out or picks again and the menu
/// comes back with what it offers now. The trade scene plays, what came over takes the place of what went, and the
/// screen closes for the next pick; backing out of the page ends the trade. Before that, the side panel shows both offers (<see cref="PaintSummary"/>).
/// </summary>
internal sealed class OnlineTradePanel
{
    private readonly Grid _host;
    private readonly OnlineTradeSession _session;
    private readonly Action<string> _say;
    private readonly Action _refresh;
    private readonly ISpriteService _sprites;
    private readonly ISaveEngine _engine;
    private readonly ILegalityService _legality;
    private readonly TradeScreen.ScreenBank _bank = new();
    private readonly TradeCard _leftPanel;
    private readonly TradeCard _rightPanel;
    private readonly TradeCard _theirsCard;
    private readonly TradeCard _selectedCard;
    // The trade window's views: made new for each window (BuildViews), since a view moved between windows is still
    // held by the last one's native layout on Windows and can't join the next.
    private SKCanvasView _left = null!;
    private SKCanvasView _right = null!;
    private Label _leftCaption = null!;
    private Label _rightCaption = null!;
    private Label _status = null!;
    private Button _trade = null!;
    private Button _change = null!;
    // The wait after Trade it, for the Switch's decision: its own window, with Don't trade.
    private Grid? _waitOverlay;
    private PadOverlay? _waitPad;
    private Label? _waitStatus;
    private Button? _dontTrade;
    // The Switch's offer as it stood when Trade it was confirmed: a change or withdrawal after it is their decision.
    private byte[]? _acceptedTheirs;
    private int _acceptedRound;
    private Button _mineSummary = null!;
    private Button _theirSummary = null!;
    private bool _summaryOpen;

    private Grid? _overlay;
    private PadOverlay? _pad;
    private BankEntry? _offered;
    // What takes in what came over when the offer's trade completes (the game's record; returns the status line).
    private Func<byte[], Task<string>>? _arrive;
    // Who what comes over arrives with (the save's trainer), recorded when it evolves on arriving.
    private string? _receiver;
    // The trade's screen closing once the trade has ended (with why), and whether it has been told.
    private readonly Func<string, Task>? _ended;
    private bool _endTold;
    private byte[]? _theirsShown;
    private BankEntry? _theirs;
    private bool? _theirsLegal;
    private bool _trading;
    // The pad's cursor on the buttons: Left/Right move it, A presses the button under it.
    private Button[] _buttons = [];
    private (Color? Background, Color? Text)[] _resting = [];
    private int _focus;

    public OnlineTradePanel(Grid host, OnlineTradeSession session, Action<string> say, Action refresh, Func<string, Task>? ended = null)
    {
        _ended = ended;
        _host = host;
        _session = session;
        _say = say;
        _refresh = refresh;
        var services = IPlatformApplication.Current!.Services;
        _sprites = services.GetRequiredService<ISpriteService>();
        _engine = services.GetRequiredService<ISaveEngine>();
        _legality = services.GetRequiredService<ILegalityService>();
        // Your offer faces right, toward the other's, as the games' trade screens have them.
        _leftPanel = new TradeCard(_sprites, () => MainThread.BeginInvokeOnMainThread(_left.InvalidateSurface)) { FacesRight = true };
        _rightPanel = new TradeCard(_sprites, () => MainThread.BeginInvokeOnMainThread(_right.InvalidateSurface));
        _theirsCard = new TradeCard(_sprites, Repaint);
        _selectedCard = new TradeCard(_sprites, Repaint) { FacesRight = true };
        BuildViews();
        session.Changed += () => MainThread.BeginInvokeOnMainThread(Update);
        session.Traded += record => MainThread.BeginInvokeOnMainThread(() => _ = TradedAsync(record));
        Update();
    }

    /// <summary>Something the side panel shows changed. Any thread.</summary>
    public event Action? Changed;

    private void Repaint() => Changed?.Invoke();

    /// <summary>The trade window's views, new: the cards, captions, status line and buttons.</summary>
    private void BuildViews()
    {
        _left = new SKCanvasView { InputTransparent = true, HeightRequest = TradeScreen.CardHeight };
        _right = new SKCanvasView { InputTransparent = true, HeightRequest = TradeScreen.CardHeight };
        _leftCaption = Caption();
        _rightCaption = Caption();
        _left.PaintSurface += PaintGuard.Wrap("OnlineTrade.Left", (_, e) => _leftPanel.Paint(e.Surface.Canvas, e.Info, _offered, _bank, "Nothing offered."));
        _right.PaintSurface += PaintGuard.Wrap("OnlineTrade.Right", (_, e) => _rightPanel.Paint(e.Surface.Canvas, e.Info, _theirs, _bank, "Waiting for the Switch to choose…"));
        _status = new Label
        {
            TextColor = UiTokens.Ink0, FontFamily = DsChrome.PixelFont, FontSize = 15, LineBreakMode = LineBreakMode.WordWrap,
            HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center,
        };
        _trade = MenuButton("Trade it", UiTokens.Green, primary: true, icon: "trade");
        _trade.Clicked += (_, _) => TradeIt();
        _theirSummary = MenuButton("Check the other Pokémon's summary", UiTokens.Ink1);
        _theirSummary.Clicked += async (_, _) => await SummaryAsync(_theirs);
        _mineSummary = MenuButton("Check summary", UiTokens.Ink1);
        _mineSummary.Clicked += async (_, _) => await SummaryAsync(_offered);
        _change = MenuButton("Change offer", UiTokens.Ink1);
        _change.Clicked += (_, _) => ChangeOffer();
        _buttons = [_trade, _theirSummary, _mineSummary, _change];
        _resting = [.. _buttons.Select(b => (b.BackgroundColor, b.TextColor))];
    }

    private PKForge.Engine.TradeGame Game => _session.Game;

    // The player on the Switch: the trainer holding what it offers (its record names them), else the name pokeldn's log
    // gave the console, else just "your Switch".
    private string? _player;

    private string Who => _player ?? _session.Trainer ?? "your Switch";

    /// <summary>
    /// Offers <paramref name="record"/>, the session game's own record (<paramref name="info"/> when PKHeX can't describe
    /// it), sent as that game's console sends it, and opens the trade. <paramref name="arrive"/> takes in what comes over once the trade completes, where the offered one was;
    /// <paramref name="receiver"/> is who it arrives with (a save's trainer), when known.
    /// </summary>
    public void Offer(byte[] record, BankEntryInfo info, Func<byte[], Task<string>> arrive, string? receiver = null)
    {
        _receiver = receiver;
        info = _engine.TryDescribeEntity(record, info.SourceName, Game.Format) ?? info;
        _offered = _bank.Put(new TradeScreen.Mon(record, info));
        _arrive = arrive;
        _session.Partner.Offer(PKForge.Engine.LiveTradeWire.ToWire(Game, record));
        Open();
        Update();
        // Put up for trade, it cries.
        Cry(_offered);
    }

    private void Open()
    {
        if (_overlay is not null) return;
        // New views for each window: ones that sat in the last window are still held by its native layout on Windows.
        BuildViews();
        var sides = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)],
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
            ColumnSpacing = 12,
            RowSpacing = 4,
        };
        sides.Add(_left, 0, 0);
        sides.Add(_right, 1, 0);
        sides.Add(_leftCaption, 0, 1);
        sides.Add(_rightCaption, 1, 1);
        // What is happening on the left, the menu on the right, as the games lay out their trade screen.
        // The menu keeps room for all four lines, so the window never changes size as lines come and go; the message
        // box is two lines tall (two sentences, one a line) beside the menu's first two.
        var menu = new VerticalStackLayout { Spacing = MenuGap, VerticalOptions = LayoutOptions.Start };
        foreach (var button in _buttons) menu.Add(button);
        var bottom = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(new GridLength(MenuWidth))],
            ColumnSpacing = 12,
            HeightRequest = _buttons.Length * MenuLine + (_buttons.Length - 1) * MenuGap,
        };
        var message = TradeScreen.MessageBox(_status);
        _status.MaxLines = 2;
        message.HeightRequest = 2 * MenuLine + MenuGap;
        message.VerticalOptions = LayoutOptions.Start;
        bottom.Add(message, 0, 0);
        bottom.Add(menu, 1, 0);
        var header = Kit.HeaderBar(Title);
        _title = (header as Border)?.Content as Label;
        var content = new VerticalStackLayout { Spacing = 10, Children = { header, sides, bottom } };
        var window = Kit.OverlayWindow(_host, content, preferredMaxWidth: 980, padding: 16, scroll: true);
        window.WidthRequest = window.MaximumWidthRequest;
        // The trade stands on its own: nothing behind it shows through.
        _overlay = Kit.AttachOverlay(_host, window, ChangeOffer, UiTokens.ScrimSolid);
        _focus = 0;
        _pad = new PadOverlay(ChangeOffer, PressFocused, button => button switch
        {
            PadButton.Up or PadButton.Left => MoveFocus(-1),
            PadButton.Down or PadButton.Right => MoveFocus(1),
            _ => false,
        });
        ShowFocus();
    }

    /// <summary>How wide the trade menu's column is.</summary>
    private const double MenuWidth = 340;

    /// <summary>How tall each line of the trade menu is, and the gap between them.</summary>
    private const double MenuLine = 40, MenuGap = 8;

    /// <summary>The trade window's title, which names who the trade is with once that is known.</summary>
    private Label? _title;

    private string Title => $"Trading with {Who}";

    /// <summary>The line said while the trade goes through, as the games say it.</summary>
    private const string Communicating = "Communicating.\nPlease stand by…";

    /// <summary>A Pokémon's cry, as the games play it when one is put up for trade (when cries are on).</summary>
    private static void Cry(BankEntry? entry)
    {
        if (entry is null) return;
        IPlatformApplication.Current?.Services.GetService<CryService>()?.Play(entry.Info.Species, entry.Info.Form, entry.Info.Generation,
            entry.Info.Traits?.Gigantamax == true);
    }

    /// <summary>One line of the trade menu: as wide as the menu, its text from the left.</summary>
    private static Button MenuButton(string text, Color accent, bool primary = false, string? icon = null)
    {
        var button = Kit.Capsule(text, accent, primary, icon);
        button.HorizontalOptions = LayoutOptions.Fill;
        button.HeightRequest = MenuLine;
        button.LineBreakMode = LineBreakMode.TailTruncation;
        return button;
    }

    private bool MoveFocus(int step)
    {
        for (var i = 1; i < _buttons.Length; i++)
        {
            var next = ((_focus + step * i) % _buttons.Length + _buttons.Length) % _buttons.Length;
            if (!_buttons[next].IsEnabled) continue;
            _focus = next;
            SoundEffects.Play(SoundCue.CursorMove);
            break;
        }
        ShowFocus();
        return true;
    }

    /// <summary>The cursor on an enabled button (the first, when its own went grey), drawn as the pad's focus.</summary>
    private void ShowFocus()
    {
        if (_overlay is null) return;
        if (!_buttons[_focus].IsEnabled && Array.FindIndex(_buttons, b => b.IsEnabled) is var first and >= 0) _focus = first;
        for (var i = 0; i < _buttons.Length; i++) Kit.SetButtonFocus(_buttons[i], i == _focus, _resting[i].Background, _resting[i].Text);
    }

    private void PressFocused()
    {
        if (!_buttons[_focus].IsEnabled) return;
        if (_buttons[_focus] == _trade) TradeIt();
        else if (_buttons[_focus] == _mineSummary) _ = SummaryAsync(_offered);
        else if (_buttons[_focus] == _theirSummary) _ = SummaryAsync(_theirs);
        else if (_buttons[_focus] == _change) ChangeOffer();
    }

    private void Close()
    {
        if (_overlay is null) return;
        _host.Remove(_overlay);
        _overlay = null;
        _pad?.Dispose();
        _pad = null;
    }

    /// <summary>Everything on screen from where the trade is now.</summary>
    private void Update()
    {
        if (_session.Ended is { } ended)
        {
            // A trade under way finishes its scene first; then the whole trade screen closes.
            if (_trading) return;
            Close();
            HideWaiting();
            _status.Text = ended;
            Repaint();
            _say(ended);
            if (!_endTold && _ended is not null)
            {
                _endTold = true;
                _ = _ended(ended);
            }
            return;
        }
        var theirs = _session.Partner.Theirs;
        if (!ReferenceEquals(theirs.Offer, _theirsShown)) _ = ShowTheirsAsync(theirs.Offer);
        // pokeldn's check refused what PKForge sent: it is no longer on offer there.
        if (theirs.Refused.Length > 0 && _offered is not null && _session.Partner.MyOffer is null)
        {
            _offered = null;
            _arrive = null;
            Close();
            HideWaiting();
            _ = PadMenu.ShowAsync(_host, "pokeldn refused it", theirs.Refused, "OK");
            return;
        }
        // pokeldn hosts under PKForge's name: the Switch's own trainer comes from pokeldn's log.
        var who = Who;
        // Waiting after Trade it: the Switch confirming goes ahead (the trade itself closes the wait); backing out or
        // picking again is its decision too, and the menu comes back with what it offers now.
        if (_waitOverlay is not null && !_trading && _session.Partner.Round == _acceptedRound)
        {
            var same = theirs.Offer is { } now && _acceptedTheirs is not null && now.AsSpan().SequenceEqual(_acceptedTheirs);
            if (!same)
            {
                if (_session.Partner.MyAccepted) _session.Partner.Unaccept();
                _acceptedTheirs = null;
                HideWaiting();
                Open();
                _say(theirs.Offer is null ? $"{Capital(who)} didn't trade. Waiting for them to choose again…"
                    : $"{Capital(who)} changed their offer. Look at it, then choose Trade it again.");
            }
            else if (_waitStatus is not null && _dontTrade is not null)
            {
                _waitStatus.Text = theirs.Accepted ? Communicating : $"Waiting for {who}'s decision…";
                _dontTrade.IsEnabled = _dontTrade.IsVisible = !theirs.Accepted;
            }
        }
        var mine = _offered?.Info.Nickname ?? "your Pokémon";
        var accepted = _session.Partner.MyAccepted;
        // Two lines at most, one sentence each.
        _status.Text = _trading ? Communicating
            : !_session.SwitchHere && _session.Status?.Text == PokeldnTrade.SwitchLeft ? $"{Capital(who)} left.\nWaiting for them to join again…"
            : !_session.SwitchHere ? "Waiting for the Switch to link.\nHelp shows how to link it."
            : _offered is null && theirs.Offer is null ? $"Linked with {who}.\nPick a Pokémon and choose Trade it."
            : _offered is null ? $"{Capital(who)} offers {_theirs?.Info.Nickname ?? "a Pokémon"}.\nPick yours and choose Trade it."
            : theirs.Offer is null ? $"Waiting for {who} to choose a Pokémon…"
            : accepted && theirs.Accepted ? Communicating
            : accepted ? $"Waiting for {who} to confirm…"
            : theirs.Accepted ? $"{Capital(who)} wants to trade.\nTrade your {mine} for {_theirs?.Info.Nickname ?? "it"}?"
            : $"{Capital(who)} offers {_theirs?.Info.Nickname ?? "a Pokémon"}.\nTrade your {mine} for it?";
        if (_title is not null) _title.Text = Title;
        _trade.IsEnabled = !_trading && theirs.Offer is not null && _theirs is not null && _offered is not null && !accepted;
        _change.IsEnabled = !_trading && !(accepted && theirs.Accepted);
        _mineSummary.IsEnabled = !_trading && _offered is not null;
        _theirSummary.IsEnabled = !_trading && _theirs is not null;
        // What can't be chosen now isn't in the menu at all.
        foreach (var button in _buttons) button.IsVisible = button.IsEnabled;
        _leftCaption.Text = "Your offer";
        _rightCaption.Text = _theirs is null ? $"{Capital(who)}'s offer" : _theirsLegal switch
        {
            false => $"{Capital(who)}'s offer · not legal by PKHeX",
            _ => $"{Capital(who)}'s offer",
        };
        _rightCaption.TextColor = _theirsLegal == false ? UiTokens.Bad : UiTokens.InkSoft;
        ShowFocus();
        Repaint();
    }

    /// <summary>The steps on the Switch to link with <paramref name="session"/>, for the Link Trade guide.</summary>
    internal static IReadOnlyList<string> LinkSteps(OnlineTradeSession session) =>
        session.Game != PKForge.Engine.TradeGames.SwordShield
            ? PokeldnGames.Steps(session.Game.Key, PokeldnRole.Host, session.LinkCode)
            : session.LinkCode.Length > 0
                ? ["Turn on LAN mode: Options, then L, R and the Left Stick together.", $"Y-Comm › Link Trade › Set Link Code {session.LinkCode[..4]} {session.LinkCode[4..]}, then search.", "Offer and confirm on the trade screen."]
                : ["Turn on LAN mode: Options, then L, R and the Left Stick together.", "Y-Comm › Link Trade, then search with no Link Code.", "Offer and confirm on the trade screen."];

    private static string WaitingText(OnlineTradeSession session) =>
        session.Game != PKForge.Engine.TradeGames.SwordShield
            ? $"On the Switch: {PokeldnGames.Steps(session.Game.Key, PokeldnRole.Host, session.LinkCode)[2]}"
            : session.LinkCode.Length > 0
                ? $"On the Switch: Y-Comm › Link Trade › Set Link Code {session.LinkCode[..4]} {session.LinkCode[4..]}, then search."
                : "On the Switch: Y-Comm › Link Trade, then search with no Link Code.";

    /// <summary>
    /// Waits, on a small screen over <paramref name="host"/>, for the Switch to link with <paramref name="session"/>: true
    /// once it has; false when the trade ends first or Cancel is pressed (the trade is then stopped).
    /// </summary>
    public static async Task<bool> WaitForSwitchAsync(Grid host, OnlineTradeSession session)
    {
        var linked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var status = new Label
        {
            TextColor = UiTokens.Ink0, FontFamily = DsChrome.PixelFont, FontSize = 15, HorizontalTextAlignment = TextAlignment.Center,
            Text = "Starting pokeldn…",
        };
        var hint = new Label { TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextBody, HorizontalTextAlignment = TextAlignment.Center, Text = WaitingText(session) };
        var cancel = Kit.Capsule("Cancel", UiTokens.Ink1);
        cancel.HorizontalOptions = LayoutOptions.Center;
        cancel.Clicked += (_, _) => linked.TrySetResult(false);
        const string title = "Link Trade";
        // How long it has waited; after a minute with no Switch, what to look at.
        var clock = new Label { TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextBody, HorizontalTextAlignment = TextAlignment.Center, Text = "Waiting 0:00" };
        var content = new VerticalStackLayout { Spacing = 12, Children = { Kit.HeaderBar(title), TradeScreen.MessageBox(status, hint, clock), cancel } };
        var window = Kit.OverlayWindow(host, content, preferredMaxWidth: 620, padding: 16);
        var started = DateTime.UtcNow;
        var timer = host.Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            var waited = DateTime.UtcNow - started;
            clock.Text = $"Waiting {(int)waited.TotalMinutes}:{waited.Seconds:00}";
            if (waited >= StillWaitingAfter && session.Status?.Stage is not PokeldnStage.Failed) hint.Text = StillWaiting(session);
        };
        timer.Start();
        var overlay = Kit.AttachOverlay(host, window, () => linked.TrySetResult(false));
        using var pad = new PadOverlay(() => linked.TrySetResult(false), () => { });
        // Starting pokeldn, then searching; the trade opens once the Switch has linked and its player is known (by
        // name from pokeldn, or from the Pokémon they put up, which the Switch always does first).
        void Changed() => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (session.SwitchHere && (session.Trainer is not null || session.Partner.Theirs.Offer is not null)) linked.TrySetResult(true);
            else if (session.Ended is { } ended)
            {
                status.Text = ended;
                linked.TrySetResult(false);
            }
            else if (session.SwitchHere) status.Text = "Linked with your Switch. Pick a Pokémon to trade on it.";
            else if (session.Status is { Stage: PokeldnStage.Failed } failed) status.Text = failed.Text;
            else if (session.Status is not null || session.Partner.State == PKForge.Domain.PokeldnOnline.PartnerState.Paired) status.Text = "Searching for a trade partner…";
        });
        session.Changed += Changed;
        Changed();
        bool result;
        try { result = await linked.Task; }
        finally
        {
            timer.Stop();
            session.Changed -= Changed;
            host.Remove(overlay);
        }
        if (!result)
        {
            var why = session.Ended;
            await session.DisposeAsync();
            if (why is not null && why != "The trade ended.") await PadMenu.ShowAsync(host, "The trade ended", why, "OK");
        }
        return result;
    }

    /// <summary>How long the wait for the Switch goes before it says what to look at.</summary>
    private static readonly TimeSpan StillWaitingAfter = TimeSpan.FromMinutes(1);

    /// <summary>A minute with no Switch: what to look at, then the step again.</summary>
    private static string StillWaiting(OnlineTradeSession session) =>
        session.Link == PokeldnLink.Lan
            ? $"Nothing yet after a minute. Is LAN mode on (Options, then L, R and the Left Stick together), and is the Switch on the same network as this PC?\n{WaitingText(session)}"
            : $"Nothing yet after a minute. Is the Switch searching with the same Link Code, near the USB Wi-Fi adapter?\n{WaitingText(session)}";

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The Switch's offer, read and checked off the main thread.</summary>
    private async Task ShowTheirsAsync(byte[]? wire)
    {
        _theirsShown = wire;
        // The console's own form, read as the game's record.
        var record = wire is null ? null : PKForge.Engine.LiveTradeWire.FromWire(Game, wire);
        if (record is null)
        {
            _theirs = null;
            _theirsLegal = null;
            Reload();
            Update();
            return;
        }
        var who = Capital(Who);
        var read = await Task.Run(() =>
        {
            try
            {
                if (_engine.TryDescribeEntity(record, who, Game.Format) is not { } info) return null;
                var holder = PKForge.Engine.LiveTradeWire.Holder(Game, record);
                bool? legal = null;
                using (var check = _engine.OpenEntitySession(record, null, Game.Format))
                    if (check is not null) legal = _legality.Analyze(check, 0, 0).Valid;
                return new { Info = info, Legal = legal, Holder = holder };
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                AppLog.Warn("pokeldn", $"The Switch's offer could not be read: {error.Message}");
                return null;
            }
        });
        if (!ReferenceEquals(_theirsShown, wire)) return;
        _theirs = read is null ? null : _bank.Put(new TradeScreen.Mon(record, read.Info));
        _theirsLegal = read?.Legal;
        if (read?.Holder is { } player) _player = player;
        // A new offer puts the cursor on Trade it (Update draws it there once Trade it can be chosen), and cries.
        if (read is not null)
        {
            _focus = Array.IndexOf(_buttons, _trade);
            Cry(_theirs);
        }
        Reload();
        Update();
        if (read is not null && _overlay is null && _offered is null)
            _say($"{Capital(Who)} offers {read.Info.Nickname}. Pick a Pokémon here and choose Trade it.");
    }

    private void Reload()
    {
        _left.InvalidateSurface();
        _right.InvalidateSurface();
        Repaint();
    }

    /// <summary>Trade it: PKForge confirms at once (the menu's choice is the confirmation), then waits for the Switch's
    /// decision (<see cref="ShowWaiting"/>).</summary>
    private void TradeIt()
    {
        if (_trading || _offered is null || _theirs is null || _session.Partner.MyAccepted) return;
        // Only what is on screen is agreed to: an offer the Switch changed a moment ago is shown first.
        if (_session.Partner.Theirs.Offer is not { } now || _theirsShown is null || !now.AsSpan().SequenceEqual(_theirsShown))
        {
            AppLog.Info("trade", "Not confirmed: the Switch's offer changed as Trade it was chosen");
            _say($"{Capital(Who)} changed their offer. Look at it, then choose Trade it again.");
            Update();
            return;
        }
        _session.Partner.Accept();
        _acceptedTheirs = now;
        _acceptedRound = _session.Partner.Round;
        AppLog.Info("trade", $"Confirmed on PKForge: {_offered.Info.Nickname} for {_theirs.Info.Nickname} (round {_acceptedRound})");
        SoundEffects.Play(SoundCue.Confirm);
        Close();
        ShowWaiting();
        Update();
    }

    /// <summary>The wait after Trade it: what the Switch's player decides, with Don't trade (A or B) until they have.</summary>
    private void ShowWaiting()
    {
        if (_waitOverlay is not null) return;
        _waitStatus = new Label
        {
            TextColor = UiTokens.Ink0, FontFamily = DsChrome.PixelFont, FontSize = 15, LineBreakMode = LineBreakMode.WordWrap,
            HorizontalTextAlignment = TextAlignment.Center, Text = $"Waiting for {Who}'s decision…",
        };
        var dontTrade = Kit.Capsule("Don't trade", UiTokens.Ink1);
        dontTrade.HorizontalOptions = LayoutOptions.Center;
        dontTrade.Clicked += (_, _) => DontTrade();
        _dontTrade = dontTrade;
        var content = new VerticalStackLayout { Spacing = 12, Children = { Kit.HeaderBar(Title), TradeScreen.MessageBox(_waitStatus), dontTrade } };
        var window = Kit.OverlayWindow(_host, content, preferredMaxWidth: 620, padding: 16);
        var (background, text) = (dontTrade.BackgroundColor, dontTrade.TextColor);
        _waitOverlay = Kit.AttachOverlay(_host, window, DontTrade, UiTokens.ScrimSolid);
        _waitPad = new PadOverlay(DontTrade, DontTrade);
        Kit.SetButtonFocus(dontTrade, true, background, text);
    }

    private void HideWaiting()
    {
        if (_waitOverlay is null) return;
        _host.Remove(_waitOverlay);
        _waitOverlay = null;
        _waitPad?.Dispose();
        _waitPad = null;
        _waitStatus = null;
        _dontTrade = null;
    }

    /// <summary>Don't trade, before the Switch has decided: the confirmation goes back and the menu returns.</summary>
    private void DontTrade()
    {
        if (_waitOverlay is null || _trading || _session.Partner.Theirs.Accepted) return;
        if (_session.Partner.MyAccepted) _session.Partner.Unaccept();
        AppLog.Info("trade", "Took back Trade it on PKForge");
        SoundEffects.Play(SoundCue.Back);
        _acceptedTheirs = null;
        HideWaiting();
        Open();
        Update();
    }

    /// <summary>The full summary of one side's Pokémon (<paramref name="mon"/>, from the trade window's own bank), over the trade.</summary>
    private async Task SummaryAsync(BankEntry? mon)
    {
        if (mon is null || _summaryOpen) return;
        _summaryOpen = true;
        try
        {
            var summaries = IPlatformApplication.Current!.Services.GetRequiredService<IMonSummaryService>();
            var where = ReferenceEquals(mon, _theirs) ? $"{Capital(Who)}'s offer" : "Your offer";
            var deck = new SummaryDeck(1, _ => true, 0, (_, legality) => SummaryLoaders.FromBank(_bank, _engine, summaries, mon, legality), where);
            await MonSummaryScreen.ShowAsync(_host, _sprites, deck);
        }
        finally { _summaryOpen = false; }
    }

    /// <summary>Takes the offer back and goes back to the PokeLDN bank to pick another; the trade stays open.</summary>
    private void ChangeOffer()
    {
        if (_trading || (_session.Partner.MyAccepted && _session.Partner.Theirs.Accepted)) return;
        if (_offered is not null) _session.Partner.Withdraw();
        _offered = null;
        _arrive = null;
        Close();
        _say("Offer taken back. Pick another Pokémon and choose Trade it.");
    }

    /// <summary>A trade completed: what came over takes the offered one's place, then the scene plays.</summary>
    private async Task TradedAsync(byte[] wire)
    {
        // The console's own form, read as the game's record; kept as it came when it can't be read.
        var record = PKForge.Engine.LiveTradeWire.FromWire(Game, wire) ?? wire;
        _trading = true;
        var sent = _offered;
        var arrive = _arrive;
        var got = _theirs;
        try
        {
            // It evolves as the game evolves a Pokémon arriving in a trade (Haunter into Gengar...), before it is kept.
            var partner = sent?.Info.Species ?? 0;
            var receiver = _receiver;
            var arrived = record;
            var evolved = await Task.Run(() => TradeFlow.EvolveArrival(_engine, arrived, Game.Format, partner, receiver));
            if (evolved is not null) record = evolved.Record;
            var said = "Traded.";
            if (arrive is not null)
            {
                try { said = await arrive(record); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    AppLog.Error("pokeldn", "What came over could not be kept", error);
                    await PadMenu.ShowAsync(_host, "It couldn't be kept", $"{Domain.ErrorText.Plain(error)} pokeldn's own copy is in its trades folder.", "OK");
                }
            }
            Close();
            HideWaiting();
            // What came over is the record itself: it stands in when the Switch's offer was not read in time.
            if (got is null && _engine.TryDescribeEntity(record, Capital(Who), Game.Format) is { } info)
                got = _bank.Put(new TradeScreen.Mon(record, info));
            if (sent is null || got is null)
                AppLog.Warn("trade", $"No trade scene: {(sent is null ? "what was sent" : "what came over")} isn't known.");
            else
                await TradeOverlay.PlayAsync(_host, new TradeOverlay.Side(sent, _bank.GetData(sent.Id)), new TradeOverlay.Side(got, _bank.GetData(got.Id)),
                    $"{got.Info.Nickname} came over from {Who}!", _sprites,
                    DateTime.UtcNow.AddSeconds(PKForge.Engine.TradeGames.ArrivalSeconds(Game)), null);
            if (evolved is not null)
            {
                await StageOverlay.WhenEnded;
                await TradeFlow.PlayEvolutionAsync(_host, evolved);
                said = $"{said} {evolved.Message}";
            }
            _refresh();
            _say($"{said} Pick another Pokémon to trade again, or back out to end the trade.");
        }
        finally
        {
            _offered = null;
            _arrive = null;
            _theirs = null;
            _theirsShown = null;
            _theirsLegal = null;
            _trading = false;
            Update();
        }
    }

    /// <summary>Who the trade is with, for the page's top bar: linked with the Switch's player, not yet, or ended.</summary>
    public string PartnerLine => _session.Ended is not null ? "The trade ended"
        : _session.SwitchHere ? $"Linked with {Who}" : "Not linked yet";

    /// <summary>Whether the Switch is linked, for the top bar's ink.</summary>
    public bool Linked => _session.Ended is null && _session.SwitchHere;

    /// <summary>
    /// The side panel while the trade runs: what the Switch offers, and below it, on the same card, your offer (or the
    /// Pokémon under the cursor, <paramref name="selected"/> of <paramref name="selectedBank"/>, before you offer one).
    /// </summary>
    public void PaintSummary(SKCanvas canvas, SKImageInfo surface, BankEntry? selected, IBankService selectedBank)
    {
        canvas.Clear(SKColors.Transparent);
        var unit = surface.Width / EditorPaint.DesignWidth;
        StoragePaint.WellPanel(canvas, new SKRect(0, 0, surface.Width, surface.Height), unit);
        canvas.Save();
        canvas.Scale(unit);
        var width = EditorPaint.DesignWidth;
        var height = surface.Height / unit;
        var face = BoxBrowserPage.PixelTypeface();
        var who = Who;

        // Two cards of one size, the Switch's offer first.
        const float header = 64, gap = 12;
        var top = 28f;
        var card = Math.Clamp((height - top - 2 * header - gap - 24) / 2, 120, 300);
        var theirs = _theirsLegal == false ? $"{Capital(who)}'s offer · not legal by PKHeX" : $"{Capital(who)}'s offer";
        EditorPaint.PaintSection(canvas, new SKRect(0, top, width, top + header), theirs, face, 1);
        _theirsCard.Paint(canvas, new SKRect(0, top + header, width, top + header + card), _theirs, _bank,
            _session.SwitchHere ? "Nothing offered yet." : "Search on the Switch first.");
        top += header + card + gap;
        var (mine, mineBank, mineTitle) = _offered is not null ? (_offered, (IBankService)_bank, "Your offer") : (selected, selectedBank, "Your Pokémon");
        EditorPaint.PaintSection(canvas, new SKRect(0, top, width, top + header), mineTitle, face, 1);
        _selectedCard.Paint(canvas, new SKRect(0, top + header, width, Math.Min(height - 12, top + header + card)), mine, mineBank,
            "Move to a Pokémon to see it here.");
        canvas.Restore();
    }

    private static Label Caption() => new()
    {
        TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextSmall, HorizontalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.TailTruncation,
    };
}
