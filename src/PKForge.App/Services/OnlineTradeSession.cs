using PKForge.Domain;
using PKForge.Domain.PokeldnOnline;

namespace PKForge.App.Services;

/// <summary>
/// A trade PKForge plays itself (Start a Live Trade, on the PokeLDN page): a relay on this PC
/// (<see cref="LocalRelay"/>), PKForge's side of pokeldn's online trade (<see cref="OnlinePartner"/>) and pokeldn
/// hosting the Switch with <c>--online</c> in a room only they share. Sword/Shield over LAN or local wireless; Brilliant
/// Diamond/Shining Pearl, Legends Arceus, Scarlet/Violet and Legends Z-A over local wireless. Records cross in each
/// game's console form (<see cref="PKForge.Engine.LiveTradeWire"/>). What PKForge offers, the Switch sees; what the
/// Switch offers, PKForge sees; each side confirms, and the trade happens once both have, as between two consoles.
/// Ends when it is stopped, pokeldn exits, or the hour is up.
/// </summary>
public sealed class OnlineTradeSession : IAsyncDisposable
{
    private readonly LocalRelay _relay = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly System.Threading.Timer _ticker;
    private Task<int>? _pokeldn;

    private OnlineTradeSession(PKForge.Engine.TradeGame game, string linkCode, PokeldnLink link)
    {
        Game = game;
        LinkCode = linkCode;
        Link = link;
        // The online room only PKForge and this run of pokeldn know: pokeldn joins it from --online-code.
        RoomCode = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
        Partner = new OnlinePartner(game.Key, RoomCode, PokeldnTrade.PlayerName, _relay.Publish, () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        _relay.Published += Partner.Receive;
        _relay.Note += line => AppLog.Info("pokeldn", line);
        Partner.Changed += () =>
        {
            // The Switch putting a Pokémon up is proof it is here, should its joining line have been missed; and the
            // Pokémon names its player where pokeldn's log doesn't.
            if (Partner.Theirs.Offer is { } offer)
            {
                SwitchHere = true;
                if (Trainer is null && PKForge.Engine.LiveTradeWire.FromWire(game, offer) is { } record)
                    Trainer = PKForge.Engine.LiveTradeWire.Holder(game, record);
            }
            Changed?.Invoke();
        };
        Partner.Traded += (_, record) => Traded?.Invoke(record);
        _ticker = new System.Threading.Timer(_ => Partner.Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The game the Switch is playing.</summary>
    public PKForge.Engine.TradeGame Game { get; }

    /// <summary>PKForge's side of the trade: its offer and confirmation, and the Switch's.</summary>
    public OnlinePartner Partner { get; }

    public string LinkCode { get; }

    private string RoomCode { get; }

    public PokeldnLink Link { get; }

    /// <summary>What pokeldn last said about the Switch, read from its log (<see cref="PokeldnTrade.Read"/>).</summary>
    public PokeldnStatus? Status { get; private set; }

    /// <summary>The Switch is in the trade (pokeldn saw it join): until then, an offer waits for it.</summary>
    public bool SwitchHere { get; private set; }

    /// <summary>The Switch's trainer, once pokeldn names it.</summary>
    public string? Trainer { get; private set; }

    /// <summary>Why it ended, once it has; null while it runs.</summary>
    public string? Ended { get; private set; }

    /// <summary>Something changed. Any thread.</summary>
    public event Action? Changed;

    /// <summary>A trade completed: what came over. Any thread.</summary>
    public event Action<byte[]>? Traded;

    /// <summary>Starts the relay and pokeldn; the session runs until <see cref="StopAsync"/> or pokeldn exits. The Switch
    /// sees <paramref name="trainer"/> (a save's trainer) as its partner, else PKForge.</summary>
    public static OnlineTradeSession Start(string exe, PKForge.Engine.TradeGame game, PokeldnLink link, string linkCode, string? keys,
        string? trainer = null)
    {
        var swordShield = game == PKForge.Engine.TradeGames.SwordShield;
        if (!swordShield)
        {
            if (link != PokeldnLink.Wireless) throw new ArgumentException($"{game.Name} trades over local wireless only.", nameof(link));
            if (string.IsNullOrWhiteSpace(keys)) throw new ArgumentException("Local wireless needs the Switch's keys file.", nameof(keys));
            linkCode = PokeldnGames.CodeFor(game.Key, linkCode);
        }
        var session = new OnlineTradeSession(game, linkCode, link);
        session._relay.Start();
        session._ticker.Change(100, 100);
        var folder = Path.Combine(Pokeldn.TradesFolder, "online-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var args = swordShield
            ? PokeldnTrade.OnlineHost(link, linkCode, session.RoomCode, Path.Combine(folder, "received.pk8"), keys, trainer)
            : PokeldnGames.OnlineHost(game.Key, folder, Path.Combine(folder, "shown"), keys!, linkCode, session.RoomCode, AppLog.NewCapture(game.Key), trainer);
        // pokeldn's online partner finds PKForge's only through this PC's relay (pokeldn/online/relays.py).
        var environment = new Dictionary<string, string> { ["POKELDN_RELAYS"] = session._relay.Url };
        session._pokeldn = Pokeldn.RunAsync(exe, args, session.OnLine, session._stop.Token,
            link == PokeldnLink.Wireless ? $"{PokeldnChoices.AdapterRadio}:" : null, environment);
        _ = session.WatchAsync();
        return session;
    }

    private void OnLine(string line)
    {
        AppLog.Info("pokeldn", line);
        if (PokeldnTrade.Read(line) is not { } status) return;
        Status = status;
        if (status.Trainer is { } trainer) Trainer = trainer;
        if (status.Stage is PokeldnStage.Connected or PokeldnStage.Shown or PokeldnStage.Trading or PokeldnStage.Traded) SwitchHere = true;
        if (status.Stage is PokeldnStage.Waiting or PokeldnStage.Failed) SwitchHere = false;
        Changed?.Invoke();
    }

    private async Task WatchAsync()
    {
        int exit;
        try { exit = await _pokeldn!.ConfigureAwait(false); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Error("pokeldn", "pokeldn could not run", error);
            Ended = $"pokeldn could not run: {error.Message}";
            Changed?.Invoke();
            return;
        }
        AppLog.Info("pokeldn", $"The trade session's pokeldn ended with {exit}");
        Ended ??= _stop.IsCancellationRequested ? "The trade ended."
            : Status?.Text == PokeldnTrade.SwitchLeft ? $"{(Trainer is { Length: > 0 } name ? name : "Your Switch")} left, so the trade ended."
            : exit == 0 ? "pokeldn closed the trade." : $"pokeldn stopped (exit {exit}).";
        Partner.Close("pokeldn ended");
        Changed?.Invoke();
    }

    /// <summary>Ends the trade: PKForge leaves, pokeldn stops, the relay closes.</summary>
    public async Task StopAsync()
    {
        Ended ??= "The trade ended.";
        Partner.Close("PKForge ended the trade");
        // The goodbye goes out before pokeldn is told to stop.
        await Task.Delay(300).ConfigureAwait(false);
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_pokeldn is not null)
        {
            try { await _pokeldn.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
            catch (Exception error) when (error is TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await _ticker.DisposeAsync().ConfigureAwait(false);
        await _relay.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }
}
