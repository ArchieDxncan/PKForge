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
/// your offer on the left and the Switch's on the right, in the Bank's summary panels; what is happening in a line;
/// Trade (asked once more, as the games do), Change offer and End trade. The trade goes ahead once both sides have
/// pressed Trade; then the trade scene plays, what came over joins the PokeLDN bank, what went leaves it, and the
/// screen closes for the next pick.
/// </summary>
internal sealed class OnlineTradePanel
{
    private readonly Grid _host;
    private readonly OnlineTradeSession _session;
    private readonly PokeldnBankView _bankView;
    private readonly Action<string> _say;
    private readonly Action _refresh;
    private readonly ISpriteService _sprites;
    private readonly ISaveEngine _engine;
    private readonly ILegalityService _legality;
    private readonly TradeScreen.ScreenBank _bank = new();
    private readonly BankMonPanel _leftPanel;
    private readonly BankMonPanel _rightPanel;
    private readonly SKCanvasView _left = new() { InputTransparent = true, HeightRequest = 300 };
    private readonly SKCanvasView _right = new() { InputTransparent = true, HeightRequest = 300 };
    private readonly Label _leftCaption = Caption();
    private readonly Label _rightCaption = Caption();
    private readonly Label _status;
    private readonly Button _trade;
    private readonly Button _change;
    private readonly Button _end;

    private Grid? _overlay;
    private PadOverlay? _pad;
    private BankEntry? _offered;
    private BankEntry? _offeredFrom;
    private byte[]? _theirsShown;
    private BankEntry? _theirs;
    private bool? _theirsLegal;
    private bool _asking;
    private bool _trading;

    public OnlineTradePanel(Grid host, OnlineTradeSession session, PokeldnBankView bankView, Action<string> say, Action refresh)
    {
        _host = host;
        _session = session;
        _bankView = bankView;
        _say = say;
        _refresh = refresh;
        var services = IPlatformApplication.Current!.Services;
        _sprites = services.GetRequiredService<ISpriteService>();
        _engine = services.GetRequiredService<ISaveEngine>();
        _legality = services.GetRequiredService<ILegalityService>();
        var data = services.GetRequiredService<IGameDataService>();
        _leftPanel = new BankMonPanel(_bank, _sprites, data, _left.InvalidateSurface);
        _rightPanel = new BankMonPanel(_bank, _sprites, data, _right.InvalidateSurface);
        _left.PaintSurface += PaintGuard.Wrap("OnlineTrade.Left", (_, e) => Paint(e, _leftPanel, _offered, "Nothing offered."));
        _right.PaintSurface += PaintGuard.Wrap("OnlineTrade.Right", (_, e) => Paint(e, _rightPanel, _theirs, "Waiting for the Switch to choose…"));
        _status = new Label
        {
            TextColor = UiTokens.Ink0, FontFamily = DsChrome.PixelFont, FontSize = 15, LineBreakMode = LineBreakMode.WordWrap,
            HorizontalTextAlignment = TextAlignment.Center,
        };
        _trade = Kit.Capsule("Trade", UiTokens.Green, primary: true, icon: "trade");
        _trade.Clicked += async (_, _) => await TradeAsync();
        _change = Kit.Capsule("Change offer", UiTokens.Ink1);
        _change.Clicked += (_, _) => ChangeOffer();
        _end = Kit.Capsule("End trade", UiTokens.Ink1);
        _end.Clicked += async (_, _) => await EndAsync();
        session.Changed += () => MainThread.BeginInvokeOnMainThread(Update);
        session.Traded += record => MainThread.BeginInvokeOnMainThread(() => _ = TradedAsync(record));
    }

    /// <summary>Offers <paramref name="entry"/> (a PokeLDN bank Pokémon) as the legal Sword/Shield record
    /// <paramref name="pk8"/>, and opens the trade.</summary>
    public void Offer(BankEntry entry, byte[] pk8)
    {
        var info = _engine.TryDescribeEntity(pk8, entry.Info.SourceName, "PK8") ?? entry.Info;
        _offered = _bank.Put(new TradeScreen.Mon(pk8, info));
        _offeredFrom = entry;
        _session.Partner.Offer(pk8);
        Open();
        Update();
    }

    private void Open()
    {
        if (_overlay is not null) return;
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
        var buttons = new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.Center, Children = { _trade, _change, _end } };
        var title = _session.LinkCode.Length > 0 ? $"Trade · Link Code {_session.LinkCode[..4]} {_session.LinkCode[4..]}" : "Trade";
        var content = new VerticalStackLayout { Spacing = 10, Children = { Kit.HeaderBar(title), sides, TradeScreen.MessageBox(_status), buttons } };
        var window = Kit.OverlayWindow(_host, content, preferredMaxWidth: 980, padding: 16, scroll: true);
        window.WidthRequest = window.MaximumWidthRequest;
        _overlay = Kit.AttachOverlay(_host, window, ChangeOffer);
        _pad = new PadOverlay(ChangeOffer, () => _ = TradeAsync());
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
            Close();
            _say(ended);
            return;
        }
        var theirs = _session.Partner.Theirs;
        if (!ReferenceEquals(theirs.Offer, _theirsShown)) _ = ShowTheirsAsync(theirs.Offer);
        // pokeldn's check refused what PKForge sent: it is no longer on offer there.
        if (theirs.Refused.Length > 0 && _offered is not null && _session.Partner.MyOffer is null)
        {
            _offered = null;
            _offeredFrom = null;
            Close();
            _ = PadMenu.ShowAsync(_host, "pokeldn refused it", theirs.Refused, "OK");
            return;
        }
        // pokeldn hosts under PKForge's name: the Switch's own trainer comes from pokeldn's log.
        var who = _session.Trainer ?? "your Switch";
        var mine = _offered?.Info.Nickname ?? "your Pokémon";
        var accepted = _session.Partner.MyAccepted;
        _status.Text = _trading ? "Trading…"
            : !_session.SwitchHere ? WaitingText()
            : theirs.Offer is null ? $"Waiting for {who} to choose a Pokémon…"
            : accepted && theirs.Accepted ? "Trading…"
            : accepted ? $"Waiting for {who} to confirm…"
            : theirs.Accepted ? $"{who} wants to trade. Trade your {mine} for {_theirs?.Info.Nickname ?? "it"}?"
            : $"{who} offers {_theirs?.Info.Nickname ?? "a Pokémon"}. Trade your {mine} for it?";
        _trade.Text = accepted ? "Don't trade" : "Trade";
        _trade.IsEnabled = !_trading && theirs.Offer is not null && _offered is not null && !(accepted && theirs.Accepted);
        _change.IsEnabled = !_trading && !(accepted && theirs.Accepted);
        _leftCaption.Text = _offeredFrom is null ? "Your offer" : "Your offer · from the PokeLDN bank";
        _rightCaption.Text = _theirs is null ? $"{Capital(who)}'s offer" : _theirsLegal switch
        {
            false => $"{Capital(who)}'s offer · not legal by PKHeX",
            _ => $"{Capital(who)}'s offer",
        };
        _rightCaption.TextColor = _theirsLegal == false ? UiTokens.Bad : UiTokens.InkSoft;
    }

    private string WaitingText() => _session.LinkCode.Length > 0
        ? $"On the Switch: Y-Comm › Link Trade › Set Link Code {_session.LinkCode[..4]} {_session.LinkCode[4..]}, then search."
        : "On the Switch: Y-Comm › Link Trade, then search with no Link Code.";

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The Switch's offer, read and checked off the main thread.</summary>
    private async Task ShowTheirsAsync(byte[]? record)
    {
        _theirsShown = record;
        if (record is null)
        {
            _theirs = null;
            _theirsLegal = null;
            Reload();
            Update();
            return;
        }
        var who = _session.Trainer is { } trainer ? $"{trainer}'s Switch" : "Your Switch";
        var read = await Task.Run(() =>
        {
            try
            {
                if (_engine.TryDescribeEntity(record, who, "PK8") is not { } info) return null;
                bool? legal = null;
                using (var check = _engine.OpenEntitySession(record, null, "PK8"))
                    if (check is not null) legal = _legality.Analyze(check, 0, 0).Valid;
                return new { Info = info, Legal = legal };
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                AppLog.Warn("pokeldn", $"The Switch's offer could not be read: {error.Message}");
                return null;
            }
        });
        if (!ReferenceEquals(_theirsShown, record)) return;
        _theirs = read is null ? null : _bank.Put(new TradeScreen.Mon(record, read.Info));
        _theirsLegal = read?.Legal;
        Reload();
        Update();
        if (read is not null && _overlay is null && _offered is null)
            _say($"{_session.Trainer ?? "Your Switch"} offers {read.Info.Nickname}. Pick a Pokémon here and choose Offer for trade.");
    }

    private void Reload()
    {
        _leftPanel.Request(_offered, _left.InvalidateSurface);
        _rightPanel.Request(_theirs, _right.InvalidateSurface);
        _left.InvalidateSurface();
        _right.InvalidateSurface();
    }

    /// <summary>Trade: asked once more, as the games do; pressed again before the Switch confirms, it takes the confirmation back.</summary>
    private async Task TradeAsync()
    {
        if (_asking || _trading || _offered is null) return;
        if (_session.Partner.MyAccepted)
        {
            if (!_session.Partner.Theirs.Accepted) _session.Partner.Unaccept();
            Update();
            return;
        }
        if (_theirs is null) return;
        _asking = true;
        try
        {
            var warning = _theirsLegal == false ? "\nPKHeX finds what the Switch offers not legal." : "";
            if (!await PadMenu.ConfirmAsync(_host, "Trade?", $"Trade your {_offered.Info.Nickname} for {_theirs.Info.Nickname}?{warning}", "Trade"))
                return;
            // The Switch may have changed its offer while this was asked.
            if (!ReferenceEquals(_session.Partner.Theirs.Offer, _theirsShown)) return;
            _session.Partner.Accept();
            SoundEffects.Play(SoundCue.Confirm);
        }
        finally
        {
            _asking = false;
            Update();
        }
    }

    /// <summary>Takes the offer back and goes back to the PokeLDN bank to pick another; the trade stays open.</summary>
    private void ChangeOffer()
    {
        if (_trading || (_session.Partner.MyAccepted && _session.Partner.Theirs.Accepted)) return;
        if (_offered is not null) _session.Partner.Withdraw();
        _offered = null;
        _offeredFrom = null;
        Close();
        _say("Offer taken back. Pick another Pokémon and choose Offer for trade.");
    }

    private async Task EndAsync()
    {
        if (_trading) return;
        if (!await PadMenu.ConfirmAsync(_host, "End the trade?", "pokeldn stops and the Switch is told the trade is over.", "End trade")) return;
        Close();
        await _session.StopAsync();
        _say("The trade ended.");
    }

    /// <summary>A trade completed: the scene plays, what came over is kept, what went leaves the bank.</summary>
    private async Task TradedAsync(byte[] record)
    {
        _trading = true;
        var sent = _offered;
        var sentFrom = _offeredFrom;
        var got = _theirs;
        try
        {
            string? kept = null;
            try { kept = _bankView.Keep(record, ".pk8"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("pokeldn", "What came over could not be kept", error);
                await PadMenu.ShowAsync(_host, "It couldn't be kept", $"{Domain.ErrorText.Plain(error)} pokeldn's own copy is in its trades folder.", "OK");
            }
            Close();
            if (sent is not null && got is not null)
                await TradeOverlay.PlayAsync(_host, new TradeOverlay.Side(sent, _bank.GetData(sent.Id)), new TradeOverlay.Side(got, _bank.GetData(got.Id)),
                    $"{got.Info.Nickname} came over from {_session.Trainer ?? "your Switch"}!", _sprites);
            if (sentFrom is not null) await _bankView.TakeOutAsync(sentFrom.Id);
            else await _bankView.ReloadAsync();
            _refresh();
            _say(kept is null ? "Traded." : $"{got?.Info.Nickname ?? "It"} is in the PokeLDN bank. Pick another Pokémon to trade again, or end the trade.");
        }
        finally
        {
            _offered = null;
            _offeredFrom = null;
            _theirs = null;
            _theirsShown = null;
            _theirsLegal = null;
            _trading = false;
        }
    }

    private static void Paint(SKPaintSurfaceEventArgs e, BankMonPanel panel, BankEntry? entry, string empty)
    {
        if (entry is not null)
        {
            panel.Paint(e.Surface.Canvas, e.Info, entry, "", 0);
            return;
        }
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var unit = e.Info.Width / EditorPaint.DesignWidth;
        StoragePaint.WellPanel(canvas, new SKRect(0, 0, e.Info.Width, e.Info.Height), unit);
        canvas.Save();
        canvas.Scale(unit);
        SummaryInk.Draw(canvas, empty, EditorPaint.DesignWidth / 2, SummaryInk.Center(e.Info.Height / unit / 2, 30), 30,
            EditorPaint.ExpInk, align: SKTextAlign.Center);
        canvas.Restore();
    }

    private static Label Caption() => new()
    {
        TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextSmall, HorizontalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.TailTruncation,
    };
}
