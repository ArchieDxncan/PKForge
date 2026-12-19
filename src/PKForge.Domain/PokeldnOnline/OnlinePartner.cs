using System.Text.Json.Nodes;

namespace PKForge.Domain.PokeldnOnline;

public enum PartnerState { Searching, Paired, Lost, Closed }

/// <summary>What the partner (the pokeldn host's console) has said about one trade.</summary>
public sealed record PartnerRound(byte[]? Offer, bool Accepted, string Refused, bool Done);

/// <summary>
/// PKForge as one side of a pokeldn online trade (pokeldn docs/online.md): it joins the room, pairs with the
/// pokeldn host there and trades over the pair's sealed, numbered, acknowledged messages. What PKForge offers is
/// what a far-away player's console would; the host shows it on its own console and confirms only once both have.
/// <para>
/// Driven from outside: <see cref="Receive"/> takes each event from the relay, <see cref="Tick"/> runs its timers
/// (every 100 ms), and every event it makes goes to the publish callback. The clock is in seconds. Thread-safe:
/// one lock around everything.
/// </para>
/// </summary>
public sealed class OnlinePartner
{
    private const double AnnouncePeriod = 2.5;
    private const double PeerStale = 8;
    private const double InviteTimeout = 6;
    private const double SkipAfterRefusal = 10;
    private const double ResendPeriod = 2;
    private const double PingPeriod = 4;
    private const double HelloTimeout = 12;
    private const double LostAfter = 45;
    private const double AckDelay = 0.3;
    private const int Window = 64;
    private const int RecordLimit = 768;

    private readonly object _gate = new();
    private readonly Action<string> _publish;
    private readonly Func<double> _clock;
    private readonly string _name;
    private readonly byte[] _secret;
    private readonly byte[] _roomKey;
    private readonly byte[] _dhSecret;
    private readonly Dictionary<string, Peer> _peers = [];
    private readonly Dictionary<string, double> _skip = [];
    private readonly Dictionary<int, JsonObject> _unacked = [];
    private readonly Dictionary<int, JsonObject> _early = [];
    private readonly Dictionary<int, PartnerRound> _rounds = [];

    private (string Peer, double Deadline, string X)? _invite;
    private string? _peer;
    private string? _peerX;
    private byte[]? _key;
    private double _pairedAt, _heard, _lastSent, _ackDue, _lastAnnounce = double.NegativeInfinity;
    private int _outSeq, _inNext = 1;
    private bool _traded;
    private byte[]? _myOffer;
    private bool _myAccepted;

    private sealed record Peer(string X, string Name, double Seen, double First, bool Busy);

    public OnlinePartner(string game, string code, string name, Action<string> publish, Func<double> clock)
    {
        _publish = publish;
        _clock = clock;
        _name = name.Length > 24 ? name[..24] : name;
        Room = OnlineWire.Room(game, code);
        _roomKey = OnlineWire.RoomKey(Room);
        _secret = Schnorr.NewSecret();
        Me = OnlineWire.Hex(Schnorr.PublicKey(_secret));
        var (dhSecret, dhPublic) = X25519.NewKeyPair();
        _dhSecret = dhSecret;
        MyX = OnlineWire.Hex(dhPublic);
    }

    /// <summary>The room's id: a relay subscription for its <c>#t</c> tag sees every event of the trade.</summary>
    public string Room { get; }

    /// <summary>This side's signing key (hex).</summary>
    public string Me { get; }

    private string MyX { get; }

    public PartnerState State { get; private set; } = PartnerState.Searching;

    /// <summary>The partner's trainer name once paired.</summary>
    public string? PeerName { get; private set; }

    /// <summary>Why the partner went, once <see cref="PartnerState.Lost"/>.</summary>
    public string Ended { get; private set; } = "";

    /// <summary>The trade under way, from 1; it moves on when the partner's console completes one.</summary>
    public int Round { get; private set; } = 1;

    /// <summary>Something changed: the state, the partner's offer or confirmation, a trade done. On the caller's thread
    /// of <see cref="Receive"/> or <see cref="Tick"/>, outside the lock.</summary>
    public event Action? Changed;

    /// <summary>A trade completed: its round and what came over in it.</summary>
    public event Action<int, byte[]>? Traded;

    /// <summary>What the partner has said about the trade under way.</summary>
    public PartnerRound Theirs
    {
        get { lock (_gate) return _rounds.GetValueOrDefault(Round) ?? new PartnerRound(null, false, "", false); }
    }

    public byte[]? MyOffer { get { lock (_gate) return _myOffer; } }

    public bool MyAccepted { get { lock (_gate) return _myAccepted; } }

    // What PKForge does: the partner hears it as a far-away console's moves.

    /// <summary>Offers <paramref name="record"/> (a Sword/Shield .pk8) in this trade, in place of any offer before it.</summary>
    public void Offer(byte[] record)
    {
        if (record.Length is 0 or > RecordLimit) throw new ArgumentException("Not a Pokémon record.", nameof(record));
        Run(() =>
        {
            _myOffer = record.ToArray();
            _myAccepted = false;
            _traded |= State == PartnerState.Paired;
            Send(OfferMessage());
        });
    }

    /// <summary>Takes the offer back.</summary>
    public void Withdraw() => Run(() =>
    {
        _myOffer = null;
        _myAccepted = false;
        Send(new JsonObject { ["t"] = "withdraw", ["r"] = Round });
    });

    /// <summary>Confirms the trade: it goes ahead once the console has confirmed too.</summary>
    public void Accept() => Run(() =>
    {
        if (_myOffer is null) return;
        _myAccepted = true;
        Send(new JsonObject { ["t"] = "accept", ["r"] = Round });
    });

    /// <summary>Takes the confirmation back, if the console has not confirmed yet.</summary>
    public void Unaccept() => Run(() =>
    {
        _myAccepted = false;
        Send(new JsonObject { ["t"] = "unaccept", ["r"] = Round });
    });

    /// <summary>Leaves: the partner hears why.</summary>
    public void Close(string reason = "closed") => Run(() =>
    {
        if (State == PartnerState.Paired) Send(new JsonObject { ["t"] = "bye", ["why"] = reason }, reliable: false);
        State = PartnerState.Closed;
    });

    // The relay and the clock.

    /// <summary>An event from the relay (JSON text). Anything not for this room and this pair is ignored.</summary>
    public void Receive(string eventJson)
    {
        JsonObject? e;
        try { e = JsonNode.Parse(eventJson) as JsonObject; }
        catch (System.Text.Json.JsonException) { return; }
        if (e is null) return;
        Run(() => OnEvent(e));
    }

    public void Tick() => Run(OnTick);

    private void Run(Action action)
    {
        int changesBefore;
        List<(int, byte[])> traded;
        lock (_gate)
        {
            changesBefore = _changes;
            action();
            traded = [.. _done];
            _done.Clear();
            changesBefore = _changes - changesBefore;
        }
        foreach (var (round, record) in traded) Traded?.Invoke(round, record);
        if (changesBefore > 0 || traded.Count > 0) Changed?.Invoke();
    }

    private int _changes;
    private readonly List<(int, byte[])> _done = [];

    private void Touch() => _changes++;

    private void OnEvent(JsonObject e)
    {
        if (State == PartnerState.Closed) return;
        var now = _clock();
        if (e["content"]?.GetValueKind() != System.Text.Json.JsonValueKind.String || e["kind"]?.GetValueKind() != System.Text.Json.JsonValueKind.Number)
            return;
        if (!long.TryParse(e["created_at"]?.ToJsonString(), out var created) || created < now - LostAfter || created > now + 10) return;
        if (e["kind"]!.GetValue<int>() != OnlineWire.Kind) return;
        var sender = e["pubkey"]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? e["pubkey"]!.GetValue<string>() : null;
        if (!OnlineWire.IsHexKey(sender) || sender == Me) return;
        if (e["tags"] is not JsonArray tags) return;
        var inRoom = false;
        string? to = null;
        foreach (var tag in tags)
        {
            if (tag is not JsonArray { Count: >= 2 } pair || pair[0]?.GetValueKind() != System.Text.Json.JsonValueKind.String
                || pair[1]?.GetValueKind() != System.Text.Json.JsonValueKind.String) continue;
            var (name, value) = (pair[0]!.GetValue<string>(), pair[1]!.GetValue<string>());
            if (name == "t" && value == Room) inRoom = true;
            if (name == "p" && to is null) to = value;
        }
        if (!inRoom || !OnlineWire.IdMatches(e)) return;
        var outer = OnlineWire.Open(_roomKey, e["content"]!.GetValue<string>());
        if (outer is null) return;
        if (Text(outer, "t") == "here")
        {
            OnAnnounce(sender!, outer, now);
            return;
        }
        if (to != Me || Text(outer, "x") is not { } x || Text(outer, "c") is not { } c) return;
        if (State == PartnerState.Paired && (sender != _peer || x != _peerX)) return;
        if (_invite is { } invite && sender == invite.Peer && x != invite.X) return;
        if (Key(sender!, x) is not { } key || OnlineWire.Open(key, c) is not { } inner) return;
        OnDirect(sender!, x, key, inner, now);
    }

    private void OnAnnounce(string sender, JsonObject body, double now)
    {
        if (Int(body, "v") != OnlineWire.Protocol || !OnlineWire.IsHexKey(Text(body, "x"))) return;
        var name = Text(body, "n") ?? "";
        if (!OnlineWire.IsText(name, 24) || body["busy"]?.GetValueKind() is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False))
            return;
        var known = _peers.GetValueOrDefault(sender);
        if (known is null && _peers.Count >= 128) return;
        _peers[sender] = new Peer(Text(body, "x")!, name, now, known?.First ?? now, body["busy"]!.GetValue<bool>());
    }

    private byte[]? Key(string peer, string x)
    {
        if (!OnlineWire.IsHexKey(x)) return null;
        try
        {
            var shared = X25519.Agree(_dhSecret, Convert.FromHexString(x));
            return OnlineWire.PairKey(Room, Me, MyX, peer, x, shared);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private static readonly HashSet<string> Kinds =
        ["invite", "yes", "no", "hello", "ping", "bye", "offer", "share", "withdraw", "accept", "unaccept", "refused", "done"];

    private void OnDirect(string sender, string x, byte[] key, JsonObject msg, double now)
    {
        var kind = Text(msg, "t");
        if (kind is null || !Kinds.Contains(kind)) return;
        if (!OnlineWire.IsText(Text(msg, "n") ?? "", 24) || !OnlineWire.IsText(Text(msg, "why") ?? "", 200)) return;
        if (State == PartnerState.Paired && (sender != _peer || x != _peerX || !key.SequenceEqual(_key!))) return;
        if (kind == "invite")
        {
            if (State == PartnerState.Searching && _invite is null && string.CompareOrdinal(sender, Me) < 0)
            {
                Direct(sender, x, key, new JsonObject { ["t"] = "yes", ["n"] = _name });
                Pair(sender, x, key, Text(msg, "n") ?? "");
            }
            else Direct(sender, x, key, new JsonObject { ["t"] = "no" });
            return;
        }
        if (kind is "yes" or "no")
        {
            if (_invite is { } invite && invite.Peer == sender && State == PartnerState.Searching)
            {
                if (kind == "yes") Pair(sender, x, key, Text(msg, "n") ?? "");
                else
                {
                    _skip[sender] = now + SkipAfterRefusal;
                    _invite = null;
                }
            }
            else if (kind == "yes" && !(State == PartnerState.Paired && sender == _peer))
                Direct(sender, x, key, new JsonObject { ["t"] = "bye", ["why"] = "taken" });
            return;
        }
        // Relays keep no order: the partner's first numbered message can overtake its yes.
        if (State == PartnerState.Searching && _invite is { } pending && pending.Peer == sender && Int(msg, "s") is not null)
            Pair(sender, x, key, _peers.GetValueOrDefault(sender)?.Name ?? "");
        if (State != PartnerState.Paired || sender != _peer)
        {
            if (kind is not ("bye" or "ping")) Direct(sender, x, key, new JsonObject { ["t"] = "bye", ["why"] = "not paired" });
            return;
        }
        _heard = now;
        if (Int(msg, "a") is { } ack && ack >= 0 && ack <= _outSeq)
            foreach (var seq in _unacked.Keys.Where(s => s <= ack).ToList()) _unacked.Remove(seq);
        if (kind == "bye")
        {
            Lose(string.IsNullOrEmpty(Text(msg, "why")) ? "The partner left." : $"The partner left ({Text(msg, "why")}).");
            return;
        }
        if (Int(msg, "s") is not { } s || s < 1 || s >= _inNext + Window) return;
        if (s >= _inNext) _early[s] = msg;
        while (_early.Remove(_inNext, out var next))
        {
            Deliver(next);
            if (State != PartnerState.Paired) return;
            _inNext++;
        }
        if (_ackDue == 0) _ackDue = now + AckDelay;
    }

    private void Deliver(JsonObject msg)
    {
        var kind = Text(msg, "t");
        if (kind == "hello")
        {
            Touch();
            return;
        }
        if (Int(msg, "r") is not { } number || number < Math.Max(1, Round - 1) || number > Round + 2) return;
        var theirs = _rounds.GetValueOrDefault(number) ?? new PartnerRound(null, false, "", false);
        switch (kind)
        {
            case "offer":
                var record = Record(Text(msg, "d"));
                // The same Pokémon offered again stays the same offer (it still has to be confirmed again).
                if (record is not null && theirs.Offer is { } before && before.AsSpan().SequenceEqual(record)) record = before;
                _rounds[number] = record is null ? theirs with { Offer = null, Accepted = false } : theirs with { Offer = record, Accepted = false, Refused = "" };
                if (record is not null) _traded = true;
                break;
            case "withdraw":
                _rounds[number] = theirs with { Offer = null, Accepted = false };
                break;
            case "accept":
                _rounds[number] = theirs with { Accepted = true };
                break;
            case "unaccept":
                _rounds[number] = theirs with { Accepted = false };
                break;
            case "refused":
                _rounds[number] = theirs with { Refused = Text(msg, "why") ?? "" };
                // What was refused is no longer on offer there.
                if (number == Round) { _myOffer = null; _myAccepted = false; }
                break;
            case "done":
                _rounds[number] = theirs with { Done = true };
                if (number == Round) Complete();
                break;
            default:
                return;
        }
        Touch();
    }

    /// <summary>The console completed this round's trade: what it offered is what came over, and the next round starts.</summary>
    private void Complete()
    {
        if (_rounds.GetValueOrDefault(Round)?.Offer is { } received) _done.Add((Round, received));
        Send(new JsonObject { ["t"] = "done", ["r"] = Round });
        Round++;
        foreach (var old in _rounds.Keys.Where(n => n < Round - 1).ToList()) _rounds.Remove(old);
        _myOffer = null;
        _myAccepted = false;
    }

    private void Pair(string peer, string x, byte[] key, string name)
    {
        State = PartnerState.Paired;
        (_peer, _peerX, _key) = (peer, x, key);
        PeerName = string.IsNullOrEmpty(name) ? "a partner" : name;
        _invite = null;
        _pairedAt = _heard = _clock();
        Announce(force: true);
        Send(new JsonObject { ["t"] = "hello", ["n"] = _name, ["a"] = "PKForge" });
        if (_myOffer is not null)
        {
            Send(OfferMessage());
            if (_myAccepted) Send(new JsonObject { ["t"] = "accept", ["r"] = Round });
        }
        Touch();
    }

    private void Lose(string why)
    {
        if (State != PartnerState.Paired) return;
        if (!_traded)
        {
            // Nothing was offered either way yet: look for someone else.
            ResetSearch();
            return;
        }
        State = PartnerState.Lost;
        Ended = why;
        // What a gone partner offered can't be traded.
        if (_rounds.TryGetValue(Round, out var theirs)) _rounds[Round] = theirs with { Offer = null, Accepted = false };
        Touch();
    }

    private void ResetSearch()
    {
        if (_peer is not null) _skip[_peer] = _clock() + SkipAfterRefusal;
        State = PartnerState.Searching;
        _rounds.Clear();
        Round = 1;
        _peer = _peerX = PeerName = null;
        _key = null;
        _outSeq = 0;
        _unacked.Clear();
        _inNext = 1;
        _early.Clear();
        _ackDue = 0;
        Announce(force: true);
        Touch();
    }

    private void OnTick()
    {
        if (State == PartnerState.Closed) return;
        var now = _clock();
        foreach (var stale in _peers.Where(p => now - p.Value.Seen >= PeerStale).Select(p => p.Key).ToList()) _peers.Remove(stale);
        foreach (var over in _skip.Where(p => p.Value <= now).Select(p => p.Key).ToList()) _skip.Remove(over);
        if (State == PartnerState.Searching)
        {
            Announce();
            if (_invite is { } invite && now > invite.Deadline)
            {
                _skip[invite.Peer] = now + SkipAfterRefusal;
                _invite = null;
            }
            if (_invite is null)
            {
                // The lower signing key invites: the longest-waiting free peer above ours.
                var free = _peers.Where(p => string.CompareOrdinal(p.Key, Me) > 0 && !p.Value.Busy && !_skip.ContainsKey(p.Key))
                    .OrderBy(p => p.Value.First).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key).FirstOrDefault();
                if (free is not null && Key(free, _peers[free].X) is { } key)
                {
                    _invite = (free, now + InviteTimeout, _peers[free].X);
                    Direct(free, _peers[free].X, key, new JsonObject { ["t"] = "invite", ["n"] = _name });
                }
            }
            return;
        }
        if (State != PartnerState.Paired) return;
        Announce();
        if (_inNext == 1 && now - _pairedAt > HelloTimeout)
        {
            ResetSearch();
            return;
        }
        if (now - _heard > LostAfter)
        {
            Lose("Lost the partner.");
            return;
        }
        if (_unacked.Count > 0 && now - _lastSent > ResendPeriod)
        {
            foreach (var body in _unacked.Values.ToList())
            {
                var again = (JsonObject)body.DeepClone();
                again["a"] = _inNext - 1;
                Direct(_peer!, _peerX!, _key!, again);
            }
            _lastSent = now;
        }
        else if (now - _lastSent > PingPeriod || (_ackDue > 0 && now >= _ackDue))
            Send(new JsonObject { ["t"] = "ping" }, reliable: false);
    }

    private JsonObject OfferMessage() => new() { ["t"] = "offer", ["r"] = Round, ["d"] = Convert.ToBase64String(_myOffer!) };

    private void Send(JsonObject msg, bool reliable = true)
    {
        if (State != PartnerState.Paired) return;
        msg["a"] = _inNext - 1;
        if (reliable)
        {
            if (_unacked.Count >= Window)
            {
                Lose("The partner stopped acknowledging messages.");
                return;
            }
            msg["s"] = ++_outSeq;
            _unacked[_outSeq] = (JsonObject)msg.DeepClone();
        }
        Direct(_peer!, _peerX!, _key!, msg);
        _lastSent = _clock();
        _ackDue = 0;
    }

    private void Direct(string peer, string x, byte[] key, JsonObject inner)
    {
        var content = OnlineWire.Seal(_roomKey, new JsonObject { ["x"] = MyX, ["c"] = OnlineWire.Seal(key, inner) });
        _publish(OnlineWire.Event(_secret, Me, (long)_clock(), [["t", Room], ["p", peer]], content));
    }

    private void Announce(bool force = false)
    {
        var now = _clock();
        if (!force && now - _lastAnnounce < AnnouncePeriod) return;
        _lastAnnounce = now;
        var body = new JsonObject
        {
            ["t"] = "here", ["v"] = OnlineWire.Protocol, ["x"] = MyX, ["n"] = _name, ["a"] = "PKForge",
            ["busy"] = State != PartnerState.Searching,
        };
        _publish(OnlineWire.Event(_secret, Me, (long)now, [["t", Room]], OnlineWire.Seal(_roomKey, body)));
    }

    private static string? Text(JsonObject o, string key) =>
        o[key]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? o[key]!.GetValue<string>() : null;

    private static int? Int(JsonObject o, string key) =>
        o[key]?.GetValueKind() == System.Text.Json.JsonValueKind.Number && int.TryParse(o[key]!.ToJsonString(), out var n) ? n : null;

    private static byte[]? Record(string? base64)
    {
        if (base64 is null || base64.Length > 4 * ((RecordLimit + 2) / 3)) return null;
        try
        {
            var raw = Convert.FromBase64String(base64);
            return raw.Length is > 0 and <= RecordLimit ? raw : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
