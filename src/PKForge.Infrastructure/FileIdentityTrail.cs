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

    private readonly Lock _write = new();

    public override void Link(IEnumerable<(string From, string To)> pairs)
    {
        lock (_write)
        {
            var before = Pairs.Count;
            base.Link(pairs);
            var now = Pairs;
            if (now.Count == before) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            AtomicFile.WriteText(_path, JsonSerializer.Serialize(now.Select(p => new[] { p.From, p.To }).ToList()));
        }
    }

    /// <summary>The file as it is on disk, or null when there is none yet.</summary>
    public byte[]? ReadBytes()
    {
        lock (_write)
        {
            try { return File.Exists(_path) ? File.ReadAllBytes(_path) : null; }
            catch (IOException) { return null; }
        }
    }

    /// <summary>True when <paramref name="bytes"/> is an identity trail file.</summary>
    public static bool IsTrail(byte[] bytes) => Parse(bytes) is not null;

    /// <summary>
    /// Takes in another device's trail: every pair of both. When it already has all of this device's
    /// pairs, it is kept byte for byte, so two devices settle on one file.
    /// </summary>
    public void MergeIn(byte[] theirs)
    {
        var incoming = Parse(theirs) ?? throw new InvalidDataException("Not an identity trail file.");
        lock (_write)
        {
            var known = new HashSet<(string, string)>(incoming.SelectMany(p => new[] { p, (p.Item2, p.Item1) }));
            var complete = Pairs.All(known.Contains);
            base.Link(incoming);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (complete) AtomicFile.Write(_path, theirs);
            else AtomicFile.WriteText(_path, JsonSerializer.Serialize(Pairs.Select(p => new[] { p.From, p.To }).ToList()));
        }
    }

    private static List<(string, string)>? Parse(byte[] bytes)
    {
        try
        {
            var pairs = JsonSerializer.Deserialize<List<string[]>>(bytes);
            return pairs is null || pairs.Any(p => p is not { Length: 2 } || p[0] is null || p[1] is null) ? null : [.. pairs.Select(p => (p[0], p[1]))];
        }
        catch (JsonException) { return null; }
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
