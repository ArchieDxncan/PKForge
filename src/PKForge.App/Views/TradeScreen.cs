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
/// up on the right, each in the Bank's summary panel (<see cref="BankMonPanel"/>). Under them, what to do on
/// the Switch now, the queue (ticked as trades finish) and Cancel, which says Finish once a trade is done.
/// The right side fills in the moment pokeldn saves what the Switch shows, before anyone confirms; it
/// changes if the Switch picks another. When a trade completes the two swap places and the next pair loads.
/// </summary>
internal sealed class TradeScreen
{
    /// <summary>One Pokémon on the screen: its record (a Sword/Shield .pk8) and its Bank facts.</summary>
    public sealed record Mon(byte[] Data, BankEntryInfo Info);

    private readonly Grid _host;
    private readonly Grid _overlay;
    private readonly PadOverlay _pad;
    private readonly ISpriteService _sprites;
    private readonly IReadOnlyList<string> _steps;
    private readonly PokeldnRole _role;
    private readonly ScreenBank _bank = new();
    private readonly BankEntry[] _offers;
    private BankEntry? _shown;
    private bool? _shownLegal;
    private string? _trainer;
    private int _traded;
    private bool _swapping;

    private readonly SKCanvasView _left = new() { InputTransparent = true, HeightRequest = 340 };
    private readonly SKCanvasView _right = new() { InputTransparent = true, HeightRequest = 340 };
    private readonly SKCanvasView _queue = new() { InputTransparent = true, HeightRequest = 52 };
    private readonly BankMonPanel _leftPanel;
    private readonly BankMonPanel _rightPanel;
    private readonly Label _leftCaption = Caption();
    private readonly Label _rightCaption = Caption();
    private readonly Label _status;
    private readonly Label _hint;
    private readonly Button _stop;

    public CancellationTokenSource Cancellation { get; } = new();

    private TradeScreen(Grid host, string title, PokeldnRole role, PokeldnLink link, IReadOnlyList<Mon> offers, ISpriteService sprites, IGameDataService data)
    {
        _host = host;
        _role = role;
        _sprites = sprites;
        _steps = PokeldnTrade.Steps(role, link);
        _offers = [.. offers.Select(o => _bank.Put(o))];
        _leftPanel = new BankMonPanel(_bank, sprites, data, _left.InvalidateSurface);
        _rightPanel = new BankMonPanel(_bank, sprites, data, _right.InvalidateSurface);
        _left.PaintSurface += PaintGuard.Wrap("TradeScreen.Left", (_, e) => PaintSide(e, _leftPanel, Offer, "Nothing left to offer."));
        _right.PaintSurface += PaintGuard.Wrap("TradeScreen.Right", (_, e) => PaintSide(e, _rightPanel, _shown,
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
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)],
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
            ColumnSpacing = 12,
            RowSpacing = 4,
        };
        sides.Add(_left, 0, 0);
        sides.Add(_right, 1, 0);
        sides.Add(_leftCaption, 0, 1);
        sides.Add(_rightCaption, 1, 1);

        var content = new VerticalStackLayout
        {
            Spacing = 10,
            Children = { Kit.HeaderBar(title), sides, _status, _hint, _queue, _stop },
        };
        var window = Kit.OverlayWindow(host, content, preferredMaxWidth: 980, padding: 16, scroll: true);
        window.WidthRequest = window.MaximumWidthRequest;
        _overlay = Kit.AttachOverlay(host, window, () => Cancellation.Cancel());
        _pad = new PadOverlay(() => Cancellation.Cancel(), () => Cancellation.Cancel());
        Load();
    }

    /// <summary>Opens the screen over <paramref name="host"/> with the queued <paramref name="offers"/>, in order.</summary>
    public static TradeScreen Show(Grid host, string title, PokeldnRole role, PokeldnLink link, IReadOnlyList<Mon> offers)
    {
        var services = IPlatformApplication.Current!.Services;
        return new TradeScreen(host, title, role, link, offers, services.GetRequiredService<ISpriteService>(), services.GetRequiredService<IGameDataService>());
    }

    private BankEntry? Offer => _traded < _offers.Length ? _offers[_traded] : null;

    /// <summary>What pokeldn just said, with the trades finished so far. Any thread.</summary>
    public void Update(PokeldnStatus status, int traded) => MainThread.BeginInvokeOnMainThread(() => _ = UpdateAsync(status, traded));

    private async Task UpdateAsync(PokeldnStatus status, int traded)
    {
        _status.Text = status.Text;
        if (status.Trainer is { } trainer) _trainer = trainer;
        _hint.Text = status.Stage switch
        {
            PokeldnStage.Waiting => _role == PokeldnRole.Host ? _steps[2] : _steps[1],
            PokeldnStage.Connected or PokeldnStage.Shown => _steps[3],
            PokeldnStage.Failed => "Stop, check the Switch is searching from Link Trade, then try again.",
            _ => "",
        };
        if (status.Stage == PokeldnStage.Shown && status.Path is { } path) await ShowAsync(path);
        if (traded > _traded) await TradedAsync(traded);
        Captions();
    }

    /// <summary>The Pokémon the Switch put up, read from pokeldn's file, and whether Sword/Shield deems it legal.</summary>
    private async Task ShowAsync(string path)
    {
        var read = await Task.Run(() =>
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var services = IPlatformApplication.Current!.Services;
                var engine = services.GetRequiredService<ISaveEngine>();
                if (engine.TryDescribeEntity(bytes, _trainer is null ? "Your Switch" : $"{_trainer}'s Switch", "PK8") is not { } info) return null;
                bool? legal = null;
                using (var session = engine.OpenEntitySession(bytes, null, "PK8"))
                    if (session is not null) legal = services.GetRequiredService<ILegalityService>().Analyze(session, 0, 0).Valid;
                return new { Mon = new Mon(bytes, info), Legal = legal };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                AppLog.Warn("pokeldn", $"The Pokémon the Switch showed could not be read: {error.Message}");
                return null;
            }
        });
        if (read is null) return;
        _shown = _bank.Put(read.Mon);
        _shownLegal = read.Legal;
        Load();
    }

    /// <summary>A trade finished: the two sides cross over, then the next offer and an empty right side load.</summary>
    private async Task TradedAsync(int traded)
    {
        if (!_swapping && MotionSetting.Decorative && _left.Width > 0)
        {
            _swapping = true;
            var across = _right.X - _left.X;
            SoundEffects.Play(SoundCue.PutDown);
            await Task.WhenAll(_left.TranslateToAsync(across, 0, 320, Easing.CubicInOut), _right.TranslateToAsync(-across, 0, 320, Easing.CubicInOut));
            _left.TranslationX = _right.TranslationX = 0;
            _swapping = false;
        }
        _traded = traded;
        _shown = null;
        _shownLegal = null;
        _stop.Text = "Finish";
        Load();
    }

    private void Load()
    {
        _leftPanel.Request(Offer, _left.InvalidateSurface);
        _rightPanel.Request(_shown, _right.InvalidateSurface);
        _left.InvalidateSurface();
        _right.InvalidateSurface();
        _queue.InvalidateSurface();
        Captions();
    }

    private void Captions()
    {
        _leftCaption.Text = Offer is null
            ? $"All {_offers.Length} traded"
            : _offers.Length > 1 ? $"Your offer · {_traded + 1} of {_offers.Length} · legal in Sword/Shield" : "Your offer · legal in Sword/Shield";
        var whose = _trainer is null ? "Your Switch's offer" : $"{_trainer}'s offer";
        _rightCaption.Text = _shown is null ? whose : _shownLegal switch
        {
            true => $"{whose} · legal",
            false => $"{whose} · not legal by PKHeX",
            null => whose,
        };
        _rightCaption.TextColor = _shownLegal == false ? UiTokens.Bad : UiTokens.InkSoft;
    }

    private static void PaintSide(SKPaintSurfaceEventArgs e, BankMonPanel panel, BankEntry? entry, string empty)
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

    /// <summary>The queue: each offer's sprite, the one on offer lit, the traded ones ticked.</summary>
    private void PaintQueue(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        if (_offers.Length < 2) return;
        var size = (float)e.Info.Height;
        var gap = size * 0.25f;
        var x = (e.Info.Width - (_offers.Length * size + (_offers.Length - 1) * gap)) / 2;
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
        }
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
    private sealed class ScreenBank : IBankService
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
