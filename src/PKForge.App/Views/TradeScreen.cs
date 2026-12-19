using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.Chrome;
using PKForge.Domain;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace PKForge.App.Views;

/// <summary>
/// The screen while a trade runs: the Pokémon PKForge is offering on the left and the one the Switch put
/// up on the right, each on a card with its sprite, nickname, level and original trainer (<see cref="TradeCard"/>). Under them, what to do on
/// the Switch now, the queue (ticked as trades finish) and Cancel, which says Finish once a trade is done.
/// The right side fills in the moment pokeldn saves what the Switch shows, before anyone confirms; it
/// changes if the Switch picks another. Between them the link: whether the Switch is linked and trading. When a
/// trade completes the trade scene plays (<see cref="TradeOverlay"/>), timed with the Switch's and held on what came
/// over until a press or the session's end; the queue pairs what went with what came, and the next pair loads. Once
/// the session is over the screen shows the last trade as it stands, what came over on your side and what went on
/// theirs, with only Finish under it (<see cref="FinishedAsync"/>).
/// </summary>
internal sealed class TradeScreen
{
    /// <summary>One Pokémon on the screen: its record (in the game's own format) and its Bank facts.</summary>
    public sealed record Mon(byte[] Data, BankEntryInfo Info);

    private readonly Grid _host;
    private readonly Grid _overlay;
    private readonly PadOverlay _pad;
    private readonly ISpriteService _sprites;
    private readonly IReadOnlyList<string> _steps;
    private readonly PokeldnRole _role;
    private readonly PKForge.Engine.TradeGame _game;
    private readonly ScreenBank _bank = new();
    private readonly BankEntry[] _offers;
    private BankEntry? _shown;
    private bool? _shownLegal;
    private string? _trainer;
    private int _traded;
    private readonly List<BankEntry?> _received = [];
    // The last trade as it stands, once nothing is left to offer: what came over is yours, what went is theirs.
    private BankEntry? _nowYours;
    private BankEntry? _nowTheirs;
    private readonly TaskCompletionSource _sessionEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly View _messageBox;

    private readonly SKCanvasView _left = new() { InputTransparent = true, HeightRequest = CardHeight };
    private readonly SKCanvasView _right = new() { InputTransparent = true, HeightRequest = CardHeight };
    private readonly SKCanvasView _queue = new() { InputTransparent = true, HeightRequest = 52 };
    private readonly TradeCard _leftPanel;
    private readonly TradeCard _rightPanel;

    /// <summary>A trade card's height: a sprite and three lines.</summary>
    internal const double CardHeight = 170;
    private readonly Label _leftCaption = Caption();
    private readonly Label _rightCaption = Caption();
    private readonly Image _link = PksmIcons.Icon("trade", 40, PksmIcons.Dark);
    private readonly Label _linkCaption = new()
    {
        TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextSmall, HorizontalTextAlignment = TextAlignment.Center, Text = "Not linked",
    };
    private readonly Label _status;
    private readonly Label _hint;
    private readonly Button _stop;

    public CancellationTokenSource Cancellation { get; } = new();

    private TradeScreen(Grid host, string title, PokeldnRole role, IReadOnlyList<string> steps, IReadOnlyList<Mon> offers, PKForge.Engine.TradeGame game,
        ISpriteService sprites)
    {
        _host = host;
        _role = role;
        _game = game;
        _sprites = sprites;
        _steps = steps;
        _offers = [.. offers.Select(o => _bank.Put(o))];
        // Your offer faces right, toward the other's, as the games' trade screens have them.
        _leftPanel = new TradeCard(sprites, () => MainThread.BeginInvokeOnMainThread(_left.InvalidateSurface)) { FacesRight = true };
        _rightPanel = new TradeCard(sprites, () => MainThread.BeginInvokeOnMainThread(_right.InvalidateSurface));
        _left.PaintSurface += PaintGuard.Wrap("TradeScreen.Left", (_, e) => _leftPanel.Paint(e.Surface.Canvas, e.Info, Offer ?? _nowYours, _bank, "Nothing left to offer."));
        _right.PaintSurface += PaintGuard.Wrap("TradeScreen.Right", (_, e) => _rightPanel.Paint(e.Surface.Canvas, e.Info, _shown ?? _nowTheirs, _bank,
            _traded > 0 && _traded >= _offers.Length ? "All traded." : "Waiting for your Switch to choose…"));
        _queue.PaintSurface += PaintGuard.Wrap("TradeScreen.Queue", PaintQueue);

        _status = new Label
        {
            TextColor = UiTokens.Ink0, FontFamily = DsChrome.PixelFont, FontSize = 15,
            HorizontalTextAlignment = TextAlignment.Center, Text = "Starting pokeldn…",
        };
        _hint = new Label
        {
            TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextBody, LineBreakMode = LineBreakMode.WordWrap,
            HorizontalTextAlignment = TextAlignment.Center, Text = _steps[0],
        };
        _stop = Kit.Capsule("Cancel", UiTokens.Ink1);
        _stop.HorizontalOptions = LayoutOptions.Center;
        _stop.Clicked += (_, _) => Cancellation.Cancel();

        var sides = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(new GridLength(76)), new ColumnDefinition(GridLength.Star)],
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
            ColumnSpacing = 8,
            RowSpacing = 4,
        };
        var linkColumn = new VerticalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center, Children = { _link, _linkCaption } };
        sides.Add(_left, 0, 0);
        sides.Add(linkColumn, 1, 0);
        sides.Add(_right, 2, 0);
        sides.Add(_leftCaption, 0, 1);
        sides.Add(_rightCaption, 2, 1);

        _messageBox = MessageBox(_status, _hint);
        var content = new VerticalStackLayout
        {
            Spacing = 10,
            Children = { Kit.HeaderBar(title), sides, _messageBox, _queue, _stop },
        };
        var window = Kit.OverlayWindow(host, content, preferredMaxWidth: 980, padding: 16, scroll: true);
        window.WidthRequest = window.MaximumWidthRequest;
        _overlay = Kit.AttachOverlay(host, window, () => Cancellation.Cancel());
        _pad = new PadOverlay(() => Cancellation.Cancel(), () => Cancellation.Cancel());
        Load();
    }

    /// <summary>Opens the screen over <paramref name="host"/> with the queued <paramref name="offers"/>, in order, and the
    /// four <paramref name="steps"/> on the Switch (<see cref="PokeldnGames.Steps"/>) for <paramref name="game"/>.</summary>
    public static TradeScreen Show(Grid host, string title, PokeldnRole role, IReadOnlyList<string> steps, IReadOnlyList<Mon> offers, PKForge.Engine.TradeGame game)
    {
        var services = IPlatformApplication.Current!.Services;
        return new TradeScreen(host, title, role, steps, offers, game, services.GetRequiredService<ISpriteService>());
    }

    private BankEntry? Offer => _traded < _offers.Length ? _offers[_traded] : null;

    /// <summary>What pokeldn just said, with the trades finished so far. Any thread.</summary>
    public void Update(PokeldnStatus status, int traded) => MainThread.BeginInvokeOnMainThread(() => _ = UpdateAsync(status, traded));

    /// <summary>As <see cref="Update"/>, done when the screen has caught up (the trade scene included).</summary>
    public Task UpdateNowAsync(PokeldnStatus status, int traded) => MainThread.InvokeOnMainThreadAsync(() => UpdateAsync(status, traded));

    private async Task UpdateAsync(PokeldnStatus status, int traded)
    {
        _status.Text = status.Text;
        if (status.Trainer is { } trainer) _trainer = trainer;
        _hint.Text = status.Stage switch
        {
            PokeldnStage.Waiting => _role == PokeldnRole.Host ? _steps[2] : _steps[1],
            PokeldnStage.Connected or PokeldnStage.Shown => _steps[3],
            PokeldnStage.Failed => "Stop, check the Switch is searching from Link Trade, then try again.",
            PokeldnStage.Dropped => "If the Switch says the trade is complete, PKForge asks next and keeps it.",
            _ => "",
        };
        Link(status.Stage);
        if (status.Stage == PokeldnStage.Shown && status.Path is { } path) await ShowAsync(path);
        if (traded > _traded) await TradedAsync(traded, status.Stage == PokeldnStage.Traded ? status.Path : null);
        Captions();
    }

    /// <summary>The Pokémon the Switch put up, read from pokeldn's file (its extension is its format), and whether PKHeX deems it legal.</summary>
    private async Task ShowAsync(string path)
    {
        var read = await ReadAsync(path);
        if (read is null) return;
        _shown = _bank.Put(read.Value.Mon);
        _shownLegal = read.Value.Legal;
        Load();
    }

    /// <summary>A Pokémon record pokeldn wrote, read off the main thread with its legality; null when unreadable.</summary>
    private async Task<(Mon Mon, bool? Legal)?> ReadAsync(string path)
    {
        var read = await Task.Run(() =>
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
                var services = IPlatformApplication.Current!.Services;
                var engine = services.GetRequiredService<ISaveEngine>();
                if (engine.TryDescribeEntity(bytes, _trainer is null ? "Your Switch" : $"{_trainer}'s Switch", format) is not { } info) return null;
                bool? legal = null;
                using (var session = engine.OpenEntitySession(bytes, null, format))
                    if (session is not null) legal = services.GetRequiredService<ILegalityService>().Analyze(session, 0, 0).Valid;
                return new { Mon = new Mon(bytes, info), Legal = legal };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                AppLog.Warn("pokeldn", $"The Pokémon the Switch showed could not be read: {error.Message}");
                return null;
            }
        });
        return read is null ? null : (read.Mon, read.Legal);
    }

    /// <summary>The link between the two sides: dark until the Switch links, then lit, white while trading.</summary>
    private void Link(PokeldnStage stage)
    {
        var (tint, text) = stage switch
        {
            PokeldnStage.Waiting => (PksmIcons.Dark, "Not linked"),
            PokeldnStage.Connected or PokeldnStage.Shown => (PksmIcons.Cyan, "Linked"),
            PokeldnStage.Trading => (PksmIcons.White, "Trading…"),
            PokeldnStage.Traded => (PksmIcons.Cyan, "Traded"),
            _ => (PksmIcons.Dark, "Link lost"),
        };
        if (_linkCaption.Text == text) return;
        _link.Source = PksmIcons.Source("trade", tint);
        _linkCaption.Text = text;
    }

    /// <summary>A trade finished: the next offer and an empty right side load at once (pokeldn may already be on the
    /// next), what came over joins the queue beside what went, and the trade scene plays. <paramref name="received"/> is
    /// pokeldn's file of what came over: it stands in when what the Switch showed was not read in time.</summary>
    private async Task TradedAsync(int traded, string? received)
    {
        // The Switch's trade animation starts now: the scene's ball opens as the Switch shows what came over, a moment
        // early rather than late (pokeldn's times were marked up to 2 s late).
        var opensAt = DateTime.UtcNow.AddSeconds(PKForge.Engine.TradeGames.ArrivalSeconds(_game) - 1.0);
        var sent = Offer;
        var got = _shown;
        var lastTraded = _traded;
        _traded = traded;
        if (got is null && received is not null && await ReadAsync(received) is { } came) got = _bank.Put(came.Mon);
        _traded = lastTraded;
        while (_received.Count < traded) _received.Add(_received.Count == _traded ? got : null);
        _traded = traded;
        _shown = null;
        _shownLegal = null;
        if (Offer is null && sent is not null && got is not null)
        {
            _nowYours = got;
            _nowTheirs = sent;
        }
        _stop.Text = "Finish";
        Load();
        if (sent is null || got is null)
        {
            AppLog.Warn("trade", $"No trade scene: {(sent is null ? "what was sent" : "what came over")} isn't known.");
            return;
        }
        var line = $"{got.Info.Nickname} came over from {_trainer ?? "your Switch"}!";
        await TradeOverlay.PlayAsync(_host, new TradeOverlay.Side(sent, _bank.GetData(sent.Id)), new TradeOverlay.Side(got, _bank.GetData(got.Id)),
            line, _sprites, opensAt, _sessionEnded.Task);
    }

    /// <summary>The trade session is over (pokeldn ended): a held trade scene ends.</summary>
    public void SessionEnded() => _sessionEnded.TrySetResult();

    /// <summary>
    /// The finished screen, as the games end a trade: the last trade as it stands (what came over on your side, what went
    /// on theirs), the link lit between, and only Finish under them; done when it is pressed (or B, or a tap outside).
    /// </summary>
    public async Task FinishedAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            _messageBox.IsVisible = false;
            _queue.IsVisible = _offers.Length > 1;
            _leftCaption.IsVisible = false;
            _rightCaption.IsVisible = false;
            _linkCaption.IsVisible = false;
            _link.Source = PksmIcons.Source("trade", PksmIcons.Cyan);
            _stop.Text = "Finish";
            Load();
        });
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (Cancellation.Token.Register(() => finished.TrySetResult())) await finished.Task;
    }

    private void Load()
    {
        _left.InvalidateSurface();
        _right.InvalidateSurface();
        _queue.InvalidateSurface();
        Captions();
    }

    private void Captions()
    {
        _leftCaption.Text = Offer is null
            ? _nowYours is null ? $"All {_offers.Length} traded" : ""
            : _offers.Length > 1 ? $"Your offer · {_traded + 1} of {_offers.Length} · legal in {_game.Name}" : $"Your offer · legal in {_game.Name}";
        var whose = _trainer is null ? "Your Switch's offer" : $"{_trainer}'s offer";
        _rightCaption.Text = _shown is null ? _nowTheirs is null ? whose : "" : _shownLegal switch
        {
            true => $"{whose} · legal",
            false => $"{whose} · not legal by PKHeX",
            null => whose,
        };
        _rightCaption.TextColor = _shownLegal == false ? UiTokens.Bad : UiTokens.InkSoft;
    }

    /// <summary>The queue: each offer's sprite, the one on offer lit, the traded ones faded and ticked with what came
    /// over for them beside it.</summary>
    private void PaintQueue(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        if (_offers.Length < 2 && _traded == 0) return;
        var size = (float)e.Info.Height;
        var gap = size * 0.25f;
        // A traded offer takes a second cell, for what came over.
        var cells = _offers.Length + _received.Count(r => r is not null);
        var x = (e.Info.Width - (cells * size + (_offers.Length - 1) * gap)) / 2;
        using var lit = new SKPaint { Color = UiTokens.Green.ToSKColor().WithAlpha(90), IsAntialias = true };
        using var tick = new SKPaint { Color = UiTokens.Green.ToSKColor(), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = size * 0.09f, StrokeCap = SKStrokeCap.Round };
        using var faded = new SKPaint { Color = SKColors.White.WithAlpha(110) };
        for (var i = 0; i < _offers.Length; i++, x += size + gap)
        {
            var cell = SKRect.Create(x, 0, size, size);
            if (i == _traded) canvas.DrawRoundRect(cell, size * 0.2f, size * 0.2f, lit);
            var look = _offers[i].Info.Look;
            if (_sprites.GetSprite(look) is { } sprite)
                canvas.DrawImage(SpriteImages.Of(sprite), cell, BoxGridRenderer.SpriteSampling, i < _traded ? faded : null);
            else _sprites.Warm(look, _queue.InvalidateSurface);
            if (i < _traded)
            {
                using var path = new SKPath();
                path.MoveTo(cell.Left + size * 0.62f, cell.Top + size * 0.78f);
                path.LineTo(cell.Left + size * 0.74f, cell.Top + size * 0.9f);
                path.LineTo(cell.Left + size * 0.95f, cell.Top + size * 0.62f);
                canvas.DrawPath(path, tick);
            }
            if (i < _received.Count && _received[i] is { } came)
            {
                x += size;
                var beside = SKRect.Create(x, 0, size, size);
                if (_sprites.GetSprite(came.Info.Look) is { } got)
                    canvas.DrawImage(SpriteImages.Of(got), beside, BoxGridRenderer.SpriteSampling);
                else _sprites.Warm(came.Info.Look, _queue.InvalidateSurface);
            }
        }
    }

    /// <summary>What is happening and what to do, in one box under the two sides, as the games' text box: it wraps,
    /// so a long line is never cut off.</summary>
    internal static View MessageBox(params Label[] lines)
    {
        foreach (var line in lines)
        {
            line.LineBreakMode = LineBreakMode.WordWrap;
            line.MaxLines = 3;
            line.HorizontalOptions = LayoutOptions.Fill;
        }
        var stack = new VerticalStackLayout { Spacing = 4 };
        foreach (var line in lines) stack.Children.Add(line);
        return new Border
        {
            Background = UiTokens.Well,
            Stroke = UiTokens.InkSoft,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(14, 10),
            HorizontalOptions = LayoutOptions.Fill,
            Content = stack,
        };
    }

    private static Label Caption() => new()
    {
        TextColor = UiTokens.InkSoft, FontSize = UiTokens.TextSmall, HorizontalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.TailTruncation,
    };

    public void Close() => MainThread.BeginInvokeOnMainThread(() =>
    {
        _host.Remove(_overlay);
        _pad.Dispose();
    });

    /// <summary>The screen's own few Pokémon, read only, for the summary panels to decode.</summary>
    internal sealed class ScreenBank : IBankService
    {
        private readonly Dictionary<Guid, byte[]> _data = [];
        private readonly List<BankEntry> _entries = [];

        public BankEntry Put(Mon mon)
        {
            var entry = new BankEntry(Guid.NewGuid(), 0, _entries.Count, mon.Info, DateTimeOffset.UtcNow);
            _data[entry.Id] = mon.Data;
            _entries.Add(entry);
            return entry;
        }

        public event Action? Changed { add { } remove { } }

        public IReadOnlyList<BankEntry> GetAll() => _entries;
        public int Count => _entries.Count;
        public int BoxCount => 1;
        public byte[] GetData(Guid id) => _data.TryGetValue(id, out var data) ? data.ToArray() : throw new KeyNotFoundException("Not on the trade screen.");
        public IReadOnlySet<int> LockedBoxes { get; } = new HashSet<int>();
        public IReadOnlyList<BankBoxGroup> BoxGroups => [];
        public int MigrationVersion => int.MaxValue;
        public int UpdateInfo(IReadOnlyList<(Guid Id, BankEntryInfo Info)> updates) => 0;
        public int CompleteMigration(int version, IReadOnlyList<(Guid Id, BankEntryInfo Expected, BankEntryInfo Info)> updates) => 0;

        private static InvalidOperationException ReadOnly() => new("The trade screen's Pokémon are read only.");

        public BankEntry Add(byte[] data, BankEntryInfo info) => throw ReadOnly();
        public IReadOnlyList<BankEntry> AddMany(IReadOnlyList<BankDeposit> deposits) => throw ReadOnly();
        public void Move(Guid id, int box, int slot) => throw ReadOnly();
        public void Remove(Guid id) => throw ReadOnly();
        public int RemoveMany(IReadOnlyList<Guid> ids) => throw ReadOnly();
        public void Replace(Guid id, byte[] data, BankEntryInfo info) => throw ReadOnly();
        public void AddBox() => throw ReadOnly();
        public void RemapBoxes(BankBoxRemap remap) => throw ReadOnly();
        public int Place(IReadOnlyList<(Guid Id, int Box, int Slot)> placements) => throw ReadOnly();
        public void SetBoxLocked(int box, bool locked) => throw ReadOnly();
        public void SetBoxGroups(IReadOnlyList<BankBoxGroup> groups) => throw ReadOnly();
    }
}
