using System.Net;
using System.Text.Json;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// Minecraft players' names by UUID, the trainers of Cobblemon Pokémon. Cobblemon saves a player
/// trainer as a UUID only, so, as Transporter 1 did, the name is asked of Mojang once and kept in
/// PKForge's own folder: after that it is known offline too.
/// </summary>
public sealed class CobblemonPlayerNames(string cachePath, HttpClient? http = null)
{
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly HttpClient _http = http ?? Shared;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, string>? _cache;

    /// <summary>The names of <paramref name="uuids"/> that are known or can be found; never throws for a
    /// lookup that fails (offline, rate limited): that player's name is simply missing.</summary>
    public async Task<Dictionary<string, string>> ResolveAsync(IEnumerable<string> uuids, CancellationToken cancellationToken = default)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cache = Load();
            var added = false;
            foreach (var raw in uuids.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Guid.TryParse(raw, out var guid)) continue;
                var key = guid.ToString("D");
                if (cache.TryGetValue(key, out var known))
                {
                    found[raw] = known;
                    continue;
                }
                var name = await LookUpAsync(guid, cancellationToken).ConfigureAwait(false);
                if (name is null) break; // Offline or refused: the rest would fail the same way.
                if (name.Length == 0) continue; // No such player.
                cache[key] = name;
                found[raw] = name;
                added = true;
            }
            if (added) Save(cache);
        }
        finally { _gate.Release(); }
        return found;
    }

    /// <summary>The player's name; "" when Mojang has no such player, null when it could not be asked.</summary>
    private async Task<string?> LookUpAsync(Guid uuid, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync($"https://sessionserver.mojang.com/session/minecraft/profile/{uuid:N}", cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound) return "";
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } text ? text : "";
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return null;
        }
    }

    private Dictionary<string, string> Load()
    {
        if (_cache is not null) return _cache;
        try
        {
            _cache = File.Exists(cachePath)
                ? new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(cachePath)) ?? [], StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is JsonException or IOException)
        {
            _cache = new(StringComparer.OrdinalIgnoreCase);
        }
        return _cache;
    }

    private void Save(Dictionary<string, string> cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath))!);
            var temp = cachePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(cache, Json));
            File.Move(temp, cachePath, overwrite: true);
        }
        catch (IOException) { } // Asked again next time.
    }
}
