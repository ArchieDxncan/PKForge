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
/// HOME's changes as one screen: a tab per list, a chip per game in it, that game's Pokémon as
/// cards, and the chosen one's changes beside them with what can be done about it. L/R pick the
/// list, ZL/ZR the game, the d-pad a card; A (or a tap) goes into the panel on the right
/// (up/down its buttons, A presses one, B or left comes back), B closes.
/// </summary>
public sealed class HomeChangesScreen : IPadHandler
{
    // Cards are at least this wide; the row's spare width is shared out so the grid fills its panel.
    private const float MinCardWidth = 172, CardHeight = 96, Gap = 8;
    // The sprite's room on a card, and how big one sprite pixel is drawn: every Pokémon at the
    // same scale, so a Caterpie stays small beside a Dialga.
    private const float SpriteRoomWidth = 72, SpriteRoomHeight = 60, SpritePixel = 1f;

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
    private readonly ScrollView _detailScroll;
    private readonly HorizontalStackLayout _tabBar = new() { Spacing = 6 };
    private readonly VerticalStackLayout _gameList = new() { Spacing = 2 };
    private readonly VerticalStackLayout _detailHead = new() { Spacing = 2 };
    private readonly VerticalStackLayout _detail = new() { Spacing = 4 };
    private readonly VerticalStackLayout _actionStack = new() { Spacing = 6 };
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Grid _overlay;
    private List<Card> _all = [];
    private List<Card> _cards = [];
    private readonly List<(Border Frame, Func<Task> Run)> _actions = [];
    private readonly List<SKRect> _hits = [];
    private HomeChangesTab _tab;
    private string? _game;
    private int _selected;
    private int _columns = 1;
    private float _cardWidth = MinCardWidth;
    private bool _inPanel;
    private int _action;
    private bool _busy;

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
        _detailScroll = new ScrollView { Content = _detail };

        // Left: the games in the open list. Middle: that game's Pokémon. Right: the chosen one,
        // its changes scrolling between its name and its buttons, which stay put.
        var games = Kit.Panel(new Grid
        {
            RowSpacing = 6,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            Children = { PanelTitle("Games"), Below(new ScrollView { Content = _gameList }, 1) },
        }, 8);
        var cards = Kit.Panel(_scroll, 8);
        var detail = Kit.Panel(new Grid
        {
            RowSpacing = 8,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Children = { _detailHead, Below(_detailScroll, 1), Below(_actionStack, 2) },
        });
        var body = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions = [new(new GridLength(190)), new(GridLength.Star), new(new GridLength(360))],
            Children = { games, cards, detail },
        };
        Grid.SetColumn(cards, 1);
        Grid.SetColumn(detail, 2);
        var tabs = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _tabBar };
        var footer = DsChrome.Footer(
            ("LR", "List", () => OnPadButton(PadButton.R)),
            ("ZL ZR", "Game", () => OnPadButton(PadButton.ZR)),
            ("A", "Choose", () => OnPadButton(PadButton.A)),
            ("B", "Back", () => OnPadButton(PadButton.B)));
        var screen = new Grid
        {
            Padding = new Thickness(14, 12, 14, 0),
            RowSpacing = 8,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Children = { Kit.HeaderBar("HOME changes"), Below(tabs, 1), Below(body, 2), Below(footer, 3) },
        };
        _overlay = Kit.AttachOverlay(host, new Grid { Children = { DsChrome.GridBackground(), screen } });
        _tab = Load(tab).Count > 0 ? tab : Tabs.Select(t => t.Tab).FirstOrDefault(t => Load(t).Count > 0, tab);
        Reload();
    }

    private static T Below<T>(T view, int row) where T : View
    {
        Grid.SetRow(view, row);
        return view;
    }

    private static Label PanelTitle(string text) => new()
    {
        Text = text, FontFamily = DsChrome.PixelFont, FontSize = UiTokens.TextTitle, TextColor = UiTokens.Bright,
        LineBreakMode = LineBreakMode.TailTruncation,
    };

    // ── Lists ────────────────────────────────────────────────────────────────

    private List<Card> Load(HomeChangesTab tab)
    {
        if (tab == HomeChangesTab.NotInHome)
            return [.. _service.NotInHome.OrderBy(m => m.Box).ThenBy(m => m.Slot)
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
            .OrderBy(s => s.Link.Box).ThenBy(s => s.Link.Slot)
            .Select(s => (Status: s, Entry: entries[s.Link.Tracker]))
            .Select(x => new Card(x.Entry.Nickname, x.Entry.Species, x.Entry.Form, x.Entry.Shiny, x.Entry.Level,
                x.Status.Link.DocumentId == HomeLink.BankDocument ? "Bank" : x.Status.Link.GameLabel, x.Status, null, x.Entry))];
    }

    /// <summary>The games in the open list, alphabetically with the Bank last.</summary>
    private List<string> Games() =>
        [.. _all.Select(c => c.Game).Distinct().OrderBy(g => g == "Bank").ThenBy(g => g, StringComparer.Ordinal)];

    /// <summary>Reads the lists again (after an action, a fixed Pokémon leaves its tab) and redraws.</summary>
    private void Reload()
    {
        var keep = _cards.ElementAtOrDefault(_selected);
        _all = Load(_tab);
        var games = Games();
        if (_game is null || !games.Contains(_game)) _game = games.FirstOrDefault();
        _cards = [.. _all.Where(c => c.Game == _game)];
        var at = keep is null ? 0 : _cards.FindIndex(c => c.Name == keep.Name && c.Species == keep.Species && c.Level == keep.Level);
        if (at < 0)
        {
            // The one chosen left the list: the cursor stays where it was, back on the cards.
            at = _selected;
            _inPanel = false;
        }
        _selected = Math.Clamp(at, 0, Math.Max(0, _cards.Count - 1));
        BuildBars();
        Fit();
        ShowDetail();
        _canvas.InvalidateSurface();
    }

    private static Border Chip(string text, bool active, Action tapped)
    {
        var chip = Kit.Tab(text, active);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => tapped();
        chip.GestureRecognizers.Add(tap);
        return chip;
    }

    private void BuildBars()
    {
        _tabBar.Children.Clear();
        foreach (var (tab, label) in Tabs)
        {
            var count = tab == _tab ? _all.Count : Load(tab).Count;
            if (count == 0 && tab != _tab) continue;
            _tabBar.Children.Add(Chip($"{label} ({count})", tab == _tab, () => SwitchTo(tab)));
        }
        _gameList.Children.Clear();
        var games = Games();
        for (var i = 0; i < games.Count; i++)
        {
            var game = games[i];
            var line = new Grid
            {
                ColumnSpacing = 6,
                ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            };
            line.Add(new Label
            {
                Text = game, FontSize = UiTokens.TextBody, LineBreakMode = LineBreakMode.TailTruncation,
                TextColor = game == _game ? UiTokens.Bright : UiTokens.Ink0, VerticalTextAlignment = TextAlignment.Center,
            }, 0);
            line.Add(Kit.Caption(_all.Count(c => c.Game == game).ToString()), 1);
            var row = Kit.Row(line, shaded: i % 2 == 1);
            Kit.SetRowFocus(row, game == _game, shaded: i % 2 == 1);
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => PickGame(game);
            row.GestureRecognizers.Add(tap);
            _gameList.Children.Add(row);
        }
        if (games.Count == 0) _gameList.Children.Add(Kit.Caption("None"));
    }

    private void SwitchTo(HomeChangesTab tab)
    {
        if (_busy || tab == _tab) return;
        _tab = tab;
        _game = null;
        ResetCursor();
    }

    private void PickGame(string game)
    {
        if (_busy || game == _game) return;
        _game = game;
        ResetCursor();
    }

    private void ResetCursor()
    {
        _cards = [];
        _selected = 0;
        _inPanel = false;
        Reload();
        _ = _scroll.ScrollToAsync(0, 0, false);
    }

    /// <summary>The tabs with Pokémon (and the open one), for L/R.</summary>
    private void StepTab(int direction)
    {
        var shown = Tabs.Select(t => t.Tab).Where(t => t == _tab || Load(t).Count > 0).ToList();
        SwitchTo(shown[(shown.IndexOf(_tab) + direction + shown.Count) % shown.Count]);
    }

    private void StepGame(int direction)
    {
        var games = Games();
        if (games.Count < 2 || _game is null) return;
        PickGame(games[(games.IndexOf(_game) + direction + games.Count) % games.Count]);
    }

    // ── The card grid ────────────────────────────────────────────────────────

    /// <summary>Columns for the width, and the canvas as tall as its rows (the scroll view scrolls it).</summary>
    private void Fit()
    {
        if (_canvas.Width <= 0) return;
        _columns = Math.Max(1, (int)((_canvas.Width + Gap) / (MinCardWidth + Gap)));
        _cardWidth = (float)((_canvas.Width - (_columns - 1) * Gap) / _columns);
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

    private static SKColor AccentOf(Card card) => card.Status?.State switch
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
            var selected = i == _selected;
            var x = i % _columns * (_cardWidth + Gap) * scale;
            var y = i / _columns * (CardHeight + Gap) * scale;
            var rect = new SKRect(x, y, x + _cardWidth * scale, y + CardHeight * scale);
            _hits.Add(rect);
            var round = new SKRoundRect(rect, 8 * scale);
            fill.Color = selected ? Pksm.SelectFill : Pksm.LogoDeck;
            canvas.DrawRoundRect(round, fill);
            // The state's colour as a strip down the leading edge.
            fill.Color = AccentOf(card);
            canvas.Save();
            canvas.ClipRoundRect(round, antialias: true);
            canvas.DrawRect(new SKRect(rect.Left, rect.Top, rect.Left + 5 * scale, rect.Bottom), fill);
            canvas.Restore();
            stroke.Color = selected ? (_inPanel ? Pksm.InkSoft : Pksm.SelectBorder) : Pksm.LogoGrid;
            stroke.StrokeWidth = (selected ? 2.5f : 1f) * scale;
            canvas.DrawRoundRect(round, stroke);

            var room = new SKRect(rect.Left + 8 * scale, rect.Top + 6 * scale,
                rect.Left + (8 + SpriteRoomWidth) * scale, rect.Top + (6 + SpriteRoomHeight) * scale);
            DrawSprite(canvas, room, scale, new SpriteLook(card.Species, card.Form, card.Shiny));

            fill.Color = Pksm.Ink;
            var textLeft = room.Right + 6 * scale;
            canvas.DrawText(Fit(card.Name, rect.Right - textLeft - 14 * scale, nameFont), textLeft, rect.Top + 28 * scale, SKTextAlign.Left, nameFont, fill);
            fill.Color = Pksm.InkSoft;
            canvas.DrawText($"Lv. {card.Level}", textLeft, rect.Top + 48 * scale, SKTextAlign.Left, smallFont, fill);
            if (card.Shiny)
            {
                fill.Color = Pksm.ShinyGoldOn(Pksm.LogoDeck);
                canvas.DrawCircle(rect.Right - 12 * scale, rect.Top + 12 * scale, 4 * scale, fill);
            }
            // What changed, in a word each, along the bottom.
            var kinds = (card.Status?.Changes ?? []).Concat(card.Status?.HomeSide ?? []).Select(c => KindName(c.Kind)).Distinct().ToList();
            if (kinds.Count > 0)
            {
                fill.Color = Pksm.InkSoft;
                canvas.DrawText(Fit(string.Join(" · ", kinds), rect.Width - 22 * scale, smallFont), rect.Left + 14 * scale, rect.Bottom - 11 * scale, SKTextAlign.Left, smallFont, fill);
            }
        }
    }

    /// <summary>
    /// The sprite at its own size (one sprite pixel to <see cref="SpritePixel"/> points, never
    /// stretched), standing on the bottom of its room; shrunk only when it is bigger than the room.
    /// </summary>
    private void DrawSprite(SKCanvas canvas, SKRect room, float scale, SpriteLook look)
    {
        if (_sprites.GetSprite(look) is not { } bitmap)
        {
            _sprites.Warm(look, () => MainThread.BeginInvokeOnMainThread(_canvas.InvalidateSurface));
            return;
        }
        // Pixel perfect: each sprite pixel is a whole number of screen pixels (on a 125% or 150%
        // display too), placed on whole screen pixels. Only a sprite too big for its room at one
        // screen pixel each is shrunk smoothly.
        var fit = Math.Min(room.Width / bitmap.Width, room.Height / bitmap.Height);
        var unit = MathF.Floor(Math.Min(SpritePixel * scale, fit));
        var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
        if (unit < 1)
        {
            unit = fit;
            sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        }
        var width = MathF.Round(bitmap.Width * unit);
        var height = MathF.Round(bitmap.Height * unit);
        var left = MathF.Round(room.MidX - width / 2);
        var top = MathF.Round(room.Bottom - height);
        var dest = new SKRect(left, top, left + width, top + height);
        canvas.DrawImage(SpriteImages.Of(bitmap), dest, sampling);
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
        if (index < 0) return;
        // A tap picks the Pokémon and hands the pad to its panel, as A does.
        Select(index);
        EnterPanel();
    }

    // ── The detail panel ─────────────────────────────────────────────────────

    private static Label Line(string text, double size, Color color, bool pixel = false) => new()
    {
        Text = text, FontSize = size, TextColor = color, LineBreakMode = LineBreakMode.WordWrap,
        FontFamily = pixel ? DsChrome.PixelFont : null,
    };

    private static string KindName(HomeChangeKind kind) => kind switch
    {
        HomeChangeKind.Evolved => "Evolved",
        HomeChangeKind.Level => "Level",
        HomeChangeKind.Moves => "Moves",
        HomeChangeKind.EffortValues => "EVs",
        HomeChangeKind.Nickname => "Nickname",
        HomeChangeKind.Friendship => "Friendship",
        _ => "Ribbons",
    };

    private static Border Pill(string text) => new()
    {
        Margin = new Thickness(0, 0, 4, 4),
        Padding = new Thickness(6, 2),
        StrokeThickness = 1,
        Stroke = UiTokens.ButtonEdge,
        BackgroundColor = UiTokens.ButtonTop,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 4 },
        Content = Line(text, 12, UiTokens.Ink0, pixel: true),
    };

    /// <summary>
    /// One change as a row: its kind on the left, what changed on the right. EVs come as one pill
    /// per stat, moves as a line for what was learned and one for what was forgotten.
    /// </summary>
    private static View ChangeRow(HomeChange change)
    {
        var text = change.Text.Replace(" in HOME", "", StringComparison.Ordinal);
        var value = text.IndexOf(": ", StringComparison.Ordinal) is var colon and >= 0 ? text[(colon + 2)..] : text;
        View content;
        switch (change.Kind)
        {
            case HomeChangeKind.EffortValues:
            {
                var pills = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                foreach (var stat in value.Split(", ", StringSplitOptions.RemoveEmptyEntries)) pills.Children.Add(Pill(stat));
                content = pills;
                break;
            }
            case HomeChangeKind.Moves:
            {
                var lines = new VerticalStackLayout { Spacing = 2 };
                foreach (var part in value.Split("; ", StringSplitOptions.RemoveEmptyEntries))
                    lines.Children.Add(Line(char.ToUpperInvariant(part[0]) + part[1..], UiTokens.TextBody, UiTokens.Ink0));
                content = lines;
                break;
            }
            case HomeChangeKind.Level when text.StartsWith("Level ", StringComparison.Ordinal):
                content = Line(text["Level ".Length..], UiTokens.TextBody, UiTokens.Ink0);
                break;
            case HomeChangeKind.Friendship when text.StartsWith("Friendship ", StringComparison.Ordinal):
                content = Line(text["Friendship ".Length..], UiTokens.TextBody, UiTokens.Ink0);
                break;
            default:
                content = Line(value, UiTokens.TextBody, UiTokens.Ink0);
                break;
        }
        var row = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = [new(new GridLength(78)), new(GridLength.Star)],
        };
        row.Add(Line(KindName(change.Kind), UiTokens.TextSmall, UiTokens.InkSoft, pixel: true), 0);
        row.Add(content, 1);
        return row;
    }

    /// <summary>A titled block of changes; nothing when there are none.</summary>
    private void Section(string title, IReadOnlyList<HomeChange> changes)
    {
        if (changes.Count == 0) return;
        if (_detail.Children.Count > 0) _detail.Children.Add(Kit.Divider(6));
        _detail.Children.Add(PanelTitle(title));
        for (var i = 0; i < changes.Count; i++)
            _detail.Children.Add(Kit.Row(ChangeRow(changes[i]), shaded: i % 2 == 1, padding: new Thickness(6, 5)));
    }

    private void ShowDetail()
    {
        _detailHead.Children.Clear();
        _detail.Children.Clear();
        _actionStack.Children.Clear();
        _actions.Clear();
        if (_cards.ElementAtOrDefault(_selected) is not { } card)
        {
            _detailHead.Children.Add(Kit.Caption("Nothing to look at in this list."));
            _inPanel = false;
            return;
        }
        _detailHead.Children.Add(Line($"{card.Name}{(card.Shiny ? " ★" : "")} · Lv. {card.Level}", 17, UiTokens.Bright, pixel: true));
        if (card.Missing is { } missing)
        {
            _detailHead.Children.Add(Kit.Caption($"{card.Game}, box {missing.Box + 1} slot {missing.Slot + 1}"));
            _detail.Children.Add(Kit.BodyText("It is in your games but not in HOME. Hide it if it isn't meant for HOME."));
            AddAction("Hide it", "close", async () =>
            {
                if (!await PadMenu.ConfirmAsync(_host, "Hide it?", $"{missing.Nickname} stays where it is and won't show here again.", "Hide")) return;
                _service.LeaveOut(missing);
                _status($"{missing.Nickname} is hidden from the list.");
            });
            FinishActions();
            return;
        }
        if (card.Status is not { } status || card.Entry is not { } entry) return;
        var link = status.Link;
        _detailHead.Children.Add(Kit.Caption(link.DocumentId == HomeLink.BankDocument ? $"In the Bank, box {link.Box + 1} slot {link.Slot + 1}" : $"{link.GameLabel}, box {link.Box + 1} slot {link.Slot + 1}"));
        Section($"Changed in {card.Game}", status.Changes);
        Section("Newer in HOME", status.HomeSide);

        switch (status.State)
        {
            case HomeLinkState.ChangedInGame:
                AddAction("Build updated copy", "update", () => HomeTrackerMenu.BuildUpdateAsync(_host, link, _status));
                AddAction("Compare", "info", () => HomeTrackerMenu.CompareAsync(_host, entry, link));
                AddAction("Discard changes", "close", () => DiscardAsync(card.Name, link));
                break;
            case HomeLinkState.HomeAhead:
                AddAction("Update the game copy", "download", () => HomeTrackerMenu.UpdateGameAsync(_host, link, _status));
                AddAction("Compare", "info", () => HomeTrackerMenu.CompareAsync(_host, entry, link));
                break;
            case HomeLinkState.Diverged:
                AddAction("Keep the game's", "update", () => HomeTrackerMenu.BuildUpdateAsync(_host, link, _status));
                AddAction("Keep HOME's", "download", () => HomeTrackerMenu.UpdateGameAsync(_host, link, _status));
                AddAction("Compare", "info", () => HomeTrackerMenu.CompareAsync(_host, entry, link));
                break;
        }
        AddAction("More…", "storage", () => HomeTrackerMenu.EntryAsync(_host, entry, _status));
        FinishActions();
    }

    /// <summary>Overwrites the game copy with HOME's, after asking: what it did in the game is lost.</summary>
    private async Task DiscardAsync(string name, HomeLink link)
    {
        if (!await PadMenu.ConfirmAsync(_host, "Discard these changes?",
                $"{name} in {link.GameLabel} goes back to how HOME has it, so what it did there is lost. " +
                (link.DocumentId == HomeLink.BankDocument ? "Its Bank entry is replaced." : "A restore point of the save is kept first."),
                "Discard"))
            return;
        var (success, message) = await _service.DiscardChangesAsync(link);
        if (success) _status(message);
        else await PadMenu.ShowAsync(_host, "Not discarded", message, "OK");
    }

    private void AddAction(string label, string icon, Func<Task> run)
    {
        var button = Kit.Capsule(label, UiTokens.AccentNeutral, _actions.Count == 0, icon);
        button.Clicked += (_, _) => _ = RunAsync(run);
        // The frame lights up while the pad is on this button.
        var frame = new Border
        {
            Padding = 2,
            StrokeThickness = 2,
            Stroke = Colors.Transparent,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = UiTokens.ControlRadius + 2 },
            Content = button,
        };
        _actions.Add((frame, run));
        _actionStack.Children.Add(frame);
    }

    private void FinishActions()
    {
        _action = Math.Clamp(_action, 0, Math.Max(0, _actions.Count - 1));
        if (_actions.Count == 0) _inPanel = false;
        LightAction();
    }

    private void EnterPanel()
    {
        if (_actions.Count == 0) return;
        _inPanel = true;
        _action = 0;
        LightAction();
        _canvas.InvalidateSurface();
    }

    private void LeavePanel()
    {
        _inPanel = false;
        LightAction();
        _canvas.InvalidateSurface();
    }

    private void MoveAction(int direction)
    {
        if (_actions.Count == 0) return;
        _action = Math.Clamp(_action + direction, 0, _actions.Count - 1);
        LightAction();
    }

    private void LightAction()
    {
        for (var i = 0; i < _actions.Count; i++)
            _actions[i].Frame.Stroke = _inPanel && i == _action ? UiTokens.Bright : Colors.Transparent;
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
        if (_inPanel)
        {
            switch (button)
            {
                case PadButton.Up: MoveAction(-1); return true;
                case PadButton.Down: MoveAction(1); return true;
                case PadButton.A when _actions.Count > 0: _ = RunAsync(_actions[_action].Run); return true;
                case PadButton.B or PadButton.Left: LeavePanel(); return true;
                case PadButton.Right: return true;
            }
        }
        switch (button)
        {
            case PadButton.L: StepTab(-1); return true;
            case PadButton.R: StepTab(1); return true;
            case PadButton.ZL: StepGame(-1); return true;
            case PadButton.ZR: StepGame(1); return true;
            case PadButton.Left: Select(_selected - 1); return true;
            case PadButton.Right:
                // Past the end of a row, right goes into the panel.
                if (_selected % _columns == _columns - 1 || _selected == _cards.Count - 1) EnterPanel();
                else Select(_selected + 1);
                return true;
            case PadButton.Up: Select(_selected - _columns); return true;
            case PadButton.Down: Select(_selected + _columns); return true;
            case PadButton.A: EnterPanel(); return true;
            case PadButton.B: _closed.TrySetResult(); return true;
            default: return true; // modal while open
        }
    }
}
