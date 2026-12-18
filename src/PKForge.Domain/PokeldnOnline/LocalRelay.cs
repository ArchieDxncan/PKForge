using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PKForge.Domain.PokeldnOnline;

/// <summary>
/// A Nostr relay (NIP-01) on this PC only, for one trade: pokeldn, started with <c>POKELDN_RELAYS</c> set to
/// <see cref="Url"/>, connects to it over WebSocket, and PKForge's own partner is wired in directly
/// (<see cref="Published"/>, <see cref="Publish"/>). It keeps nothing: an event goes to whoever is subscribed when
/// it arrives, as relays treat the ephemeral kind the trade uses. Listens on the loopback address only.
/// </summary>
public sealed class LocalRelay : IAsyncDisposable
{
    private const int MessageLimit = 64 * 1024;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Client> _clients = [];
    private readonly object _gate = new();
    private Task? _accepting;

    /// <summary>Every event a connected client published (JSON text), on a socket's thread.</summary>
    public event Action<string>? Published;

    /// <summary>A note for the log: a client came or went, or sent what a relay refuses.</summary>
    public event Action<string>? Note;

    public string Url => $"ws://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    public int Clients
    {
        get { lock (_gate) return _clients.Count; }
    }

    public void Start()
    {
        _listener.Start();
        _accepting = AcceptAsync(_stop.Token);
    }

    /// <summary>An event from this side (JSON text) to every client subscribed to it.</summary>
    public void Publish(string eventJson)
    {
        if (JsonNode.Parse(eventJson) is not JsonObject e) return;
        Deliver(null, e, eventJson);
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(token); }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = ServeAsync(tcp, token);
        }
    }

    private async Task ServeAsync(TcpClient tcp, CancellationToken token)
    {
        Client? client = null;
        try
        {
            using (tcp)
            {
                var stream = tcp.GetStream();
                if (await HandshakeAsync(stream, token) is not true) return;
                using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(20) });
                client = new Client(socket);
                lock (_gate) _clients.Add(client);
                Note?.Invoke("A client connected to the relay.");
                await ReadAsync(client, token);
            }
        }
        catch (Exception error) when (error is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (client is not null)
            {
                lock (_gate) _clients.Remove(client);
                Note?.Invoke("A client left the relay.");
            }
        }
    }

    /// <summary>Reads the HTTP upgrade request and answers it (RFC 6455 §4.2); false for anything else.</summary>
    private static async Task<bool> HandshakeAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[8192];
        var length = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), token);
            if (read == 0) return false;
            length += read;
            if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
            if (length == buffer.Length) return false;
        }
        var request = Encoding.ASCII.GetString(buffer, 0, length);
        var key = request.Split("\r\n").Select(line => line.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[1].Trim()).FirstOrDefault();
        if (key is null)
        {
            await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), token);
            return false;
        }
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
            + $"Sec-WebSocket-Accept: {AcceptKey(key)}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token);
        return true;
    }

#pragma warning disable CA5350 // RFC 6455 fixes SHA-1 for the WebSocket handshake; it protects nothing.
    public static string AcceptKey(string key) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350

    private async Task ReadAsync(Client client, CancellationToken token)
    {
        var buffer = new byte[MessageLimit];
        while (client.Socket.State == WebSocketState.Open)
        {
            var length = 0;
            WebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length) return;
                result = await client.Socket.ReceiveAsync(buffer.AsMemory(length), token) switch { var r => new WebSocketReceiveResult(r.Count, r.MessageType, r.EndOfMessage) };
                if (result.MessageType == WebSocketMessageType.Close) return;
                length += result.Count;
            }
            while (!result.EndOfMessage);
            if (result.MessageType != WebSocketMessageType.Text) continue;
            await OnMessageAsync(client, Encoding.UTF8.GetString(buffer, 0, length), token);
        }
    }

    private async Task OnMessageAsync(Client client, string text, CancellationToken token)
    {
        JsonArray? message;
        try { message = JsonNode.Parse(text) as JsonArray; }
        catch (JsonException) { return; }
        if (message is null || message.Count == 0 || message[0]?.GetValueKind() != JsonValueKind.String) return;
        switch (message[0]!.GetValue<string>())
        {
            case "EVENT" when message.Count >= 2 && message[1] is JsonObject e:
                var id = e["id"]?.GetValueKind() == JsonValueKind.String ? e["id"]!.GetValue<string>() : "";
                await client.SendAsync(new JsonArray("OK", id, true, "").ToJsonString(), token);
                var raw = e.ToJsonString();
                Deliver(client, e, raw);
                Published?.Invoke(raw);
                break;
            case "REQ" when message.Count >= 2 && message[1]?.GetValueKind() == JsonValueKind.String:
                var subscription = message[1]!.GetValue<string>();
                lock (client.Subscriptions) client.Subscriptions[subscription] = [.. message.Skip(2).OfType<JsonObject>()];
                await client.SendAsync(new JsonArray("EOSE", subscription).ToJsonString(), token);
                break;
            case "CLOSE" when message.Count >= 2 && message[1]?.GetValueKind() == JsonValueKind.String:
                lock (client.Subscriptions) client.Subscriptions.Remove(message[1]!.GetValue<string>());
                break;
            default:
                Note?.Invoke($"The relay ignored a message: {(text.Length > 80 ? text[..80] : text)}");
                break;
        }
    }

    /// <summary>Sends <paramref name="e"/> to every client but <paramref name="from"/> with a subscription it matches.</summary>
    private void Deliver(Client? from, JsonObject e, string raw)
    {
        List<Client> clients;
        lock (_gate) clients = [.. _clients];
        foreach (var client in clients)
        {
            if (client == from) continue;
            List<string> matching;
            lock (client.Subscriptions)
                matching = [.. client.Subscriptions.Where(s => s.Value.Any(f => Matches(f, e))).Select(s => s.Key)];
            foreach (var subscription in matching)
                _ = client.SendAsync($"[\"EVENT\",{JsonSerializer.Serialize(subscription)},{raw}]", _stop.Token);
        }
    }

    /// <summary>Whether event <paramref name="e"/> passes filter <paramref name="f"/> (NIP-01: ids, authors, kinds,
    /// <c>#x</c> tags, since, until; every field given must match).</summary>
    internal static bool Matches(JsonObject f, JsonObject e)
    {
        foreach (var (name, value) in f)
        {
            switch (name)
            {
                case "ids": if (!In(value, e["id"])) return false; break;
                case "authors": if (!In(value, e["pubkey"])) return false; break;
                case "kinds": if (!In(value, e["kind"])) return false; break;
                case "since": if (Number(e["created_at"]) < Number(value)) return false; break;
                case "until": if (Number(e["created_at"]) > Number(value)) return false; break;
                case "limit": break;
                default:
                    if (name.Length == 2 && name[0] == '#')
                    {
                        var wanted = (value as JsonArray)?.Select(v => v?.ToJsonString()).ToHashSet() ?? [];
                        var tags = (e["tags"] as JsonArray)?.OfType<JsonArray>() ?? [];
                        if (!tags.Any(t => t.Count >= 2 && t[0]?.ToJsonString() == JsonSerializer.Serialize(name[1..]) && wanted.Contains(t[1]?.ToJsonString())))
                            return false;
                    }
                    break;
            }
        }
        return true;
    }

    private static bool In(JsonNode? list, JsonNode? value) =>
        list is JsonArray array && value is not null && array.Any(v => v?.ToJsonString() == value.ToJsonString());

    private static double Number(JsonNode? value) =>
        value?.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>() : double.NaN;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        List<Client> clients;
        lock (_gate) clients = [.. _clients];
        foreach (var client in clients) client.Socket.Abort();
        if (_accepting is not null) await _accepting;
        _stop.Dispose();
    }

    private sealed class Client(WebSocket socket)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);

        public WebSocket Socket { get; } = socket;

        public Dictionary<string, List<JsonObject>> Subscriptions { get; } = [];

        public async Task SendAsync(string text, CancellationToken token)
        {
            await _sending.WaitAsync(token);
            try
            {
                if (Socket.State == WebSocketState.Open)
                    await Socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);
            }
            catch (Exception error) when (error is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}
