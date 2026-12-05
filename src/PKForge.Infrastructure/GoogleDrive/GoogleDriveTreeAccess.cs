using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PKForge.Domain;

namespace PKForge.Infrastructure.GoogleDrive;

/// <summary>
/// A folder in Google Drive as a folder tree (<see cref="IFolderTreeAccess"/>), so the PKForge folder
/// mirror can sync with Drive as it does with a folder on the device. The tree id is the Drive id of
/// the top folder (<see cref="EnsureFolderAsync"/> finds or makes "PKForge" in My Drive); paths are
/// relative to it, with "/" between names. With the <c>drive.file</c> scope PKForge sees only what it
/// made, so the player's other files are out of reach. A deleted file goes to Drive's bin, never
/// straight away. Plain REST over <see cref="HttpClient"/>, no Google library.
/// </summary>
public sealed class GoogleDriveTreeAccess(HttpClient http, Func<bool, CancellationToken, Task<string>> accessToken) : IFolderTreeAccess
{
    public const string FolderMime = "application/vnd.google-apps.folder";
    internal static Uri Api = new("https://www.googleapis.com/");
    private const string FileFields = "id,name,mimeType,size,modifiedTime";

    /// <summary>Folder ids by tree and path ("" is the top folder), learnt while listing and writing.</summary>
    private readonly Dictionary<(string Tree, string Path), string> _folders = [];
    private readonly Dictionary<(string Tree, string Path), string> _files = [];
    private readonly Lock _cache = new();

    /// <summary>
    /// Drive's listing lags a little behind changes: a file or folder just made can be missing from it,
    /// and one just binned can still be in it. What this access itself made and binned lately is
    /// remembered, so a missing folder is never made twice and a binned file never comes back as new.
    /// Keep one access per account for that to hold across syncs.
    /// </summary>
    private static readonly TimeSpan Settling = TimeSpan.FromMinutes(10);
    private readonly Dictionary<(string Tree, string Path), (string Id, bool Folder, long Size, DateTimeOffset At)> _made = [];
    private readonly Dictionary<string, DateTimeOffset> _binned = [];
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    public GoogleDriveTreeAccess(HttpClient http, GoogleAuth auth)
        : this(http, (force, token) => auth.AccessTokenAsync(force, token)) { }

    /// <summary>The id of the folder called <paramref name="name"/> at the top of My Drive that PKForge made, made now if there
    /// is none. <paramref name="known"/>, the id found last time, is kept while it is still there and not binned.</summary>
    public async Task<string> EnsureFolderAsync(string name = "PKForge", CancellationToken cancellationToken = default, string? known = null)
    {
        if (known is not null && await IsLiveAsync(known, cancellationToken).ConfigureAwait(false)) return known;
        var found = await ListAsync($"name = '{Escape(name)}' and mimeType = '{FolderMime}' and 'root' in parents and trashed = false", cancellationToken).ConfigureAwait(false);
        if (found.Where(f => !Binned(f.Id)).OrderBy(f => f.ModifiedTime).FirstOrDefault() is { Id: { } id }) return id;
        lock (_cache)
            if (_made.TryGetValue(("root", name), out var made) && Clock() - made.At < Settling) return made.Id; // made a moment ago, not listed yet
        var created = await CreateFolderAsync(name, "root", cancellationToken).ConfigureAwait(false);
        lock (_cache) _made[("root", name)] = (created, true, 0, Clock());
        return created;
    }

    /// <summary>Whether the file or folder <paramref name="id"/> is still there and not in the bin.</summary>
    private async Task<bool> IsLiveAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, new Uri(Api, $"drive/v3/files/{Uri.EscapeDataString(id)}?fields=id,trashed")), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        return !(document.RootElement.TryGetProperty("trashed", out var trashed) && trashed.ValueKind == JsonValueKind.True);
    }

    private bool Binned(string? id)
    {
        if (id is null) return false;
        lock (_cache) return _binned.TryGetValue(id, out var at) && Clock() - at < Settling;
    }

    public async ValueTask<IReadOnlyList<FolderEntry>> ListTreeAsync(string treeId, CancellationToken cancellationToken = default)
    {
        var entries = new List<FolderEntry>();
        var files = new Dictionary<(string, string), string>();
        var folders = new Dictionary<(string, string), string> { [(treeId, "")] = treeId };
        var listedFolders = new HashSet<string>(StringComparer.Ordinal) { treeId };
        var older = new List<string>(); // second copies of one path: binned below
        var pending = new Queue<(string Id, string Path)>();
        pending.Enqueue((treeId, ""));
        while (pending.Count > 0)
        {
            var (folderId, folderPath) = pending.Dequeue();
            foreach (var item in await ListAsync($"'{Escape(folderId)}' in parents and trashed = false", cancellationToken).ConfigureAwait(false))
            {
                if (item.Id is null || string.IsNullOrEmpty(item.Name) || Binned(item.Id)) continue; // binned a moment ago, still listed
                var path = folderPath.Length == 0 ? item.Name : folderPath + "/" + item.Name;
                if (item.MimeType == FolderMime)
                {
                    // Two folders of one name (made twice while Drive's listing lagged): both are read, the
                    // first takes new files.
                    folders.TryAdd((treeId, path), item.Id);
                    if (listedFolders.Add(item.Id)) pending.Enqueue((item.Id, path));
                    continue;
                }
                // Google Docs and other Drive-only kinds have no bytes to sync.
                if (item.MimeType?.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal) == true) continue;
                // Two files of one name (Drive allows it): the newest stands for the path, the other is a stray copy.
                if (files.TryGetValue((treeId, path), out var first))
                {
                    var kept = entries.First(e => e.Path == path);
                    if (kept.Modified >= item.ModifiedTime) { older.Add(item.Id); continue; }
                    older.Add(first);
                }
                entries.RemoveAll(e => e.Path == path);
                files[(treeId, path)] = item.Id;
                entries.Add(new FolderEntry(path, item.Size ?? 0, item.ModifiedTime));
            }
        }

        // What this access made a moment ago and the listing does not show yet still counts.
        lock (_cache)
        {
            foreach (var ((tree, path), made) in _made.ToList())
            {
                if (tree != treeId) continue;
                if (Clock() - made.At >= Settling) { _made.Remove((tree, path)); continue; }
                if (made.Folder) folders.TryAdd((treeId, path), made.Id);
                else if (files.TryAdd((treeId, path), made.Id)) entries.Add(new FolderEntry(path, made.Size, made.At));
            }
        }
        foreach (var stray in older)
        {
            using var binned = await SendAsync(() => Trash(stray), cancellationToken).ConfigureAwait(false);
            if (binned.IsSuccessStatusCode) lock (_cache) _binned[stray] = Clock();
        }
        lock (_cache)
        {
            foreach (var key in _files.Keys.Where(k => k.Tree == treeId).ToList()) _files.Remove(key);
            foreach (var key in _folders.Keys.Where(k => k.Tree == treeId).ToList()) _folders.Remove(key);
            foreach (var (key, id) in files) _files[key] = id;
            foreach (var (key, id) in folders) _folders[key] = id;
        }
        return entries;
    }

    public async ValueTask<byte[]> ReadAsync(string treeId, string path, CancellationToken cancellationToken = default)
    {
        var id = await FileIdAsync(treeId, Normal(path), cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"{path} is not in the Drive folder.");
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, new Uri(Api, $"drive/v3/files/{Uri.EscapeDataString(id)}?alt=media")), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            Forget(treeId, Normal(path));
            throw new FileNotFoundException($"{path} is not in the Drive folder.");
        }
        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask WriteAsync(string treeId, string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        path = Normal(path);
        var data = bytes.ToArray();
        if (await FileIdAsync(treeId, path, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            using var updated = await SendAsync(() => new HttpRequestMessage(HttpMethod.Patch,
                new Uri(Api, $"upload/drive/v3/files/{Uri.EscapeDataString(existing)}?uploadType=media&fields=id"))
            {
                Content = Bytes(data),
            }, cancellationToken).ConfigureAwait(false);
            if (updated.StatusCode != HttpStatusCode.NotFound)
            {
                await ThrowIfFailedAsync(updated, cancellationToken).ConfigureAwait(false);
                return;
            }
            Forget(treeId, path); // removed in Drive meanwhile: made anew below
        }
        var slash = path.LastIndexOf('/');
        var parent = await FolderIdAsync(treeId, slash < 0 ? "" : path[..slash], create: true, cancellationToken).ConfigureAwait(false);
        var name = slash < 0 ? path : path[(slash + 1)..];
        var metadata = JsonSerializer.Serialize(new { name, parents = new[] { parent } });
        using var created = await SendAsync(() =>
        {
            var body = new MultipartContent("related")
            {
                new StringContent(metadata, Encoding.UTF8, "application/json"),
                Bytes(data),
            };
            return new HttpRequestMessage(HttpMethod.Post, new Uri(Api, "upload/drive/v3/files?uploadType=multipart&fields=id")) { Content = body };
        }, cancellationToken).ConfigureAwait(false);
        await ThrowIfFailedAsync(created, cancellationToken).ConfigureAwait(false);
        var made = await JsonSerializer.DeserializeAsync<DriveFile>(await created.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        if (made?.Id is { } id)
            lock (_cache)
            {
                _files[(treeId, path)] = id;
                _made[(treeId, path)] = (id, false, data.Length, Clock());
            }
    }

    public async ValueTask<bool> DeleteAsync(string treeId, string path, CancellationToken cancellationToken = default)
    {
        path = Normal(path);
        if (await FileIdAsync(treeId, path, cancellationToken).ConfigureAwait(false) is not { } id) return false;
        // To Drive's bin: the player can still get it back from there for 30 days.
        using var response = await SendAsync(() => Trash(id), cancellationToken).ConfigureAwait(false);
        Forget(treeId, path);
        lock (_cache)
        {
            _made.Remove((treeId, path));
            if (response.IsSuccessStatusCode) _binned[id] = Clock();
        }
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
        return true;
    }

    // ---- Changes ------------------------------------------------------------------------------

    /// <summary>Where Drive's change feed stands now: what <see cref="ChangedSinceAsync"/> starts from.</summary>
    public async Task<string> ChangesTokenAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, new Uri(Api, "drive/v3/changes/startPageToken")), cancellationToken).ConfigureAwait(false);
        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
        var answer = await JsonSerializer.DeserializeAsync<ChangesAnswer>(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        return answer?.StartPageToken ?? throw new IOException("Google Drive gave no change token.");
    }

    /// <summary>Whether anything PKForge can see in Drive (but its hidden files) changed since <paramref name="token"/>, and the
    /// token to ask from next time. One small request while nothing changed: the "live" check.</summary>
    public async Task<(bool Changed, string Next)> ChangedSinceAsync(string token, CancellationToken cancellationToken = default)
    {
        var changed = false;
        var page = token;
        while (true)
        {
            var url = $"drive/v3/changes?pageToken={Uri.EscapeDataString(page)}&pageSize=100&spaces=drive&fields={Uri.EscapeDataString("nextPageToken,newStartPageToken,changes(fileId,file(name))")}";
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, new Uri(Api, url)), cancellationToken).ConfigureAwait(false);
            await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
            var answer = await JsonSerializer.DeserializeAsync<ChangesAnswer>(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
            // PKForge's own hidden files (the Bank's map, rewritten every sync) are no change worth a sync.
            changed |= answer?.Changes?.Any(change => !(change.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.Object
                && file.TryGetProperty("name", out var name) && name.GetString() is { } text && text.StartsWith('.'))) == true;
            if (answer?.NewStartPageToken is { } next) return (changed, next);
            page = answer?.NextPageToken ?? throw new IOException("Google Drive's change feed ended without a token.");
        }
    }

    private sealed class ChangesAnswer
    {
        [JsonPropertyName("startPageToken")] public string? StartPageToken { get; set; }
        [JsonPropertyName("newStartPageToken")] public string? NewStartPageToken { get; set; }
        [JsonPropertyName("nextPageToken")] public string? NextPageToken { get; set; }
        [JsonPropertyName("changes")] public List<JsonElement>? Changes { get; set; }
    }

    private static HttpRequestMessage Trash(string id) => new(HttpMethod.Patch, new Uri(Api, $"drive/v3/files/{Uri.EscapeDataString(id)}?fields=id"))
    {
        Content = new StringContent("{\"trashed\":true}", Encoding.UTF8, "application/json"),
    };

    // ---- Paths to ids ------------------------------------------------------------------------

    private async Task<string?> FileIdAsync(string treeId, string path, CancellationToken cancellationToken)
    {
        lock (_cache) if (_files.TryGetValue((treeId, path), out var known)) return known;
        var slash = path.LastIndexOf('/');
        var parent = await FolderIdAsync(treeId, slash < 0 ? "" : path[..slash], create: false, cancellationToken).ConfigureAwait(false);
        if (parent is null) return null;
        var name = slash < 0 ? path : path[(slash + 1)..];
        var found = await ListAsync($"name = '{Escape(name)}' and '{Escape(parent)}' in parents and mimeType != '{FolderMime}' and trashed = false", cancellationToken).ConfigureAwait(false);
        if (found.Where(f => !Binned(f.Id)).OrderByDescending(f => f.ModifiedTime).FirstOrDefault()?.Id is not { } id) return null;
        lock (_cache) _files[(treeId, path)] = id;
        return id;
    }

    private async Task<string?> FolderIdAsync(string treeId, string path, bool create, CancellationToken cancellationToken)
    {
        if (path.Length == 0) return treeId;
        lock (_cache) if (_folders.TryGetValue((treeId, path), out var known)) return known;
        var slash = path.LastIndexOf('/');
        var parent = await FolderIdAsync(treeId, slash < 0 ? "" : path[..slash], create, cancellationToken).ConfigureAwait(false);
        if (parent is null) return null;
        var name = slash < 0 ? path : path[(slash + 1)..];
        var found = await ListAsync($"name = '{Escape(name)}' and '{Escape(parent)}' in parents and mimeType = '{FolderMime}' and trashed = false", cancellationToken).ConfigureAwait(false);
        var id = found.Where(f => !Binned(f.Id)).OrderBy(f => f.ModifiedTime).FirstOrDefault()?.Id;
        if (id is null && create)
        {
            id = await CreateFolderAsync(name, parent, cancellationToken).ConfigureAwait(false);
            lock (_cache) _made[(treeId, path)] = (id, true, 0, Clock());
        }
        if (id is not null) lock (_cache) _folders[(treeId, path)] = id;
        return id;
    }

    private async Task<string> CreateFolderAsync(string name, string parent, CancellationToken cancellationToken)
    {
        var metadata = JsonSerializer.Serialize(new { name, mimeType = FolderMime, parents = new[] { parent } });
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, new Uri(Api, "drive/v3/files?fields=id"))
        {
            Content = new StringContent(metadata, Encoding.UTF8, "application/json"),
        }, cancellationToken).ConfigureAwait(false);
        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
        var made = await JsonSerializer.DeserializeAsync<DriveFile>(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        return made?.Id ?? throw new IOException($"Google Drive made no folder {name}.");
    }

    private void Forget(string treeId, string path)
    {
        lock (_cache) _files.Remove((treeId, path));
    }

    // ---- Requests ----------------------------------------------------------------------------

    private async Task<List<DriveFile>> ListAsync(string query, CancellationToken cancellationToken)
    {
        var files = new List<DriveFile>();
        string? page = null;
        do
        {
            var url = $"drive/v3/files?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString($"nextPageToken,files({FileFields})")}&pageSize=1000&spaces=drive"
                + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, new Uri(Api, url)), cancellationToken).ConfigureAwait(false);
            await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
            var list = await JsonSerializer.DeserializeAsync<DriveList>(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
            if (list?.Files is { } some) files.AddRange(some);
            page = list?.NextPageToken;
        }
        while (page is not null);
        return files;
    }

    /// <summary>Sends with a current access token: once more with a fresh one after a 401, and again
    /// (up to three tries, waiting longer each time) when Drive is busy (429, 5xx).</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken cancellationToken)
    {
        var refreshed = false;
        var forceRefresh = false;
        for (var attempt = 0; ; attempt++)
        {
            var token = await accessToken(forceRefresh, cancellationToken).ConfigureAwait(false);
            forceRefresh = false;
            using var request = make();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
            {
                response.Dispose();
                refreshed = forceRefresh = true;
                continue;
            }
            var busy = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (!busy || attempt >= 2) return response;
            response.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ThrowIfFailedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var text)) message = text.GetString();
        }
        catch (JsonException) { }
        throw new IOException($"Google Drive: {message ?? response.ReasonPhrase ?? "request failed"} (HTTP {(int)response.StatusCode}).");
    }

    private static ByteArrayContent Bytes(byte[] data)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }

    private static string Normal(string path) => path.Replace('\\', '/').Trim('/');

    /// <summary>A value inside a Drive query's single quotes.</summary>
    internal static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

    internal sealed class DriveList
    {
        [JsonPropertyName("nextPageToken")] public string? NextPageToken { get; set; }
        [JsonPropertyName("files")] public List<DriveFile>? Files { get; set; }
    }

    internal sealed class DriveFile
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("mimeType")] public string? MimeType { get; set; }

        /// <summary>Drive sends sizes as strings.</summary>
        [JsonPropertyName("size")]
        [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
        public long? Size { get; set; }

        [JsonPropertyName("modifiedTime")] public DateTimeOffset ModifiedTime { get; set; }
    }
}
