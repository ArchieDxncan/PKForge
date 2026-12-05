using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PKForge.Infrastructure.GoogleDrive;

/// <summary>PKForge's Google OAuth client (a "Desktop app" client of the player's Google Cloud project).
/// For an installed app the secret is not secret: Google says so, and PKCE is what protects the sign-in.</summary>
public sealed record GoogleOAuthClient(
    [property: JsonPropertyName("client_id")] string ClientId,
    [property: JsonPropertyName("client_secret")] string? ClientSecret)
{
    /// <summary>The client from a google-oauth.json: PKForge's own form, or the "installed" file Google's console downloads.</summary>
    public static GoogleOAuthClient? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("installed", out var installed)) root = installed;
            var id = root.TryGetProperty("client_id", out var idValue) ? idValue.GetString() : null;
            var secret = root.TryGetProperty("client_secret", out var secretValue) ? secretValue.GetString() : null;
            return string.IsNullOrWhiteSpace(id) ? null : new GoogleOAuthClient(id.Trim(), string.IsNullOrWhiteSpace(secret) ? null : secret.Trim());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Where the refresh token lives between launches (on Windows, encrypted for the user).</summary>
public interface IGoogleTokenStore
{
    GoogleAccount? Load();

    void Save(GoogleAccount account);

    void Clear();
}

/// <summary>A signed-in Google account: who it is, and the refresh token that keeps it signed in.</summary>
public sealed record GoogleAccount(string RefreshToken, string? Email);

/// <summary>A token endpoint answer.</summary>
public sealed record GoogleTokens(string AccessToken, DateTimeOffset ExpiresUtc, string? RefreshToken, string? Email);

/// <summary>Why Google refused a sign-in or a request, in plain words.</summary>
public sealed class GoogleAuthException(string message, bool signedOut = false) : Exception(message)
{
    /// <summary>The refresh token no longer works (revoked, expired): the player has to sign in again.</summary>
    public bool SignedOut { get; } = signedOut;
}

/// <summary>
/// Signing in to Google for Drive, the way Google asks installed apps to: the system browser, a
/// loopback redirect to 127.0.0.1 and PKCE. Asks only for <c>drive.file</c> (PKForge sees only the
/// files it made) and the account's email address, to show who is signed in. Access tokens are
/// kept in memory and refreshed before they run out; the refresh token is kept by the store.
/// </summary>
public sealed class GoogleAuth(GoogleOAuthClient client, IGoogleTokenStore store, HttpClient http)
{
    public const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";
    private const string Scopes = "openid email " + DriveFileScope;
    internal static Uri AuthEndpoint = new("https://accounts.google.com/o/oauth2/v2/auth");
    internal static Uri TokenEndpoint = new("https://oauth2.googleapis.com/token");
    internal static Uri RevokeEndpoint = new("https://oauth2.googleapis.com/revoke");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private GoogleTokens? _access;

    /// <summary>The account signed in, or null.</summary>
    public GoogleAccount? Account => store.Load();

    public bool IsSignedIn => Account is not null;

    /// <summary>
    /// Signs in: opens <paramref name="openBrowser"/> at Google's page and waits for its answer on a
    /// loopback port. Throws <see cref="GoogleAuthException"/> when Google or the player refused, and
    /// <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> stops the wait.
    /// </summary>
    public async Task<GoogleAccount> SignInAsync(Func<Uri, Task> openBrowser, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openBrowser);
        var (verifier, challenge) = Pkce.Create();
        var state = Pkce.Random(16);
        using var receiver = LoopbackReceiver.Start();
        await openBrowser(AuthorizationUri(receiver.RedirectUri, challenge, state)).ConfigureAwait(false);
        var answer = await receiver.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (answer.State != state) throw new GoogleAuthException("The sign-in answer did not match this sign-in. Try again.");
        if (answer.Error is { } error)
            throw new GoogleAuthException(error == "access_denied" ? "Google sign-in was cancelled." : $"Google refused the sign-in ({error}).");
        if (answer.Code is not { Length: > 0 } code) throw new GoogleAuthException("Google sent no sign-in code. Try again.");

        var tokens = await TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = receiver.RedirectUri.ToString(),
        }, cancellationToken).ConfigureAwait(false);
        if (tokens.RefreshToken is not { Length: > 0 } refresh)
            throw new GoogleAuthException("Google gave no lasting sign-in. Remove PKForge from your Google account's third-party access and try again.");
        var account = new GoogleAccount(refresh, tokens.Email);
        store.Save(account);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        _access = tokens;
        _gate.Release();
        return account;
    }

    /// <summary>Google's sign-in page for this client.</summary>
    public Uri AuthorizationUri(Uri redirect, string challenge, string state) => new(AuthEndpoint + "?" + Form(new Dictionary<string, string>
    {
        ["client_id"] = client.ClientId,
        ["redirect_uri"] = redirect.ToString(),
        ["response_type"] = "code",
        ["scope"] = Scopes,
        ["code_challenge"] = challenge,
        ["code_challenge_method"] = "S256",
        ["access_type"] = "offline",
        // Always asks, so Google always returns a refresh token (it only does on consent).
        ["prompt"] = "consent",
        ["state"] = state,
    }));

    /// <summary>A current access token, refreshed when it is about to run out or when <paramref name="forceRefresh"/>
    /// (a request was turned away with 401).</summary>
    public async Task<string> AccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _access is { } current && current.ExpiresUtc > DateTimeOffset.UtcNow.AddMinutes(1)) return current.AccessToken;
            var account = store.Load() ?? throw new GoogleAuthException("Not signed in to Google.", signedOut: true);
            GoogleTokens fresh;
            try
            {
                fresh = await TokenAsync(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = account.RefreshToken,
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (GoogleAuthException error) when (error.Message.Contains("invalid_grant", StringComparison.Ordinal))
            {
                // Revoked, or unused for too long: only signing in again brings it back.
                store.Clear();
                _access = null;
                throw new GoogleAuthException("Google signed PKForge out. Sign in again.", signedOut: true);
            }
            _access = fresh;
            return fresh.AccessToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Signs out here and asks Google to forget the grant (best effort: offline, it is only forgotten here).</summary>
    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        var account = store.Load();
        store.Clear();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        _access = null;
        _gate.Release();
        if (account is null) return;
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = account.RefreshToken });
            using var _ = await http.PostAsync(RevokeEndpoint, content, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException) { /* offline: the grant stays listed in the Google account until removed there */ }
    }

    private async Task<GoogleTokens> TokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        form["client_id"] = client.ClientId;
        if (client.ClientSecret is { } secret) form["client_secret"] = secret;
        using var content = new FormUrlEncodedContent(form);
        using var response = await http.PostAsync(TokenEndpoint, content, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        TokenAnswer? answer;
        try { answer = JsonSerializer.Deserialize<TokenAnswer>(body); }
        catch (JsonException) { answer = null; }
        if (!response.IsSuccessStatusCode || answer?.AccessToken is not { Length: > 0 } access)
        {
            var reason = answer?.Error is { } error ? $"{error}{(answer.ErrorDescription is { } d ? ": " + d : "")}" : $"HTTP {(int)response.StatusCode}";
            throw new GoogleAuthException($"Google sign-in failed ({reason}).");
        }
        return new GoogleTokens(access, DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, answer.ExpiresIn)), answer.RefreshToken, EmailOf(answer.IdToken));
    }

    /// <summary>The email in an ID token's payload. Shown only, never trusted for anything: it came over TLS from Google.</summary>
    internal static string? EmailOf(string? idToken)
    {
        var parts = idToken?.Split('.');
        if (parts is not { Length: 3 }) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            return document.RootElement.TryGetProperty("email", out var email) ? email.GetString() : null;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            return null;
        }
    }

    private static string Form(Dictionary<string, string> values) =>
        string.Join('&', values.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

    internal sealed class TokenAnswer
    {
        [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
        [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
        [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
        [JsonPropertyName("id_token")] public string? IdToken { get; set; }
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("error_description")] public string? ErrorDescription { get; set; }
    }
}

/// <summary>PKCE (RFC 7636): a random verifier and its S256 challenge.</summary>
public static class Pkce
{
    public static (string Verifier, string Challenge) Create()
    {
        var verifier = Random(32);
        return (verifier, Challenge(verifier));
    }

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Google's answer to a sign-in, caught on a loopback port: a small TCP listener on 127.0.0.1 that
/// reads the one redirect request, answers it with a page saying to go back to PKForge, and stops.
/// (A TCP listener needs no URL reservation, which an HTTP listener can on Windows.)
/// </summary>
public sealed class LoopbackReceiver : IDisposable
{
    private readonly TcpListener _listener;

    private LoopbackReceiver(TcpListener listener)
    {
        _listener = listener;
        RedirectUri = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
    }

    public Uri RedirectUri { get; }

    public sealed record Answer(string? Code, string? State, string? Error);

    public static LoopbackReceiver Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new LoopbackReceiver(listener);
    }

    /// <summary>The first request that carries an answer; other requests (a favicon) are answered and skipped.</summary>
    public async Task<Answer> WaitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            using var socket = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            await using var stream = socket.GetStream();
            var line = await ReadRequestLineAsync(stream, cancellationToken).ConfigureAwait(false);
            var target = line?.Split(' ') is { Length: >= 2 } parts ? parts[1] : "";
            var query = Query(target);
            var answered = query.ContainsKey("code") || query.ContainsKey("error");
            var page = answered
                ? "<!doctype html><meta charset=utf-8><title>PKForge</title><body style=\"font-family:sans-serif;padding:2em\"><h2>Signed in</h2><p>You can close this tab and go back to PKForge.</p></body>"
                : "<!doctype html><title>PKForge</title>";
            var body = Encoding.UTF8.GetBytes(page);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {(answered ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            if (answered) return new Answer(query.GetValueOrDefault("code"), query.GetValueOrDefault("state"), query.GetValueOrDefault("error"));
        }
    }

    private static async Task<string?> ReadRequestLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        // The whole head is read (up to a limit) so the browser never sees its request cut off.
        var buffer = new byte[16 * 1024];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
            if (buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var text = Encoding.ASCII.GetString(buffer, 0, read);
        var end = text.IndexOf("\r\n", StringComparison.Ordinal);
        return end < 0 ? (text.Length > 0 ? text : null) : text[..end];
    }

    private static Dictionary<string, string> Query(string target)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var at = target.IndexOf('?');
        if (at < 0) return result;
        foreach (var pair in target[(at + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((equals < 0 ? pair : pair[..equals]).Replace('+', ' '));
            var value = equals < 0 ? "" : Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '));
            result.TryAdd(key, value);
        }
        return result;
    }

    public void Dispose() => _listener.Stop();
}
