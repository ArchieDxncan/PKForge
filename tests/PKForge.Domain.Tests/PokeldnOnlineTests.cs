using System.Net.WebSockets;
using Xunit;
using System.Text;
using System.Text.Json.Nodes;
using PKForge.Domain.PokeldnOnline;

namespace PKForge.Domain.Tests;

/// <summary>pokeldn's online trade protocol, as PKForge speaks it to a pokeldn host through a relay on this PC.</summary>
public sealed class PokeldnOnlineTests
{
    [Fact]
    public void Schnorr_signs_the_BIP340_test_vector()
    {
        var secret = Convert.FromHexString("0000000000000000000000000000000000000000000000000000000000000003");
        Assert.Equal("f9308a019258c31049344f85f89d5229b531c845836f99b08601f113bce036f9", OnlineWire.Hex(Schnorr.PublicKey(secret)));
        var signature = Schnorr.Sign(secret, new byte[32], new byte[32]);
        Assert.Equal("e907831f80848d1069a5371b402410364bdf1c5f8307b0084c55f1ce2dca8215"
            + "25f66a4a85ea8b71e482a74f382d2ce5ebeee8fdb2172f477df4900d310536c0", OnlineWire.Hex(signature));
    }

    [Fact]
    public void A_signature_verifies_and_a_changed_message_does_not()
    {
        var secret = Schnorr.NewSecret();
        var message = System.Security.Cryptography.SHA256.HashData("trade"u8);
        var signature = Schnorr.Sign(secret, message);
        Assert.True(Schnorr.Verify(Schnorr.PublicKey(secret), message, signature));
        message[0] ^= 1;
        Assert.False(Schnorr.Verify(Schnorr.PublicKey(secret), message, signature));
    }

    [Fact]
    public void X25519_matches_RFC7748()
    {
        var scalar = Convert.FromHexString("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4");
        var u = Convert.FromHexString("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c");
        Assert.Equal("c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552", OnlineWire.Hex(X25519.Agree(scalar, u)));
    }

    [Fact]
    public void Two_key_pairs_agree()
    {
        var (a, aPublic) = X25519.NewKeyPair();
        var (b, bPublic) = X25519.NewKeyPair();
        Assert.Equal(X25519.Agree(a, bPublic), X25519.Agree(b, aPublic));
    }

    [Fact]
    public void A_sealed_message_opens_only_with_its_key()
    {
        var key = new byte[32];
        key[0] = 7;
        var sealedText = OnlineWire.Seal(key, new JsonObject { ["t"] = "offer", ["r"] = 1 });
        Assert.Equal("offer", OnlineWire.Open(key, sealedText)?["t"]?.GetValue<string>());
        Assert.Null(OnlineWire.Open(new byte[32], sealedText));
        Assert.Null(OnlineWire.Open(key, "not base64"));
    }

    [Fact]
    public void An_event_is_signed_over_its_id()
    {
        var secret = Schnorr.NewSecret();
        var pubkey = OnlineWire.Hex(Schnorr.PublicKey(secret));
        var e = (JsonObject)JsonNode.Parse(OnlineWire.Event(secret, pubkey, 1_700_000_000, [["t", "room"]], "a+b/c="))!;
        Assert.True(OnlineWire.IdMatches(e));
        Assert.True(Schnorr.Verify(Convert.FromHexString(pubkey), Convert.FromHexString(e["id"]!.GetValue<string>()),
            Convert.FromHexString(e["sig"]!.GetValue<string>())));
        // Python's json.dumps leaves + and / alone: the id must hash the same text.
        Assert.Contains("\"a+b/c=\"", e.ToJsonString().Replace("\\u002B", "+"));
        e["content"] = "changed";
        Assert.False(OnlineWire.IdMatches(e));
    }

    [Fact]
    public void The_room_depends_on_the_game_and_code()
    {
        Assert.Equal(64, OnlineWire.Room("swsh", "").Length);
        Assert.NotEqual(OnlineWire.Room("swsh", "1234"), OnlineWire.Room("swsh", "5678"));
        Assert.Equal(OnlineWire.Room("swsh", ""), OnlineWire.Room("swsh", "open"));
    }

    /// <summary>Two partners on one in-memory relay, on a clock the test moves.</summary>
    private sealed class Pair
    {
        public double Now = 1_700_000_000;
        public readonly OnlinePartner A;
        public readonly OnlinePartner B;
        private readonly Queue<string> _wire = new();

        public Pair(string codeA = "1234", string codeB = "1234")
        {
            A = new OnlinePartner("swsh", codeA, "PKForge", _wire.Enqueue, () => Now);
            B = new OnlinePartner("swsh", codeB, "POKELDN", _wire.Enqueue, () => Now);
        }

        /// <summary>Runs both for <paramref name="seconds"/>, delivering every event to both (each ignores its own).</summary>
        public void Run(double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.1)
            {
                Now += 0.1;
                A.Tick();
                B.Tick();
                while (_wire.TryDequeue(out var e))
                {
                    A.Receive(e);
                    B.Receive(e);
                }
            }
        }
    }

    [Fact]
    public void Partners_in_one_room_pair()
    {
        var pair = new Pair();
        pair.Run(4);
        Assert.Equal(PartnerState.Paired, pair.A.State);
        Assert.Equal(PartnerState.Paired, pair.B.State);
        Assert.Equal("POKELDN", pair.A.PeerName);
    }

    [Fact]
    public void Partners_with_different_codes_never_meet()
    {
        var pair = new Pair("1234", "9999");
        pair.Run(10);
        Assert.Equal(PartnerState.Searching, pair.A.State);
    }

    [Fact]
    public void An_offer_and_its_confirmation_cross_and_can_be_taken_back()
    {
        var pair = new Pair();
        pair.Run(4);
        pair.A.Offer([1, 2, 3]);
        pair.Run(1);
        Assert.Equal([1, 2, 3], pair.B.Theirs.Offer);
        Assert.False(pair.B.Theirs.Accepted);
        pair.A.Accept();
        pair.Run(1);
        Assert.True(pair.B.Theirs.Accepted);
        pair.A.Withdraw();
        pair.Run(1);
        Assert.Null(pair.B.Theirs.Offer);
        Assert.False(pair.B.Theirs.Accepted);
    }

    [Fact]
    public void The_same_Pokemon_offered_again_is_the_same_offer()
    {
        var pair = new Pair();
        pair.Run(4);
        pair.A.Offer([1, 2, 3]);
        pair.Run(1);
        var first = pair.B.Theirs.Offer;
        pair.A.Offer([1, 2, 3]);
        pair.Run(1);
        Assert.Same(first, pair.B.Theirs.Offer);
        pair.A.Offer([4]);
        pair.Run(1);
        Assert.Equal([4], pair.B.Theirs.Offer);
    }

    [Fact]
    public void An_offer_made_before_pairing_goes_once_paired()
    {
        var pair = new Pair();
        pair.A.Offer([9]);
        pair.Run(5);
        Assert.Equal([9], pair.B.Theirs.Offer);
    }

    [Fact]
    public void A_partner_leaving_after_an_offer_is_lost()
    {
        var pair = new Pair();
        pair.Run(4);
        pair.A.Offer([1]);
        pair.Run(1);
        pair.B.Close("done for today");
        pair.Run(1);
        Assert.Equal(PartnerState.Lost, pair.A.State);
        Assert.Contains("done for today", pair.A.Ended);
    }

    [Fact]
    public async Task The_relay_passes_events_between_a_WebSocket_client_and_this_side()
    {
        await using var relay = new LocalRelay();
        relay.Start();
        var published = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        relay.Published += e => published.TrySetResult(e);
        using var client = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(new Uri(relay.Url), timeout.Token);
        await SendAsync(client, """["REQ","pokeldn",{"kinds":[21059],"#t":["room"]}]""", timeout.Token);
        Assert.Equal("""["EOSE","pokeldn"]""", await ReceiveAsync(client, timeout.Token));

        // Ours to the client: only what its filter asks for.
        var secret = Schnorr.NewSecret();
        var pubkey = OnlineWire.Hex(Schnorr.PublicKey(secret));
        relay.Publish(OnlineWire.Event(secret, pubkey, 1, [["t", "other"]], "x"));
        relay.Publish(OnlineWire.Event(secret, pubkey, 1, [["t", "room"]], "y"));
        var delivered = JsonNode.Parse(await ReceiveAsync(client, timeout.Token))!.AsArray();
        Assert.Equal("EVENT", delivered[0]!.GetValue<string>());
        Assert.Equal("y", delivered[2]!["content"]!.GetValue<string>());

        // The client's to us, acknowledged.
        var theirs = OnlineWire.Event(secret, pubkey, 2, [["t", "room"]], "z");
        await SendAsync(client, $"[\"EVENT\",{theirs}]", timeout.Token);
        Assert.StartsWith("[\"OK\"", await ReceiveAsync(client, timeout.Token));
        Assert.Equal("z", JsonNode.Parse(await published.Task.WaitAsync(timeout.Token))!["content"]!.GetValue<string>());
    }

    [Fact]
    public void The_handshake_answer_is_RFC6455s() =>
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", LocalRelay.AcceptKey("dGhlIHNhbXBsZSBub25jZQ=="));

    private static Task SendAsync(ClientWebSocket client, string text, CancellationToken token) =>
        client.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);

    private static async Task<string> ReceiveAsync(ClientWebSocket client, CancellationToken token)
    {
        var buffer = new byte[16384];
        var result = await client.ReceiveAsync(buffer, token);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }
}
