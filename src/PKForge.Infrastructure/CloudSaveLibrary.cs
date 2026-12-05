using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PKForge.Domain;

namespace PKForge.Infrastructure;

/// <summary>A save another PC keeps in the cloud (<c>Saves/&lt;device&gt;/&lt;game&gt;/&lt;file&gt;</c>).</summary>
public sealed record CloudSave(string Path, string Device, string GameLabel, string FileName, long Size, DateTimeOffset Modified, CloudShelfCard? Card = null)
{
    /// <summary>A Cobblemon world (shown in the Cobblemon section, not on the shelf).</summary>
    public bool IsCobblemon => string.Equals(GameLabel, CobblemonFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>The game folder Cobblemon worlds are kept in.</summary>
    public const string CobblemonFolder = "Cobblemon";

    public const string DocumentPrefix = "cloud:";

    /// <summary>The document id it opens under, like any save.</summary>
    public string DocumentId => DocumentPrefix + Path;

    public static bool IsCloud(string documentId) => documentId.StartsWith(DocumentPrefix, StringComparison.Ordinal);

    public static string PathOf(string documentId) => documentId[DocumentPrefix.Length..];
}

/// <summary>Someone changed the cloud copy since it was opened here (the game saved on its PC, or another
/// PC saved it): this edit was not sent, so nothing is lost on either side.</summary>
public sealed class CloudSaveConflictException(string message) : IOException(message);

/// <summary>
/// The saves other PCs keep in the cloud, opened and edited on a PC that does not have the games. Opening
/// reads the cloud copy (and keeps it in a cache here); saving sends the edit only when the cloud copy is
/// still the one that was opened, otherwise <see cref="CloudSaveConflictException"/>. The PC with the game
/// puts the edit into the game's file at its next sync.
/// </summary>
public sealed class CloudSaveLibrary(IFolderTreeAccess drive, Func<CancellationToken, Task<string>> treeId, string cacheDirectory, string ownDevice)
{
    private readonly Lock _gate = new();
    private string CachePath => Path.Combine(cacheDirectory, "opened.json");

    /// <summary>Every other PC's saves in the cloud, newest first.</summary>
    public async Task<IReadOnlyList<CloudSave>> ListAsync(CancellationToken cancellationToken = default)
    {
        var tree = await treeId(cancellationToken).ConfigureAwait(false);
        var own = GameSavesMirrorSource.DeviceRoot(ownDevice);
        var saves = new List<CloudSave>();
        var shelves = new Dictionary<string, Dictionary<string, CloudShelfCard>>(StringComparer.OrdinalIgnoreCase);
        var listing = await drive.ListTreeAsync(tree, cancellationToken).ConfigureAwait(false);
        foreach (var entry in listing)
        {
            if (!entry.Path.StartsWith(GameSavesMirrorSource.Root, StringComparison.OrdinalIgnoreCase)
                || entry.Path.StartsWith(own, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = entry.Path.Split('/');
            // Each PC's shelf cards: what its saves look like there.
            if (parts.Length == 3 && string.Equals(parts[2], CloudShelfCard.FileName, StringComparison.OrdinalIgnoreCase))
            {
                try { shelves[parts[1]] = CloudShelfCard.Read(await drive.ReadAsync(tree, entry.Path, cancellationToken).ConfigureAwait(false)); }
                catch (FileNotFoundException) { }
                continue;
            }
            if (parts.Length != 4 || parts.Any(p => p.Length == 0 || p.StartsWith('.'))) continue;
            saves.Add(new CloudSave(entry.Path, parts[1], parts[2], parts[3], entry.Size, entry.Modified));
        }
        return [.. saves.Select(s => shelves.TryGetValue(s.Device, out var cards) && cards.TryGetValue($"{s.GameLabel}/{s.FileName}", out var card) ? s with { Card = card } : s)
            .OrderByDescending(s => s.Modified)];
    }

    /// <summary>The cloud copy now; remembered as the one this PC's edits build on.</summary>
    public async Task<byte[]> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var tree = await treeId(cancellationToken).ConfigureAwait(false);
        byte[] bytes;
        try { bytes = await drive.ReadAsync(tree, path, cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException && Cached(path) is not null)
        {
            // Offline: the copy opened here last time, to look at. Saving it checks the cloud first.
            return Cached(path)!;
        }
        Remember(path, bytes);
        return bytes;
    }

    /// <summary>Sends an edit. Throws <see cref="CloudSaveConflictException"/> when the cloud copy changed since it was opened.</summary>
    public async Task SaveAsync(string path, byte[] bytes, CancellationToken cancellationToken = default)
    {
        var tree = await treeId(cancellationToken).ConfigureAwait(false);
        var opened = Opened(path) ?? throw new CloudSaveConflictException("This save was not opened from the cloud on this PC. Open it again, then make the change.");
        byte[] now;
        try { now = await drive.ReadAsync(tree, path, cancellationToken).ConfigureAwait(false); }
        catch (FileNotFoundException) { throw new CloudSaveConflictException("This save is no longer in the cloud. Its PC may have stopped syncing it."); }
        if (!string.Equals(MirrorPlan.Hash(now), opened, StringComparison.OrdinalIgnoreCase))
            throw new CloudSaveConflictException("The cloud copy changed since you opened it (the game saved, or another PC did). Your change was not sent. Open the save again to get the newer copy.");
        await drive.WriteAsync(tree, path, bytes, cancellationToken).ConfigureAwait(false);
        Remember(path, bytes);
    }

    /// <summary>True when the cloud copy is no longer the one opened here (a newer copy is waiting).</summary>
    public async Task<bool> IsNewerAsync(string path, CancellationToken cancellationToken = default)
    {
        if (Opened(path) is not { } opened) return false;
        var tree = await treeId(cancellationToken).ConfigureAwait(false);
        try { return !string.Equals(MirrorPlan.Hash(await drive.ReadAsync(tree, path, cancellationToken).ConfigureAwait(false)), opened, StringComparison.OrdinalIgnoreCase); }
        catch (FileNotFoundException) { return false; }
    }

    private string? Opened(string path)
    {
        lock (_gate) return Load().TryGetValue(path, out var hash) ? hash : null;
    }

    private byte[]? Cached(string path)
    {
        var file = CacheFile(path);
        lock (_gate)
        {
            try { return File.Exists(file) && Load().TryGetValue(path, out var hash) && File.ReadAllBytes(file) is var bytes && MirrorPlan.Hash(bytes) == hash ? bytes : null; }
            catch (IOException) { return null; }
        }
    }

    private void Remember(string path, byte[] bytes)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(cacheDirectory);
            File.WriteAllBytes(CacheFile(path), bytes);
            var opened = Load();
            opened[path] = MirrorPlan.Hash(bytes);
            File.WriteAllBytes(CachePath, JsonSerializer.SerializeToUtf8Bytes(opened));
        }
    }

    private Dictionary<string, string> Load()
    {
        try { return File.Exists(CachePath) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(CachePath)) ?? [] : []; }
        catch (Exception error) when (error is IOException or JsonException) { return []; }
    }

    private string CacheFile(string path) =>
        Path.Combine(cacheDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..24] + ".sav");
}

/// <summary>Opens and saves <see cref="CloudSave.DocumentId"/> documents through the cloud; every other document as before.</summary>
public sealed class CloudSaveFileAccess(ISaveFileAccess inner, Func<CloudSaveLibrary?> library) : ISaveFileAccess
{
    public async ValueTask<ReadOnlyMemory<byte>> ReadAsync(string documentId, CancellationToken cancellationToken = default)
    {
        if (!CloudSave.IsCloud(documentId)) return await inner.ReadAsync(documentId, cancellationToken).ConfigureAwait(false);
        var cloud = library() ?? throw new IOException("Sign in to Google Drive to open cloud saves.");
        return await cloud.OpenAsync(CloudSave.PathOf(documentId), cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask WriteAtomicallyAsync(string documentId, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        if (!CloudSave.IsCloud(documentId))
        {
            await inner.WriteAtomicallyAsync(documentId, bytes, cancellationToken).ConfigureAwait(false);
            return;
        }
        var cloud = library() ?? throw new IOException("Sign in to Google Drive to save cloud saves.");
        await cloud.SaveAsync(CloudSave.PathOf(documentId), bytes.ToArray(), cancellationToken).ConfigureAwait(false);
    }
}
