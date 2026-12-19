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
/// screen closes for the next pick; backing out of the page ends the trade. Before that, the PokeLDN bank's side panel shows the trade (<see cref="PaintSummary"/>).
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
    private bool _asking;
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
        _leftPanel = new TradeCard(_sprites, () => MainThread.BeginInvokeOnMainThread(_left.InvalidateSurface));
        _rightPanel = new TradeCard(_sprites, () => MainThread.BeginInvokeOnMainThread(_right.InvalidateSurface));
        _theirsCard = new TradeCard(_sprites, Repaint);
        _selectedCard = new TradeCard(_sprites, Repaint);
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
            HorizontalTextAlignment = TextAlignment.Center,
        };
        _trade = MenuButton("Trade it", UiTokens.Green, primary: true, icon: "trade");
        _trade.Clicked += async (_, _) => await TradeAsync();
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
        var menu = new VerticalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center };
        foreach (var button in _buttons) menu.Add(button);
        var bottom = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(new GridLength(MenuWidth))],
            ColumnSpacing = 12,
        };
        bottom.Add(TradeScreen.MessageBox(_status), 0, 0);
        bottom.Add(menu, 1, 0);
        var title = _session.LinkCode.Length > 0 ? $"Trade · Link Code {_session.LinkCode[..4]} {_session.LinkCode[4..]}" : "Trade";
        var content = new VerticalStackLayout { Spacing = 10, Children = { Kit.HeaderBar(title), sides, bottom } };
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

    /// <summary>One line of the trade menu: as wide as the menu, its text from the left.</summary>
    private static Button MenuButton(string text, Color accent, bool primary = false, string? icon = null)
    {
        var button = Kit.Capsule(text, accent, primary, icon);
        button.HorizontalOptions = LayoutOptions.Fill;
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
        if (_buttons[_focus] == _trade) _ = TradeAsync();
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
                _waitStatus.Text = theirs.Accepted ? "Trading…" : $"Waiting for {who}'s decision…";
                _dontTrade.IsEnabled = _dontTrade.IsVisible = !theirs.Accepted;
            }
        }
        var mine = _offered?.Info.Nickname ?? "your Pokémon";
        var accepted = _session.Partner.MyAccepted;
        _status.Text = _trading ? "Trading…"
            : !_session.SwitchHere && _session.Status?.Text == PokeldnTrade.SwitchLeft ? $"{Capital(who)} left. Waiting for them to join again from Link Trade…"
            : !_session.SwitchHere ? WaitingText()
            : _offered is null && theirs.Offer is null ? $"Linked with {who}. Pick a Pokémon on the left and choose Trade it."
            : _offered is null ? $"{Capital(who)} offers {_theirs?.Info.Nickname ?? "a Pokémon"}. Pick yours on the left and choose Trade it."
            : theirs.Offer is null ? $"Waiting for {who} to choose a Pokémon…"
            : accepted && theirs.Accepted ? "Trading…"
            : accepted ? $"Waiting for {who} to confirm…"
            : theirs.Accepted ? $"{who} wants to trade. Trade your {mine} for {_theirs?.Info.Nickname ?? "it"}?"
            : $"{who} offers {_theirs?.Info.Nickname ?? "a Pokémon"}. Trade your {mine} for it?";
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

    private string WaitingText() => WaitingText(_session);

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
        var title = session.LinkCode.Length > 0 ? $"Link Trade · Link Code {session.LinkCode[..4]} {session.LinkCode[4..]}" : "Link Trade";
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

    /// <summary>Trade it: asked once more, as the games do; then the wait for the Switch's decision (<see cref="ShowWaiting"/>).</summary>
    private async Task TradeAsync()
    {
        if (_asking || _trading || _offered is null || _theirs is null || _session.Partner.MyAccepted) return;
        _asking = true;
        try
        {
            var warning = _theirsLegal == false ? "\nPKHeX finds what the Switch offers not legal." : "";
            if (!await PadMenu.ConfirmAsync(_host, "Trade?", $"Trade your {_offered.Info.Nickname} for {_theirs.Info.Nickname}?{warning}", "Trade"))
                return;
            // The Switch may have changed its offer while this was asked (the same Pokémon sent again is no change).
            if (_session.Partner.Theirs.Offer is not { } now || _theirsShown is null || !now.AsSpan().SequenceEqual(_theirsShown))
            {
                AppLog.Info("trade", "Not confirmed: the Switch changed its offer while Trade? was asked");
                _say($"{Capital(Who)} changed their offer. Look at it, then press Trade again.");
                return;
            }
            _session.Partner.Accept();
            _acceptedTheirs = now;
            _acceptedRound = _session.Partner.Round;
            AppLog.Info("trade", $"Confirmed on PKForge: {_offered.Info.Nickname} for {_theirs.Info.Nickname} (round {_acceptedRound})");
            SoundEffects.Play(SoundCue.Confirm);
            Close();
            ShowWaiting();
        }
        finally
        {
            _asking = false;
            Update();
        }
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
        var title = _session.LinkCode.Length > 0 ? $"Trade · Link Code {_session.LinkCode[..4]} {_session.LinkCode[4..]}" : "Trade";
        var content = new VerticalStackLayout { Spacing = 12, Children = { Kit.HeaderBar(title), TradeScreen.MessageBox(_waitStatus), dontTrade } };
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

    /// <summary>
    /// The PokeLDN bank's side panel while the trade runs: the link and its code, what is happening, what the Switch
    /// offers and the Pokémon under the cursor (<paramref name="selected"/>, of <paramref name="selectedBank"/>).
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
        const float text = 30;
        var who = Who;

        EditorPaint.PaintSection(canvas, new SKRect(0, 28, width, 92), "Link Trade", face, 1);
        var y = 92 + SummaryInk.Leading(text);
        var link = _session.Ended is not null ? "The trade ended"
            : _session.SwitchHere ? $"Linked with {who}" : "Not linked yet";
        SummaryInk.Draw(canvas, link, 32, SummaryInk.Center(y, text), text, _session.SwitchHere ? EditorPaint.Value : EditorPaint.ExpInk);
        var code = _session.LinkCode.Length > 0 ? $"Code {_session.LinkCode[..4]} {_session.LinkCode[4..]}" : "No Link Code";
        SummaryInk.Draw(canvas, code, width - 32, SummaryInk.Center(y, text), text, EditorPaint.ExpInk, align: SKTextAlign.Right);
        y += SummaryInk.Leading(text) * 0.6f;
        foreach (var line in SummaryInk.Wrap(_status.Text ?? "", text, width - 64).Take(4))
        {
            y += SummaryInk.Leading(text);
            SummaryInk.Draw(canvas, line, 32, SummaryInk.Center(y, text), text, EditorPaint.ExpInk);
        }

        // The two cards share what is left, the Switch's offer first.
        var top = y + 40;
        var card = Math.Clamp((height - top - 2 * 64 - 24) / 2, 120, 260);
        var theirs = _theirsLegal == false ? $"{Capital(who)}'s offer · not legal by PKHeX" : $"{Capital(who)}'s offer";
        EditorPaint.PaintSection(canvas, new SKRect(0, top, width, top + 64), theirs, face, 1);
        _theirsCard.Paint(canvas, new SKRect(0, top + 64, width, top + 64 + card), _theirs, _bank,
            _session.SwitchHere ? "Nothing offered yet." : "Search on the Switch first.");
        top += 64 + card + 12;
        if (top + 64 + 120 <= height)
        {
            EditorPaint.PaintSection(canvas, new SKRect(0, top, width, top + 64), "Selected", face, 1);
            _selectedCard.Paint(canvas, new SKRect(0, top + 64, width, Math.Min(height - 12, top + 64 + card)), selected, selectedBank,
                "Move to a Pokémon to see it here.");
        }
        canvas.Restore();
    }

    private static Label Caption() => new()
    {
        TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextSmall, HorizontalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.TailTruncation,
    };
}
