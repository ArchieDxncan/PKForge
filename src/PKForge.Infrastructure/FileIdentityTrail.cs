using System.Text.Json;
using PKForge.Domain;

namespace PKForge.Infrastructure;

/// <summary>
/// The <see cref="IdentityTrail"/> on disk: one JSON list of identity pairs, rewritten through a
/// temporary file whenever a transfer adds to it. An unreadable file starts an empty trail rather
/// than stop a transfer.
/// </summary>
public sealed class FileIdentityTrail : IdentityTrail
{
    public const string FileName = "identity-trail.json";

    private readonly string _path;

    public FileIdentityTrail(string path) : base(Load(path)) => _path = path;

    public override void Link(IEnumerable<(string From, string To)> pairs)
    {
        var before = Pairs.Count;
        base.Link(pairs);
        var now = Pairs;
        if (now.Count == before) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.WriteText(_path, JsonSerializer.Serialize(now.Select(p => new[] { p.From, p.To }).ToList()));
    }

    private static IEnumerable<(string, string)> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var pairs = JsonSerializer.Deserialize<List<string[]>>(File.ReadAllText(path)) ?? [];
            return [.. pairs.Where(p => p is { Length: 2 }).Select(p => (p[0], p[1]))];
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
