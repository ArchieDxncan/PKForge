using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.Domain;
using PKForge.Engine;

namespace PKForge.App.Views;

/// <summary>
/// What the full-screen summary walks: a box of <see cref="Count"/> slots, which of them
/// hold a mon, where to start, and how to decode one (optionally with its legality
/// verdict, which is slower and arrives second). <see cref="Moved"/> lets the host keep
/// its cursor on the mon being viewed; <see cref="CanEdit"/> offers the X shortcut;
/// <see cref="Icon"/> draws the box overview the second screen shows meanwhile.
/// </summary>
public sealed record SummaryDeck(
    int Count,
    Func<int, bool> Occupied,
    int Start,
    Func<int, bool, Task<MonSummary?>> Load,
    string Context,
    bool CanEdit = false,
    Action<int>? Moved = null,
    Func<int, SlotIcon?>? Icon = null,
    SummaryGameViews? Games = null);

/// <summary>
/// The summary's game switch: the Switch games a slot's Pokémon can be seen in, and its summary as
/// one of them would hold it (null, with why, when it can't go there). Both run off the UI thread.
/// </summary>
public sealed record SummaryGameViews(
    Func<int, IReadOnlyList<SummaryGame>> Available,
    Func<int, SummaryGame, bool, (MonSummary? Summary, string? Refusal)> Load);

/// <summary>How the summary closed: the slot it ended on and whether X asked for the editor.</summary>
public sealed record SummaryResult(int Slot, bool EditRequested);

/// <summary>
/// The full-screen Pokémon summary for single-screen play (and anyone who wants the big
/// view): L/R walk the previous/next mon of the box, skipping empty slots; the d-pad's
/// left/right (or a swipe, or the tabs) turn the page and up/down scroll it; X opens the
/// editor where the host allows it; B closes. Read-only, so it is always available -
/// Hardcore mode included.
/// </summary>
public sealed class MonSummaryScreen : IPadPagingHandler
{
    /// <summary>How long the host's cursor waits before following a burst of L/R presses.</summary>
    private const int HostFollowDelayMs = 300;

    private readonly Grid _host;
    private readonly SummaryDeck _deck;
    private readonly MonSummaryView _view;
    private readonly Label _title;
    private readonly Grid _overlay;
    private readonly GamepadRouter? _router;
    private readonly SecondScreenState? _secondScreen;
    private readonly SecondScreenClaim? _secondClaim;
    private readonly IReadOnlyList<SlotIcon?> _icons;
    private readonly TaskCompletionSource<SummaryResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Decoded summaries for this deck (the summary is read-only, so nothing goes stale while it
    // is open): a revisited or prefetched mon shows in one repaint. UI thread only.
    // By slot and the game it is seen in ("" for as stored).
    private readonly Dictionary<(int Slot, string Game), MonSummary?> _full = new();
    private readonly Dictionary<(int Slot, string Game), MonSummary?> _quick = new();
    private readonly Dictionary<(int Slot, string Game), string?> _refusals = new();
    // The games each slot's Pokémon can be seen in, and the one asked for (null: as stored). The
    // choice holds while walking the box; a Pokémon that can't go there shows as stored.
    private readonly Dictionary<int, IReadOnlyList<SummaryGame>> _games = new();
    private readonly Border? _gameChip;
    private readonly Label? _gameLabel;
    private SummaryGame? _game;
    private SummaryGame? _shown;
    // One decode at a time: the loaders share the live session / engine with nobody else here.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _slot;
    private int _sequence;
    private int _hostSlot;
    private IDispatcherTimer? _follow;
    private bool _closed;

    public static Task<SummaryResult> ShowAsync(Grid host, ISpriteService sprites, SummaryDeck deck, SummaryPage page = SummaryPage.Info) =>
        new MonSummaryScreen(host, sprites, deck, page)._result.Task;

    private MonSummaryScreen(Grid host, ISpriteService sprites, SummaryDeck deck, SummaryPage page)
    {
        var ctorWatch = System.Diagnostics.Stopwatch.StartNew();
        _host = host;
        _deck = deck;
        _slot = _hostSlot = deck.Start;
        _router = IPlatformApplication.Current?.Services.GetService<GamepadRouter>();
        _view = new MonSummaryView(sprites);
        _view.SetPage(page);

        var previous = Kit.MiniCapsule("‹ L", UiTokens.Ink0);
        previous.Clicked += (_, _) => Step(-1);
        var next = Kit.MiniCapsule("R ›", UiTokens.Ink0);
        next.Clicked += (_, _) => Step(1);
        // The app's own header strip (Kit.HeaderBar), centred title.
        var header = (Border)Kit.HeaderBar("Summary");
        _title = (Label)header.Content!;
        _title.HorizontalTextAlignment = TextAlignment.Center;
        var top = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
            Children = { previous, header, next },
        };
        Grid.SetColumn(header, 1);
        Grid.SetColumn(next, 3);
        if (deck.Games is not null)
        {
            // Which game it is seen as: tap (or −) for the next one it can go to. A tab in the
            // menu-button language, lit while it shows another game than its own.
            _gameLabel = new Label
            {
                Text = "As stored", FontFamily = DsChrome.PixelFont, FontSize = UiTokens.TextLabel,
                VerticalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.NoWrap,
            };
            _gameChip = Kit.Tab("");
            _gameChip.Content = new HorizontalStackLayout
            {
                Spacing = 7,
                VerticalOptions = LayoutOptions.Center,
                Children = { Kit.GlyphKey("−"), PksmIcons.Icon("game", 18, PksmIcons.White), _gameLabel },
            };
            _gameChip.Padding = new Thickness(7, 0, 12, 0);
            _gameChip.HeightRequest = 36;
            _gameChip.VerticalOptions = LayoutOptions.Center;
            _gameChip.IsVisible = false;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => CycleGame();
            _gameChip.GestureRecognizers.Add(tap);
            ShowGameChip(null);
            top.Children.Add(_gameChip);
            Grid.SetColumn(_gameChip, 2);
        }

        var hints = new List<(string, string, Action?)>
        {
            ("◀▶", "Page", () => _view.TurnPage(1)),
            ("LR", "Pokémon", () => OnPadButton(PadButton.R)),
        };
        // Y plays the cry again (the chip under the ball does the same); hidden with cries off.
        if (IPlatformApplication.Current?.Services.GetService<CryService>()?.Enabled == true)
            hints.Add(("Y", "♪ Cry", () => _view.PlayCry()));
        if (deck.Games is not null) hints.Add(("−", "Game", () => CycleGame()));
        if (deck.CanEdit) hints.Add(("X", "Edit", () => Close(true)));
        hints.Add(("B", "Close", () => Close(false)));
        var hintBar = Kit.HintBar(hints.ToArray());

        var surface = new Grid
        {
            Padding = new Thickness(12, 10),
            RowSpacing = 8,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Children = { top, _view, hintBar },
        };
        Grid.SetRow(_view, 1);
        Grid.SetRow(hintBar, 2);
        // The storage world's logo grid behind it, like every other full screen in the app.
        var screen = new Grid { Children = { Kit.DeviceBackground(), surface } };

        _overlay = Kit.AttachOverlay(host, screen);
        _router?.Push(this);
        // The top screen now carries the details: the lower one switches to the box overview
        // (never the same summary twice) until this closes.
        _icons = Enumerable.Range(0, deck.Count).Select(i => deck.Occupied(i) ? deck.Icon?.Invoke(i) : null).ToArray();
        _secondScreen = IPlatformApplication.Current?.Services.GetService<SecondScreenState>();
        _secondClaim = _secondScreen?.Routes.OpenOverlay(SecondScreenOwner.Summary);
        _ = LoadAsync();
        PerfTrace.Log("screen.open", ctorWatch);
        PerfTrace.UntilIdle("screen.open", host.Dispatcher);
    }

    private async Task LoadAsync()
    {
        var sequence = ++_sequence;
        var slot = _slot;
        var (position, total) = SummaryNavigation.Position(slot, _deck.Count, _deck.Occupied);
        var context = total > 0 ? $"{_deck.Context} · {position} / {total}" : _deck.Context;
        _title.Text = $"Summary · {context}";
        if (_secondScreen is not null)
            _secondScreen.Overview = new SummaryOverview(_deck.Context, _deck.Count, slot, _icons, position, total);
        bool Wanted() => sequence == _sequence && !_closed;
        SummaryGame? game;
        MonSummary? quick;
        try
        {
            game = await GameFor(slot, Wanted);
            if (!Wanted()) return;
            var key = (slot, game?.Format ?? "");
            if (_full.TryGetValue(key, out var cached))
            {
                ShowFor(key, cached, legalityPending: false);
                Cry(cached);
                await WarmNeighboursAsync(slot, game, Wanted);
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            quick = await GetAsync(slot, game, false, Wanted);
            PerfTrace.Log("screen.load.quick", watch);
            if (!Wanted()) return;
            ShowFor(key, quick, legalityPending: quick is not null);
            Cry(quick);
            if (quick is null) return;
            watch.Restart();
            try
            {
                var full = await GetAsync(slot, game, true, Wanted);
                PerfTrace.Log("screen.load.full", watch);
                if (!Wanted()) return;
                _view.Show(full ?? quick);
            }
            catch (Exception error)
            {
                // The Pokémon read fine: it stays, and the Legality page says why the check could not run.
                if (!Wanted()) return;
                _view.Show(quick with { LegalityError = Domain.ErrorText.Plain(error) });
            }
        }
        catch (Exception error)
        {
            if (!Wanted()) return;
            _view.Show(null, emptyText: $"Can't read this Pokémon\n{Domain.ErrorText.Plain(error)}");
            return;
        }
        await WarmNeighboursAsync(slot, game, Wanted);
    }

    /// <summary>The summary of a slot, or the card saying why it can't be shown in the game asked for.</summary>
    private void ShowFor((int Slot, string Game) key, MonSummary? summary, bool legalityPending)
    {
        if (summary is null && _refusals.TryGetValue(key, out var refusal) && _shown is { } game)
            _view.Show(null, emptyText: $"Can't show it in {game.Name}\n{refusal}");
        else
            _view.Show(summary, legalityPending: legalityPending, emptyText: "Nothing here");
    }

    /// <summary>Warm the neighbours so the next L/R is a single repaint. One that can't be read is
    /// left for when it comes up: it never takes the place of the Pokémon shown.</summary>
    private async Task WarmNeighboursAsync(int slot, SummaryGame? game, Func<bool> wanted)
    {
        foreach (var direction in new[] { 1, -1 })
        {
            if (!wanted()) return;
            if (SummaryNavigation.Step(slot, direction, _deck.Count, _deck.Occupied) is not { } neighbour) continue;
            try
            {
                var seen = game is not null && (await GamesOf(neighbour)).Any(g => g.Format == game.Format) ? game : null;
                if (!_full.ContainsKey((neighbour, seen?.Format ?? ""))) await GetAsync(neighbour, seen, true, () => !_closed);
            }
            catch (Exception error)
            {
                Services.AppLog.Warn("summary", $"Could not read slot {neighbour + 1} ahead: {error.Message}");
            }
        }
    }

    /// <summary>The game the slot's Pokémon is seen in: the one asked for when it can go there, else
    /// none (as stored). Keeps the game chip in step.</summary>
    private async Task<SummaryGame?> GameFor(int slot, Func<bool> wanted)
    {
        if (_deck.Games is null) return null;
        IReadOnlyList<SummaryGame> games;
        try { games = await GamesOf(slot); }
        catch (Exception error)
        {
            Services.AppLog.Warn("summary", $"Could not list the games for slot {slot + 1}: {error.Message}");
            games = [];
        }
        var game = _game is { } asked ? games.FirstOrDefault(g => g.Format == asked.Format) : null;
        if (wanted())
        {
            _shown = game;
            ShowGameChip(game);
            _gameChip!.IsVisible = games.Count > 0;
        }
        return game;
    }

    /// <summary>The chip's words and look: resting as stored, lit while another game's copy shows.</summary>
    private void ShowGameChip(SummaryGame? game)
    {
        if (_gameChip is null || _gameLabel is null) return;
        _gameLabel.Text = game is null ? "As stored" : $"As in {game.Name}";
        Kit.SetTab(_gameChip, active: game is not null);
        _gameLabel.TextColor = game is null ? UiTokens.InkSoft : UiTokens.Bright;
    }

    private async Task<IReadOnlyList<SummaryGame>> GamesOf(int slot)
    {
        if (_deck.Games is null) return [];
        if (_games.TryGetValue(slot, out var known)) return known;
        await _gate.WaitAsync();
        try
        {
            if (_games.TryGetValue(slot, out known)) return known;
            var games = await Task.Run(() => _deck.Games.Available(slot));
            _games[slot] = games;
            return games;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The next game the shown Pokémon can be seen in, then back to as stored.</summary>
    private void CycleGame()
    {
        if (_closed || _deck.Games is null || !_games.TryGetValue(_slot, out var games) || games.Count == 0) return;
        var options = new List<SummaryGame?> { null };
        options.AddRange(games);
        var at = options.FindIndex(g => g?.Format == _shown?.Format);
        _game = options[(at + 1) % options.Count];
        _ = LoadAsync();
    }

    /// <summary>Cached, serialized decode. A request that stopped being wanted while it queued is dropped.</summary>
    private async Task<MonSummary?> GetAsync(int slot, SummaryGame? game, bool legality, Func<bool> wanted)
    {
        var key = (slot, game?.Format ?? "");
        if (_full.TryGetValue(key, out var full)) return full;
        if (!legality && _quick.TryGetValue(key, out var quick)) return quick;
        await _gate.WaitAsync();
        try
        {
            if (_full.TryGetValue(key, out full)) return full;
            if (!legality && _quick.TryGetValue(key, out quick)) return quick;
            if (!wanted()) return null;
            MonSummary? built;
            if (game is null || _deck.Games is null) built = await _deck.Load(slot, legality);
            else
            {
                var games = _deck.Games;
                (built, var refusal) = await Task.Run(() => games.Load(slot, game, legality));
                _refusals[key] = refusal;
            }
            (legality ? _full : _quick)[key] = built;
            return built;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Its cry as a Pokémon comes up, as in HOME (the save's era picks the set).</summary>
    private static void Cry(MonSummary? mon)
    {
        if (mon is null) return;
        IPlatformApplication.Current?.Services.GetService<CryService>()?.Play(mon.Species, mon.Form, mon.Generation, mon.Traits.Gigantamax, mon.IsEgg);
    }

    private void Step(int direction)
    {
        if (_closed) return;
        if (SummaryNavigation.Step(_slot, direction, _deck.Count, _deck.Occupied) is not { } target) return;
        _slot = target;
        ScheduleHostFollow();
        _ = LoadAsync();
    }

    /// <summary>
    /// The host's cursor (and the second-screen inspector behind it) follows once the
    /// L/R burst settles - never on every press, so walking the box stays one repaint.
    /// </summary>
    private void ScheduleHostFollow()
    {
        if (_deck.Moved is null) return;
        // Nothing shows the host while the summary covers the only screen: catch up on close.
        if (!HasSecondScreen) return;
        _follow ??= CreateFollowTimer();
        _follow.Stop();
        _follow.Start();
    }

    private static bool HasSecondScreen =>
        IPlatformApplication.Current?.Services.GetService<ISecondaryDisplayHost>()?.IsAvailable == true;

    private IDispatcherTimer CreateFollowTimer()
    {
        var timer = _host.Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(HostFollowDelayMs);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => FollowHost();
        return timer;
    }

    private void FollowHost()
    {
        _follow?.Stop();
        if (_hostSlot == _slot || _deck.Moved is null) return;
        _hostSlot = _slot;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _deck.Moved(_slot);
        PerfTrace.Log("screen.moved-host", watch);
    }

    public bool OnPadButton(PadButton button)
    {
        switch (button)
        {
            case PadButton.L: Step(-1); return true;
            case PadButton.R: Step(1); return true;
            case PadButton.Left: _view.TurnPage(-1); return true;
            case PadButton.Right: _view.TurnPage(1); return true;
            case PadButton.Up: _view.ScrollBy(-1); return true;
            case PadButton.Down: _view.ScrollBy(1); return true;
            case PadButton.X:
                if (_deck.CanEdit) Close(true);
                return true;
            case PadButton.Select:
                CycleGame();
                return true;
            case PadButton.Y:
            case PadButton.R3:
                _view.PlayCry();
                return true;
            case PadButton.B:
            case PadButton.Start:
                Close(false);
                return true;
            default:
                return true; // the summary owns the pad while it is open
        }
    }

    private void Close(bool edit)
    {
        if (_closed) return;
        _closed = true;
        FollowHost();
        _router?.Remove(this);
        _secondClaim?.Release();
        if (_secondScreen is not null) _secondScreen.Overview = null;
        _host.Remove(_overlay);
        _result.TrySetResult(new SummaryResult(_slot, edit));
    }
}

/// <summary>Decodes summaries off the UI thread, from a bank entry's bytes or a live save slot.</summary>
public static class SummaryLoaders
{
    // Bank summaries by (entry, content hash): an entry's bytes only change through an edit,
    // which changes the hash, so a cursor sweeping back over the bank never decodes twice.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, int, int), MonSummary?> BankFull = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, int, int), MonSummary?> BankQuick = new();

    /// <summary>A bank entry opens in its own throwaway entity session, exactly like the bank editor.</summary>
    public static Task<MonSummary?> FromBank(IBankService bank, ISaveEngine engine, IMonSummaryService summaries,
        BankEntry entry, bool analyzeLegality) => Task.Run(() =>
    {
        var original = bank.GetData(entry.Id);
        var (data, format) = (original, entry.Info.Format);
        // The Bank's own Pokémon are shown in their HOME form; HOME's boxes already are.
        if (bank is not Services.HomeBankView)
            (data, format, _) = Services.BankHomeForms.Shown(entry, original);
        var hash = new HashCode();
        hash.AddBytes(data);
        var key = (entry.Id, data.Length, hash.ToHashCode());
        // The HOME page is looked up fresh every time: a HOME check may have run since.
        MonSummary? WithHome(MonSummary? summary)
        {
            if (summary is null) return null;
            if (bank is Services.HomeBankView view)
            {
                var tracker = view.TrackerOf(entry.Id);
                return WithRealMet(summary with { Home = HomeOf(link => tracker is { } t && link.Tracker == t) }, tracker);
            }
            var soul = PKForge.Engine.Home.HomeTracking.SoulOf(original, entry.Info.Format);
            bool Mine(HomeLink link) => soul is not null && link.DocumentId == HomeLink.BankDocument && link.Soul == soul;
            return WithRealMet(summary with { Home = soul is null ? HomeSyncView.NotLinked : HomeOf(Mine) }, TrackerOf(Mine));
        }
        if (BankFull.TryGetValue(key, out var full)) return WithHome(full);
        if (!analyzeLegality && BankQuick.TryGetValue(key, out var quick)) return WithHome(quick);
        MonSummary? built;
        using (var session = engine.OpenEntitySession(data, entry.Info.Nickname, format))
            built = Logged(session is null ? null : summaries.Build(session, 0, 0, analyzeLegality));
        var cache = analyzeLegality ? BankFull : BankQuick;
        if (cache.Count > 256) cache.Clear();
        cache[key] = built;
        return WithHome(built);
    });

    public static Task<MonSummary?> FromSlot(ISaveEngineSession session, IMonSummaryService summaries,
        int box, int slot, bool analyzeLegality) => Task.Run(() =>
    {
        var built = Logged(summaries.Build(session, box, slot, analyzeLegality));
        if (built is null) return null;
        string? soul = null;
        try
        {
            var export = session.ExportSlot(box, slot);
            soul = PKForge.Engine.Home.HomeTracking.SoulOf(export.Data, export.Format);
        }
        catch (Exception)
        {
            // A Pokémon PKHeX cannot read (a ROM hack's) is never in HOME.
        }
        bool Mine(HomeLink link) => soul is not null && link.DocumentId != HomeLink.BankDocument && link.Soul == soul;
        return WithRealMet(built with
        {
            Home = soul is null ? HomeSyncView.NotLinked : HomeOf(Mine),
        }, TrackerOf(Mine));
    });

    /// <summary>A Pokémon to see in other games: its bytes, HOME's record of it and the HOME page.</summary>
    private sealed record GameSource(byte[] Data, string? Format, PKForge.Engine.Home.HomeEntity? Home, HomeSyncView HomeView);

    /// <summary>The game switch for a save's box (or party, box -1).</summary>
    public static SummaryGameViews GamesOfSlots(ISaveEngineSession session, ISaveEngine engine, IMonSummaryService summaries, int box) =>
        GamesOfSlots(session, engine, summaries, slot => (box, slot));

    /// <summary>The game switch for a view whose slots <paramref name="at"/> turns into the save's box and slot (null: none).</summary>
    public static SummaryGameViews GamesOfSlots(ISaveEngineSession session, ISaveEngine engine, IMonSummaryService summaries, Func<int, (int Box, int Slot)?> at)
    {
        GameSource? Source(int cell)
        {
            if (at(cell) is not { } place) return null;
            var (box, slot) = place;
            var export = session.ExportSlot(box, slot);
            if (export.Data is not { Length: > 0 }) return null;
            var soul = PKForge.Engine.Home.HomeTracking.SoulOf(export.Data, export.Format);
            bool Mine(HomeLink link) => soul is not null && link.DocumentId != HomeLink.BankDocument && link.Soul == soul;
            return new GameSource(export.Data, export.Format, HomeEntityOf(TrackerOf(Mine)), soul is null ? HomeSyncView.NotLinked : HomeOf(Mine));
        }
        return Games(Source, engine, summaries);
    }

    /// <summary>The game switch for a Bank (or HOME) box, its entries by slot.</summary>
    public static SummaryGameViews GamesOfBank(IBankService bank, ISaveEngine engine, IMonSummaryService summaries, Func<int, BankEntry?> entryAt)
    {
        GameSource? Source(int slot)
        {
            if (entryAt(slot) is not { } entry) return null;
            var data = bank.GetData(entry.Id);
            if (bank is Services.HomeBankView view)
            {
                var tracker = view.TrackerOf(entry.Id);
                return new GameSource(data, entry.Info.Format, HomeEntityOf(tracker), HomeOf(link => tracker is { } t && link.Tracker == t));
            }
            var soul = PKForge.Engine.Home.HomeTracking.SoulOf(data, entry.Info.Format);
            bool Mine(HomeLink link) => soul is not null && link.DocumentId == HomeLink.BankDocument && link.Soul == soul;
            var home = PKForge.Engine.Home.HomeTracking.ReadRecord(bank.HomeRecord(entry.Id)) ?? HomeEntityOf(TrackerOf(Mine));
            return new GameSource(data, entry.Info.Format, home, soul is null ? HomeSyncView.NotLinked : HomeOf(Mine));
        }
        return Games(Source, engine, summaries);
    }

    private static SummaryGameViews Games(Func<int, GameSource?> read, ISaveEngine engine, IMonSummaryService summaries)
    {
        // A Pokémon PKHeX cannot read (a ROM hack's) has no other game to be seen in.
        GameSource? source(int slot)
        {
            try { return read(slot); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Services.AppLog.Warn("summary", $"Could not read slot {slot + 1} for the game switch: {error.Message}");
                return null;
            }
        }
        return new(
        slot => source(slot) is { } s ? SummaryGames.Available(s.Data, s.Format, s.Home) : [],
        (slot, game, legality) =>
        {
            if (source(slot) is not { } s) return (null, "PKHeX can't read this Pokémon.");
            var copy = SummaryGames.Copy(s.Data, s.Format, s.Home, game, Services.PokemonHistorySetting.Active(), out var refusal);
            if (copy is null) return (null, refusal ?? $"It can't go to {game.Name}.");
            using var session = engine.OpenEntitySession(copy.Data, copy.Nickname, copy.Format);
            if (session is null) return (null, $"PKHeX can't read it as {game.Name} holds it.");
            var built = Logged(summaries.Build(session, 0, 0, legality));
            return (built is null ? null : built with { Home = s.HomeView }, null);
        });
    }

    private static PKForge.Engine.Home.HomeEntity? HomeEntityOf(ulong? tracker)
    {
        if (tracker is not { } t) return null;
        try { return IPlatformApplication.Current?.Services.GetService<Services.HomeTrackerService>()?.Entity(t); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // The HOME Pokémon linked to the copy that passes the test, if any.
    private static ulong? TrackerOf(Func<HomeLink, bool> mine) =>
        IPlatformApplication.Current?.Services.GetService<Services.HomeTrackerService>()?.Statuses
            .FirstOrDefault(s => mine(s.Link))?.Link.Tracker;

    /// <summary>
    /// A copy in Sword/Shield's format from Legends: Arceus, BD/SP or S/V holds only HOME's stand-in
    /// met location and Sword/Shield as its game. HOME still keeps the origin game's own block: its
    /// real game and met place are shown from there. Only what is shown changes, never the data.
    /// </summary>
    private static MonSummary WithRealMet(MonSummary summary, ulong? tracker)
    {
        if (tracker is not { } t || summary.Met is not { } met || !PKForge.Engine.Home.HomeOrigin.IsStandInLocation(met.MetLocation)) return summary;
        try
        {
            var service = IPlatformApplication.Current?.Services.GetService<Services.HomeTrackerService>();
            if (service?.Entity(t)?.OriginalMet() is not { } real) return summary;
            return summary with
            {
                Met = met with
                {
                    VersionName = real.VersionName,
                    MetLocationName = real.MetLocationName,
                    MetLevel = real.MetLevel,
                    MetDate = real.MetDate.Length > 0 ? real.MetDate : met.MetDate,
                },
            };
        }
        catch (Exception error)
        {
            Services.AppLog.Warn("home", $"Could not read HOME's origin data for {summary.SpeciesName}: {error.Message}");
            return summary;
        }
    }

    // What the last HOME check said about the links that pass the test.
    private static HomeSyncView HomeOf(Func<HomeLink, bool> mine)
    {
        var tracker = IPlatformApplication.Current?.Services.GetService<Services.HomeTrackerService>();
        return tracker is null ? HomeSyncView.NotLinked : HomeSyncView.From([.. tracker.Statuses.Where(s => mine(s.Link))]);
    }

    // A legality check that failed goes in the log, for a shared crash/log report.
    private static MonSummary? Logged(MonSummary? summary)
    {
        if (summary?.LegalityError is { } error) Services.AppLog.Warn("legality", $"{summary.SpeciesName}: {error}");
        return summary;
    }
}
