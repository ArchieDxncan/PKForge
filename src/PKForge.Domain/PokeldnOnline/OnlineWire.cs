using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PKForge.Domain.PokeldnOnline;

/// <summary>
/// What crosses between pokeldn's online partners (pokeldn docs/online.md; pokeldn/online/link.py, protocol 1),
/// as facts of the interface: the room both join, its key, the sealed messages and the Nostr events that carry
/// them. PKForge speaks it to a pokeldn host started with <c>--online</c>, through a relay on this PC.
/// </summary>
public static class OnlineWire
{
    public const int Protocol = 1;

    /// <summary>The Nostr event kind: ephemeral, so relays pass it on and keep nothing.</summary>
    public const int Kind = 21059;

    /// <summary>The largest event content a partner reads.</summary>
    public const int EventLimit = 8192;

    /// <summary>JSON as Python's <c>json.dumps(separators=(",", ":"), ensure_ascii=False)</c> writes it: an event's
    /// id is the hash of this text, so both sides must write the same bytes.</summary>
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };

    /// <summary>The room everyone trading <paramref name="game"/> with <paramref name="code"/> joins: 64 hex digits.</summary>
    public static string Room(string game, string code) =>
        Hex(SHA256.HashData(Encoding.UTF8.GetBytes($"pokeldn online {Protocol}|{game}|{(code.Length == 0 ? "open" : code)}")));

    /// <summary>The key every message in the room is sealed with.</summary>
    public static byte[] RoomKey(string room) => SHA256.HashData([.. "pokeldn room key|"u8, .. Convert.FromHexString(room)]);

    /// <summary>The key only two paired partners hold: their X25519 secret over both ends' keys, in order.</summary>
    public static byte[] PairKey(string room, string mySigning, string myX, string peerSigning, string peerX, byte[] shared)
    {
        string[] ends = [$"{mySigning}:{myX}", $"{peerSigning}:{peerX}"];
        Array.Sort(ends, StringComparer.Ordinal);
        return SHA256.HashData([.. "pokeldn pair|"u8, .. Encoding.UTF8.GetBytes(room), .. "|"u8, .. Encoding.UTF8.GetBytes(string.Join("|", ends)), .. shared]);
    }

    /// <summary>A JSON object sealed with AES-256-GCM: base64 of nonce (12) ‖ ciphertext ‖ tag (16).</summary>
    public static string Seal(byte[] key, JsonObject payload)
    {
        var plain = Encoding.UTF8.GetBytes(payload.ToJsonString(Compact));
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        return Convert.ToBase64String([.. nonce, .. cipher, .. tag]);
    }

    /// <summary>The object <see cref="Seal"/> made, or null for anything else: a wrong key, a bad tag, not an object.</summary>
    public static JsonObject? Open(byte[] key, string? content)
    {
        if (content is null || content.Length > EventLimit) return null;
        try
        {
            var raw = Convert.FromBase64String(content);
            if (raw.Length < 28) return null;
            var plain = new byte[raw.Length - 28];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(raw.AsSpan(0, 12), raw.AsSpan(12, plain.Length), raw.AsSpan(raw.Length - 16), plain);
            return JsonNode.Parse(plain) as JsonObject;
        }
        catch (Exception error) when (error is FormatException or CryptographicException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A signed Nostr event (NIP-01), as JSON text: its id is the SHA-256 of
    /// <c>[0, pubkey, created_at, kind, tags, content]</c> and its signature is BIP-340 over that id.</summary>
    public static string Event(byte[] secret, string pubkey, long createdAt, IReadOnlyList<string[]> tags, string content)
    {
        var tagArray = new JsonArray([.. tags.Select(t => (JsonNode)new JsonArray([.. t.Select(v => (JsonNode)JsonValue.Create(v)!)]))]);
        var serial = new JsonArray(0, pubkey, createdAt, Kind, tagArray.DeepClone(), content).ToJsonString(Compact);
        var id = SHA256.HashData(Encoding.UTF8.GetBytes(serial));
        var signed = new JsonObject
        {
            ["id"] = Hex(id),
            ["pubkey"] = pubkey,
            ["created_at"] = createdAt,
            ["kind"] = Kind,
            ["tags"] = tagArray,
            ["content"] = content,
            ["sig"] = Hex(Schnorr.Sign(secret, id)),
        };
        return signed.ToJsonString(Compact);
    }

    /// <summary>Whether <paramref name="e"/>'s id is the hash of its fields (its signature is the relay's business:
    /// on this PC's own relay only pokeldn and PKForge publish).</summary>
    public static bool IdMatches(JsonObject e)
    {
        try
        {
            var serial = new JsonArray(0, e["pubkey"]!.GetValue<string>(), e["created_at"]!.GetValue<long>(), e["kind"]!.GetValue<int>(),
                e["tags"]!.DeepClone(), e["content"]!.GetValue<string>()).ToJsonString(Compact);
            return Hex(SHA256.HashData(Encoding.UTF8.GetBytes(serial))) == e["id"]?.GetValue<string>();
        }
        catch (Exception error) when (error is InvalidOperationException or NullReferenceException or FormatException)
        {
            return false;
        }
    }

    public static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>64 lowercase hex digits, as a key is written.</summary>
    public static bool IsHexKey(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>Short printable text, as a name or a reason must be.</summary>
    public static bool IsText(string? value, int limit) => value is not null && value.Length <= limit && value.All(c => c >= ' ' && c != '\u007f');
}
