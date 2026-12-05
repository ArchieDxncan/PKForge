using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;

namespace PKForge.Engine.Tests.GoogleDrive;

/// <summary>
/// Google's token endpoint and the parts of the Drive v3 API PKForge uses, in memory: files in folders
/// by id, queries in the forms PKForge sends, paging, uploads, the bin. Requests need the current
/// access token (<see cref="ValidToken"/>), so token refreshes can be tested too.
/// </summary>
internal sealed class FakeGoogle : HttpMessageHandler
{
    public sealed class Item
    {
        public required string Id { get; init; }
        public required string Name { get; set; }
        public required string Mime { get; init; }
        public required string Parent { get; init; }
        public byte[] Bytes { get; set; } = [];
        public DateTimeOffset Modified { get; set; }
        public bool Trashed { get; set; }
        public int MadeAt { get; init; }
        public int TrashedAt { get; set; }
    }

    public List<Item> Items { get; } = [];

    /// <summary>Drive's change feed: the id of every file made, changed or binned, in order.</summary>
    public List<string> Changes { get; } = [];
    public string ValidToken { get; set; } = "access-1";
    public int PageSize { get; set; } = 3;

    /// <summary>Like Drive's own listing, which lags behind changes: for this many requests after a file
    /// is made it is not listed, and after it is binned it still is. Reading by id is never behind.</summary>
    public int ListLag { get; set; }
    public int Requests { get; private set; }
    public int Unauthorized { get; private set; }

    /// <summary>Token endpoint state: the sign-in code it expects with its PKCE challenge, the refresh token it honours.</summary>
    public string? ExpectedCode { get; set; }
    public string? ExpectedChallenge { get; set; }
    public string RefreshToken { get; set; } = "refresh-1";
    public bool RefreshRevoked { get; set; }
    public int Refreshes { get; private set; }
    public List<string> Revoked { get; } = [];

    private int _next;
    private DateTimeOffset _clock = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private DateTimeOffset Tick() => _clock = _clock.AddSeconds(1);

    public Item Add(string name, string parent, string mime = "application/octet-stream", byte[]? bytes = null)
    {
        var item = new Item { Id = "id" + ++_next, Name = name, Mime = mime, Parent = parent, Bytes = bytes ?? [], Modified = Tick(), MadeAt = Requests };
        Items.Add(item);
        Changes.Add(item.Id);
        return item;
    }

    /// <summary>The live (not binned) file at a path below a folder id, or null.</summary>
    public Item? At(string root, string path)
    {
        var parent = root;
        var names = path.Split('/');
        for (var i = 0; i < names.Length; i++)
        {
            var last = i == names.Length - 1;
            var item = Items.FirstOrDefault(x => !x.Trashed && x.Parent == parent && x.Name == names[i] && (x.Mime == "application/vnd.google-apps.folder") != last);
            if (item is null) return null;
            if (last) return item;
            parent = item.Id;
        }
        return null;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        var uri = request.RequestUri!;
        if (uri.Host == "oauth2.googleapis.com") return await TokenAsync(request, uri, cancellationToken);
        if (request.Headers.Authorization?.Parameter != ValidToken)
        {
            Unauthorized++;
            return Json(HttpStatusCode.Unauthorized, new { error = new { message = "Invalid Credentials" } });
        }
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);
        if (request.Method == HttpMethod.Get && path == "/drive/v3/files") return List(query);
        if (request.Method == HttpMethod.Get && path == "/drive/v3/changes/startPageToken") return Json(HttpStatusCode.OK, new { startPageToken = Changes.Count.ToString() });
        if (request.Method == HttpMethod.Get && path == "/drive/v3/changes")
        {
            var from = int.Parse(query["pageToken"]!);
            return Json(HttpStatusCode.OK, new { newStartPageToken = Changes.Count.ToString(), changes = Changes.Skip(from).Select(id => new { fileId = id, file = new { name = Items.First(i => i.Id == id).Name } }) });
        }
        if (request.Method == HttpMethod.Get && path.StartsWith("/drive/v3/files/", StringComparison.Ordinal) && query["alt"] is null)
        {
            var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
            return Items.FirstOrDefault(x => x.Id == id) is { } meta
                ? Json(HttpStatusCode.OK, new { id = meta.Id, trashed = meta.Trashed })
                : Json(HttpStatusCode.NotFound, new { error = new { message = "File not found" } });
        }
        if (request.Method == HttpMethod.Get && path.StartsWith("/drive/v3/files/", StringComparison.Ordinal) && query["alt"] == "media")
        {
            var item = Find(path);
            return item is null ? Json(HttpStatusCode.NotFound, new { error = new { message = "File not found" } })
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(item.Bytes) };
        }
        if (request.Method == HttpMethod.Post && path == "/drive/v3/files")
        {
            var meta = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var made = Add((string)meta["name"]!, (string)meta["parents"]![0]!, (string?)meta["mimeType"] ?? "application/octet-stream");
            return Json(HttpStatusCode.OK, new { id = made.Id });
        }
        if (request.Method == HttpMethod.Post && path == "/upload/drive/v3/files" && query["uploadType"] == "multipart")
        {
            var parts = ((MultipartContent)request.Content!).ToList();
            var meta = JsonNode.Parse(await parts[0].ReadAsStringAsync(cancellationToken))!;
            var made = Add((string)meta["name"]!, (string)meta["parents"]![0]!, bytes: await parts[1].ReadAsByteArrayAsync(cancellationToken));
            return Json(HttpStatusCode.OK, new { id = made.Id });
        }
        if (request.Method == HttpMethod.Patch && path.StartsWith("/upload/drive/v3/files/", StringComparison.Ordinal))
        {
            if (Find(path) is not { } item) return Json(HttpStatusCode.NotFound, new { error = new { message = "File not found" } });
            item.Bytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            item.Modified = Tick();
            Changes.Add(item.Id);
            return Json(HttpStatusCode.OK, new { id = item.Id });
        }
        if (request.Method == HttpMethod.Patch && path.StartsWith("/drive/v3/files/", StringComparison.Ordinal))
        {
            if (Find(path) is not { } item) return Json(HttpStatusCode.NotFound, new { error = new { message = "File not found" } });
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            if ((bool?)body["trashed"] == true) { item.Trashed = true; item.TrashedAt = Requests; }
            item.Modified = Tick();
            Changes.Add(item.Id);
            return Json(HttpStatusCode.OK, new { id = item.Id });
        }
        return Json(HttpStatusCode.BadRequest, new { error = new { message = $"Fake Drive does not know {request.Method} {path}" } });
    }

    private Item? Find(string path)
    {
        var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
        return Items.FirstOrDefault(x => x.Id == id && !x.Trashed);
    }

    /// <summary>The query forms PKForge sends: clauses joined by " and ".</summary>
    private HttpResponseMessage List(System.Collections.Specialized.NameValueCollection query)
    {
        var lagging = Requests - ListLag;
        IEnumerable<Item> found = Items.Where(x => ListLag == 0 || x.MadeAt <= lagging);
        foreach (var clause in Clauses(query["q"]!))
        {
            if (clause == "trashed = false") found = found.Where(x => !x.Trashed || (ListLag > 0 && x.TrashedAt > lagging));
            else if (clause.StartsWith("name = ", StringComparison.Ordinal)) { var v = Quoted(clause[7..]); found = found.Where(x => x.Name == v); }
            else if (clause.StartsWith("mimeType = ", StringComparison.Ordinal)) { var v = Quoted(clause[11..]); found = found.Where(x => x.Mime == v); }
            else if (clause.StartsWith("mimeType != ", StringComparison.Ordinal)) { var v = Quoted(clause[12..]); found = found.Where(x => x.Mime != v); }
            else if (clause.EndsWith(" in parents", StringComparison.Ordinal)) { var v = Quoted(clause[..^11]); found = found.Where(x => x.Parent == v); }
            else throw new InvalidOperationException("Fake Drive cannot read the clause " + clause);
        }
        var all = found.ToList();
        var start = int.TryParse(query["pageToken"], out var p) ? p : 0;
        var page = all.Skip(start).Take(PageSize).Select(x => new
        {
            id = x.Id, name = x.Name, mimeType = x.Mime,
            size = x.Mime == "application/vnd.google-apps.folder" ? null : x.Bytes.Length.ToString(),
            modifiedTime = x.Modified.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        }).ToList();
        var next = start + PageSize < all.Count ? (start + PageSize).ToString() : null;
        return Json(HttpStatusCode.OK, new { nextPageToken = next, files = page });
    }

    private static IEnumerable<string> Clauses(string q)
    {
        // Split on " and " outside quotes.
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < q.Length; i++)
        {
            var c = q[i];
            if (c == '\\' && quoted && i + 1 < q.Length) { current.Append(c).Append(q[++i]); continue; }
            if (c == '\'') quoted = !quoted;
            if (!quoted && string.CompareOrdinal(q, i, " and ", 0, 5) == 0) { parts.Add(current.ToString()); current.Clear(); i += 4; continue; }
            current.Append(c);
        }
        parts.Add(current.ToString());
        return parts.Select(p => p.Trim());
    }

    private static string Quoted(string text)
    {
        text = text.Trim();
        var inner = text[1..^1];
        var result = new StringBuilder();
        for (var i = 0; i < inner.Length; i++) result.Append(inner[i] == '\\' && i + 1 < inner.Length ? inner[++i] : inner[i]);
        return result.ToString();
    }

    private async Task<HttpResponseMessage> TokenAsync(HttpRequestMessage request, Uri uri, CancellationToken cancellationToken)
    {
        var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
        if (uri.AbsolutePath == "/revoke")
        {
            Revoked.Add(form["token"]!);
            return Json(HttpStatusCode.OK, new { });
        }
        if (form["client_id"] != "client-1") return Json(HttpStatusCode.Unauthorized, new { error = "invalid_client" });
        if (form["grant_type"] == "authorization_code")
        {
            if (form["code"] != ExpectedCode || Infrastructure.GoogleDrive.Pkce.Challenge(form["code_verifier"]!) != ExpectedChallenge)
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant", error_description = "Bad code or verifier." });
            var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"email\":\"trainer@example.com\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return Json(HttpStatusCode.OK, new { access_token = ValidToken, expires_in = 3599, refresh_token = RefreshToken, id_token = $"e30.{payload}.sig" });
        }
        if (form["grant_type"] == "refresh_token")
        {
            if (RefreshRevoked || form["refresh_token"] != RefreshToken)
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant", error_description = "Token has been expired or revoked." });
            Refreshes++;
            ValidToken = "access-" + (Refreshes + 1);
            return Json(HttpStatusCode.OK, new { access_token = ValidToken, expires_in = 3599 });
        }
        return Json(HttpStatusCode.BadRequest, new { error = "unsupported_grant_type" });
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}
