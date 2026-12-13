using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.Chrome;
using PKForge.Domain;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace PKForge.App.Views;

/// <summary>The lists of <see cref="HomeChangesScreen"/>, one tab each.</summary>
public enum HomeChangesTab { ChangedInGame, NewerInHome, BothChanged, NotInHome }

/// <summary>
/// HOME's changes as one screen: a tab per list, the Pokémon as cards, and the chosen one's
/// changes beside them (HOME | the game), with what can be done about it. The d-pad picks a card,
/// L/R the tab, A does the first action, Y opens everything else, B closes.
/// </summary>
public sealed class HomeChangesScreen : IPadHandler
{
    private const float CardWidth = 168, CardHeight = 92, Gap = 8;

    /// <summary>One card: a link in a state, or a game Pokémon not in HOME.</summary>
    private sealed record Card(string Name, int Species, int Form, bool Shiny, int Level, string Game, HomeLinkStatus? Status, HomeMissing? Missing, HomeEntryInfo? Entry);

    private static readonly (HomeChangesTab Tab, string Label)[] Tabs =
    [
        (HomeChangesTab.ChangedInGame, "Changed in game"),
        (HomeChangesTab.NewerInHome, "Newer in HOME"),
        (HomeChangesTab.BothChanged, "Both changed"),
        (HomeChangesTab.NotInHome, "Not in HOME yet"),
    ];

    private readonly Grid _host;
    private readonly Action<string> _status;
    private readonly HomeTrackerService _service;
    private readonly ISpriteService _sprites;
    private readonly SKCanvasView _canvas = new() { EnableTouchEvents = true };
    private readonly ScrollView _scroll;
    private readonly HorizontalStackLayout _tabBar = new() { Spacing = 6 };
    private readonly VerticalStackLayout _detail = new() { Spacing = 8 };
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Grid _overlay;
    private List<Card> _cards = [];
    private List<(string Label, Func<Task> Run)> _actions = [];
    private readonly List<SKRect> _hits = [];
    private HomeChangesTab _tab;
    private int _selected;
    private int _columns = 1;
    private bool _busy;
    private Func<Task>? _then;

    /// <summary>Opens on <paramref name="tab"/> (the first one with Pokémon when it has none) until B.</summary>
    public static async Task ShowAsync(Grid host, HomeChangesTab tab, Action<string> status)
    {
        var screen = new HomeChangesScreen(host, tab, status);
        var router = IPlatformApplication.Current?.Services.GetService<GamepadRouter>();
        router?.Push(screen);
        try { await screen._closed.Task; }
        finally
        {
            router?.Remove(screen);
            host.Remove(screen._overlay);
        }
        if (screen._then is { } then) await then();
    }

    private HomeChangesScreen(Grid host, HomeChangesTab tab, Action<string> status)
    {
        _host = host;
        _status = status;
        var services = IPlatformApplication.Current!.Services;
        _service = services.GetRequiredService<HomeTrackerService>();
        _sprites = services.GetRequiredService<ISpriteService>();
        _canvas.PaintSurface += PaintGuard.Wrap("HomeChangesScreen.OnPaint", OnPaint);
        _canvas.Touch += OnTouch;
        _canvas.SizeChanged += (_, _) => Fit();
        _scroll = new ScrollView { Content = _canvas };

        var detail = Kit.Panel(new ScrollView { Content = _detail });
        var body = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = [new(new GridLength(3, GridUnitType.Star)), new(new GridLength(2, GridUnitType.Star))],
            Children = { _scroll, detail },
        };
        Grid.SetColumn(detail, 1);
        var footer = DsChrome.Footer(
            ("LR", "List", () => OnPadButton(PadButton.R)),
            ("A", "Do it", () => OnPadButton(PadButton.A)),
            ("Y", "More", () => OnPadButton(PadButton.Y)),
            ("B", "Close", () => OnPadButton(PadButton.B)));
        var screen = new Grid
        {
            Padding = new Thickness(14, 12, 14, 0),
            RowSpacing = 10,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Children = { _tabBar, body, footer },
        };
        Grid.SetRow(body, 1);
        Grid.SetRow(footer, 2);
        _overlay = Kit.AttachOverlay(host, new Grid { Children = { DsChrome.GridBackground(), screen } });
        _tab = tab;
        Reload();
        if (_cards.Count == 0 && Tabs.Select(t => t.Tab).FirstOrDefault(t => Load(t).Count > 0, tab) is var first && first != tab)
        {
            _tab = first;
            Reload();
        }
    }

    // ── Lists ────────────────────────────────────────────────────────────────

    private List<Card> Load(HomeChangesTab tab)
    {
        if (tab == HomeChangesTab.NotInHome)
            return [.. _service.NotInHome.OrderBy(m => m.GameLabel, StringComparer.Ordinal).ThenBy(m => m.Box).ThenBy(m => m.Slot)
                .Select(m => new Card(m.Nickname, m.Species, m.Form, m.Shiny, m.Level, m.DocumentId == HomeLink.BankDocument ? "Bank" : m.GameLabel, null, m, null))];
        var state = tab switch
        {
            HomeChangesTab.ChangedInGame => HomeLinkState.ChangedInGame,
            HomeChangesTab.NewerInHome => HomeLinkState.HomeAhead,
            _ => HomeLinkState.Diverged,
        };
        var entries = _service.Store.Entries().ToDictionary(e => e.Tracker);
        return [.. _service.Statuses.Where(s => s.State == state && entries.ContainsKey(s.Link.Tracker))
            .DistinctBy(s => (s.Link.Tracker, s.Link.DocumentId))
            .Select(s => (Status: s, Entry: entries[s.Link.Tracker]))
            .OrderBy(x => x.Status.Link.GameLabel, StringComparer.Ordinal).ThenBy(x => x.Entry.Species)
            .Select(x => new Card(x.Entry.Nickname, x.Entry.Species, x.Entry.Form, x.Entry.Shiny, x.Entry.Level, x.Status.Link.GameLabel, x.Status, null, x.Entry))];
    }

    /// <summary>Reads the lists again (after an action, a fixed Pokémon leaves its tab) and redraws.</summary>
    private void Reload()
    {
        var keep = _cards.ElementAtOrDefault(_selected);
        _cards = Load(_tab);
        _selected = keep is null ? 0 : Math.Max(0, _cards.FindIndex(c => c.Name == keep.Name && c.Game == keep.Game && c.Species == keep.Species));
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _cards.Count - 1));
        BuildTabs();
        Fit();
        ShowDetail();
        _canvas.InvalidateSurface();
    }

    private void BuildTabs()
    {
        _tabBar.Children.Clear();
        foreach (var (tab, label) in Tabs)
        {
            var count = tab == _tab ? _cards.Count : Load(tab).Count;
            if (count == 0 && tab != _tab) continue;
            var chip = Kit.Tab($"{label} ({count})", tab == _tab);
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => SwitchTo(tab);
            chip.GestureRecognizers.Add(tap);
            _tabBar.Children.Add(chip);
        }
    }

    private void SwitchTo(HomeChangesTab tab)
    {
        if (_busy || tab == _tab) return;
        _tab = tab;
        _cards = [];
        _selected = 0;
        Reload();
        _ = _scroll.ScrollToAsync(0, 0, false);
    }

    /// <summary>The tabs with Pokémon (and the open one), for L/R.</summary>
    private void StepTab(int direction)
    {
        var shown = Tabs.Select(t => t.Tab).Where(t => t == _tab || Load(t).Count > 0).ToList();
        var at = shown.IndexOf(_tab);
        SwitchTo(shown[(at + direction + shown.Count) % shown.Count]);
    }

    // ── The card grid ────────────────────────────────────────────────────────

    /// <summary>Columns for the width, and the canvas as tall as its rows (the scroll view scrolls it).</summary>
    private void Fit()
    {
        if (_canvas.Width <= 0) return;
        _columns = Math.Max(1, (int)((_canvas.Width + Gap) / (CardWidth + Gap)));
        var rows = Math.Max(1, (_cards.Count + _columns - 1) / _columns);
        var height = rows * (CardHeight + Gap);
        if (Math.Abs(_canvas.HeightRequest - height) > 0.5) _canvas.HeightRequest = height;
        _canvas.InvalidateSurface();
    }

    private void Select(int index)
    {
        if (_cards.Count == 0) return;
        _selected = Math.Clamp(index, 0, _cards.Count - 1);
        var top = _selected / _columns * (CardHeight + Gap);
        if (top < _scroll.ScrollY) _ = _scroll.ScrollToAsync(0, top, false);
        else if (top + CardHeight > _scroll.ScrollY + _scroll.Height) _ = _scroll.ScrollToAsync(0, top + CardHeight - _scroll.Height, false);
        ShowDetail();
        _canvas.InvalidateSurface();
    }

    private SKColor AccentOf(Card card) => card.Status?.State switch
    {
        HomeLinkState.ChangedInGame => Pksm.Legal,
        HomeLinkState.HomeAhead => Pksm.LogoCyan,
        HomeLinkState.Diverged => Pksm.Illegal,
        _ => Pksm.InkSoft,
    };

    private void OnPaint(object? sender, SKPaintSurfaceEventArgs args)
    {
        var canvas = args.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        _hits.Clear();
        var scale = _canvas.Width > 0 ? (float)(args.Info.Width / _canvas.Width) : 1f;
        var face = BoxBrowserPage.PixelTypeface();
        using var nameFont = new SKFont(face, 15 * scale);
        using var smallFont = new SKFont(face, 12 * scale);
        using var fill = new SKPaint { IsAntialias = true };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        if (_cards.Count == 0)
        {
            fill.Color = Pksm.InkSoft;
            canvas.DrawText("Nothing here.", 12 * scale, 30 * scale, SKTextAlign.Left, nameFont, fill);
            return;
        }
        for (var i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            var x = i % _columns * (CardWidth + Gap) * scale;
            var y = i / _columns * (CardHeight + Gap) * scale;
            var rect = new SKRect(x, y, x + CardWidth * scale, y + CardHeight * scale);
            _hits.Add(rect);
            var round = new SKRoundRect(rect, 8 * scale);
            fill.Color = i == _selected ? Pksm.SelectFill : Pksm.LogoDeck;
            canvas.DrawRoundRect(round, fill);
            // The state's colour as a strip down the leading edge.
            fill.Color = AccentOf(card);
            canvas.Save();
            canvas.ClipRoundRect(round, antialias: true);
            canvas.DrawRect(new SKRect(rect.Left, rect.Top, rect.Left + 5 * scale, rect.Bottom), fill);
            canvas.Restore();
            stroke.Color = i == _selected ? Pksm.SelectBorder : Pksm.LogoGrid;
            stroke.StrokeWidth = (i == _selected ? 2.5f : 1f) * scale;
            canvas.DrawRoundRect(round, stroke);

            var look = new SpriteLook(card.Species, card.Form, card.Shiny);
            var spriteBox = new SKRect(rect.Left + 10 * scale, rect.Top + 8 * scale, rect.Left + 66 * scale, rect.Top + 64 * scale);
            if (_sprites.GetSprite(look) is { } bitmap)
                canvas.DrawImage(SpriteImages.Of(bitmap), spriteBox, new SKSamplingOptions(SKFilterMode.Nearest));
            else _sprites.Warm(look, () => MainThread.BeginInvokeOnMainThread(_canvas.InvalidateSurface));

            fill.Color = Pksm.Ink;
            var textLeft = rect.Left + 72 * scale;
            canvas.DrawText(Fit(card.Name, rect.Right - textLeft - 6 * scale, nameFont), textLeft, rect.Top + 26 * scale, SKTextAlign.Left, nameFont, fill);
            fill.Color = Pksm.InkSoft;
            canvas.DrawText($"Lv. {card.Level}", textLeft, rect.Top + 46 * scale, SKTextAlign.Left, smallFont, fill);
            if (card.Shiny)
            {
                fill.Color = Pksm.ShinyGoldOn(Pksm.LogoDeck);
                canvas.DrawCircle(rect.Right - 12 * scale, rect.Top + 12 * scale, 4 * scale, fill);
            }
            fill.Color = Pksm.InkSoft;
            canvas.DrawText(Fit(card.Game, rect.Width - 20 * scale, smallFont), rect.Left + 12 * scale, rect.Bottom - 10 * scale, SKTextAlign.Left, smallFont, fill);
        }
    }

    /// <summary>The text cut to fit a width, with an ellipsis.</summary>
    private static string Fit(string text, float width, SKFont font)
    {
        if (font.MeasureText(text) <= width) return text;
        while (text.Length > 1 && font.MeasureText(text + "…") > width) text = text[..^1];
        return text + "…";
    }

    private void OnTouch(object? sender, SKTouchEventArgs args)
    {
        // The wheel is the scroll view's: only presses are this screen's.
        args.Handled = args.ActionType is SKTouchAction.Pressed or SKTouchAction.Released;
        if (args.ActionType != SKTouchAction.Released || _busy) return;
        var index = _hits.FindIndex(r => r.Contains(args.Location));
        if (index >= 0) Select(index);
    }

    // ── The detail panel ─────────────────────────────────────────────────────

    private static Label Line(string text, double size, Color color, bool pixel = false) => new()
    {
        Text = text, FontSize = size, TextColor = color, LineBreakMode = LineBreakMode.WordWrap,
        FontFamily = pixel ? DsChrome.PixelFont : null,
    };

    private void ShowDetail()
    {
        _detail.Children.Clear();
        _actions = [];
        if (_cards.ElementAtOrDefault(_selected) is not { } card)
        {
            _detail.Children.Add(Line("Nothing to look at in this list.", 14, UiTokens.InkSoft));
            return;
        }
        _detail.Children.Add(Line($"{card.Name}{(card.Shiny ? " ★" : "")} · Lv. {card.Level}", 18, UiTokens.Bright, pixel: true));
        if (card.Missing is { } missing)
        {
            _detail.Children.Add(Line($"{card.Game}, box {missing.Box + 1} slot {missing.Slot + 1}", 13, UiTokens.InkSoft));
            _detail.Children.Add(Line("It is in your games but not in HOME. Hide it if it isn't meant for HOME.", 14, UiTokens.Ink0));
            AddAction("Hide it", "close", UiTokens.AccentNeutral, async () =>
            {
                if (!await PadMenu.ConfirmAsync(_host, "Hide it?", $"{missing.Nickname} stays where it is and won't show here again.", "Hide")) return;
                _service.LeaveOut(missing);
                _status($"{missing.Nickname} is hidden from the list.");
            });
            return;
        }
        if (card.Status is not { } status || card.Entry is not { } entry) return;
        var link = status.Link;
        _detail.Children.Add(Line(link.DocumentId == HomeLink.BankDocument ? "In the Bank" : $"{link.GameLabel}, box {link.Box + 1} slot {link.Slot + 1}", 13, UiTokens.InkSoft));

        var columns = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
        };
        var home = Column("HOME", status.HomeSide, "Nothing newer.");
        var game = Column(link.GameLabel, status.Changes, "Nothing newer.");
        columns.Add(home, 0);
        columns.Add(game, 1);
        _detail.Children.Add(columns);

        switch (status.State)
        {
            case HomeLinkState.ChangedInGame:
                AddAction("Build updated copy", "update", UiTokens.AccentNeutral, () => HomeTrackerMenu.BuildUpdateAsync(_host, link, _status));
                AddAction("Open the Transfer Bank", "bank", UiTokens.AccentNeutral, () =>
                {
                    _then = () => HomeTrackerMenu.OpenTransferBankAsync(_host);
                    _closed.TrySetResult();
                    return Task.CompletedTask;
                });
                break;
            case HomeLinkState.HomeAhead:
                AddAction("Update the game copy", "download", UiTokens.AccentNeutral, () => HomeTrackerMenu.UpdateGameAsync(_host, link, _status));
                break;
            case HomeLinkState.Diverged:
                AddAction("Keep the game's", "update", UiTokens.AccentNeutral, () => HomeTrackerMenu.BuildUpdateAsync(_host, link, _status));
                AddAction("Keep HOME's", "download", UiTokens.AccentNeutral, () => HomeTrackerMenu.UpdateGameAsync(_host, link, _status));
                break;
        }
        AddAction("Compare", "info", UiTokens.AccentNeutral, () => HomeTrackerMenu.CompareAsync(_host, entry, link));
        AddAction("More…", "storage", UiTokens.AccentNeutral, () => HomeTrackerMenu.EntryAsync(_host, entry, _status));
    }

    private static View Column(string title, IReadOnlyList<HomeChange> changes, string none)
    {
        var stack = new VerticalStackLayout { Spacing = 4 };
        stack.Children.Add(Line(title, 14, UiTokens.Bright, pixel: true));
        if (changes.Count == 0) stack.Children.Add(Line(none, 13, UiTokens.InkSoft));
        foreach (var change in changes) stack.Children.Add(Line("· " + change.Text, 13, UiTokens.Ink0));
        return stack;
    }

    private void AddAction(string label, string icon, Color accent, Func<Task> run)
    {
        var primary = _actions.Count == 0;
        _actions.Add((label, run));
        var button = Kit.Capsule(label, accent, primary, icon);
        button.Clicked += (_, _) => _ = RunAsync(run);
        _detail.Children.Add(button);
    }

    /// <summary>Runs an action over this screen, then reads the lists again.</summary>
    private async Task RunAsync(Func<Task> run)
    {
        if (_busy) return;
        _busy = true;
        try { await run(); }
        catch (Exception error)
        {
            _status(ErrorText.Plain(error));
        }
        finally { _busy = false; }
        if (!_closed.Task.IsCompleted) Reload();
    }

    public bool OnPadButton(PadButton button)
    {
        if (_busy) return true;
        switch (button)
        {
            case PadButton.L or PadButton.ZL: StepTab(-1); return true;
            case PadButton.R or PadButton.ZR: StepTab(1); return true;
            case PadButton.Left: Select(_selected - 1); return true;
            case PadButton.Right: Select(_selected + 1); return true;
            case PadButton.Up: Select(_selected - _columns); return true;
            case PadButton.Down: Select(_selected + _columns); return true;
            case PadButton.A when _actions.Count > 0: _ = RunAsync(_actions[0].Run); return true;
            case PadButton.Y when _actions.Count > 0: _ = RunAsync(_actions[^1].Run); return true;
            case PadButton.B: _closed.TrySetResult(); return true;
            default: return true; // modal while open
        }
    }
}
