using System.Text.Json;
using System.Text.Json.Serialization;
using PKForge.Domain;

namespace PKForge.Infrastructure;

/// <summary>
/// PKForge's record of the player's Pokémon HOME, under <paramref name="root"/>:
/// <list type="bullet">
/// <item><c>entries/&lt;tracker&gt;.ph</c>: the decrypted HOME record of each Pokémon, PKForge's own
/// copy (it outlives the dump folder it came from);</item>
/// <item><c>index.json</c>: what the HOME section shows of each one, and where it sat;</item>
/// <item><c>links.json</c>: which game copies are tied to which HOME Pokémon.</item>
/// </list>
/// HOME itself is never written: an entry is added or refreshed by an import, marked gone when a
/// whole-HOME import no longer has it, and removed only when the player forgets it. Every file is
/// replaced atomically, under one lock.
/// </summary>
public sealed class HomeStore(string root)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _gate = new();

    public string Root { get; } = root;

    /// <summary>Where each Pokémon's HOME record is kept, one <c>&lt;tracker&gt;.ph</c> file each.</summary>
    public string EntriesFolder => Path.Combine(Root, "entries");
    private string IndexPath => Path.Combine(Root, "index.json");
    private string LinksPath => Path.Combine(Root, "links.json");

    public IReadOnlyList<HomeEntryInfo> Entries()
    {
        lock (_gate) return ReadList<HomeEntryInfo>(IndexPath);
    }

    public IReadOnlyList<HomeLink> Links()
    {
        lock (_gate) return ReadList<HomeLink>(LinksPath);
    }

    /// <summary>The HOME record PKForge kept of <paramref name="tracker"/>, or null.</summary>
    public byte[]? Record(ulong tracker)
    {
        var path = RecordPath(tracker);
        lock (_gate) return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>
    /// Takes in one import: every Pokémon it read (its record and what to show of it). A record
    /// whose bytes did not change keeps its file. With <paramref name="wholeHome"/> (a full dump or
    /// a read of every box), an entry the import did not have is marked not in HOME any more; a
    /// partial import (one box) leaves the others as they were. Returns how many were new or changed.
    /// </summary>
    public int Import(IReadOnlyList<(HomeEntryInfo Info, byte[] Record)> read, bool wholeHome)
    {
        ArgumentNullException.ThrowIfNull(read);
        lock (_gate)
        {
            Directory.CreateDirectory(EntriesFolder);
            var index = ReadList<HomeEntryInfo>(IndexPath).ToDictionary(e => e.Tracker);
            var seen = new HashSet<ulong>();
            var changed = 0;
            foreach (var (info, record) in read)
            {
                if (!seen.Add(info.Tracker)) continue; // the same Pokémon twice in one dump: the first wins
                var known = index.GetValueOrDefault(info.Tracker);
                if (known is null || known.Hash != info.Hash || !File.Exists(RecordPath(info.Tracker)))
                {
                    AtomicFile.Write(RecordPath(info.Tracker), record);
                    changed++;
                }
                // A dump without positions keeps the box and slot a live read found; one that puts it
                // in another box than that read found keeps no slot (the old one is somewhere else now).
                var box = info.Box ?? known?.Box;
                index[info.Tracker] = info with
                {
                    Box = box,
                    Slot = info.Slot ?? (box == known?.Box ? known?.Slot : null),
                    InLatestImport = true,
                };
            }
            if (wholeHome)
                foreach (var tracker in index.Keys.Where(t => !seen.Contains(t)).ToArray())
                    index[tracker] = index[tracker] with { InLatestImport = false };
            WriteList(IndexPath, index.Values.OrderBy(e => e.Box ?? int.MaxValue).ThenBy(e => e.Slot ?? int.MaxValue).ThenBy(e => e.Species));
            return changed;
        }
    }

    /// <summary>The index file as it is on disk, or null when there is none yet.</summary>
    public byte[]? IndexBytes()
    {
        lock (_gate)
        {
            try { return File.Exists(IndexPath) ? File.ReadAllBytes(IndexPath) : null; }
            catch (IOException) { return null; }
        }
    }

    /// <summary>True when <paramref name="bytes"/> is a HOME index file.</summary>
    public static bool IsIndex(byte[] bytes) => ParseIndex(bytes) is not null;

    /// <summary>Takes another device's index whole (this device's had not changed since they last agreed).</summary>
    public void TakeIndex(byte[] theirs)
    {
        if (ParseIndex(theirs) is null) throw new InvalidDataException("Not a HOME index file.");
        lock (_gate)
        {
            Directory.CreateDirectory(Root);
            AtomicFile.Write(IndexPath, theirs);
        }
    }

    /// <summary>Merges another device's index into this one (both changed): every Pokémon of either,
    /// each as the device that saw it last in HOME has it.</summary>
    public void MergeIndex(byte[] theirs)
    {
        var incoming = ParseIndex(theirs) ?? throw new InvalidDataException("Not a HOME index file.");
        lock (_gate)
        {
            var index = ReadList<HomeEntryInfo>(IndexPath).ToDictionary(e => e.Tracker);
            foreach (var entry in incoming)
                if (!index.TryGetValue(entry.Tracker, out var mine) || entry.LastSeenUtc > mine.LastSeenUtc) index[entry.Tracker] = entry;
            WriteList(IndexPath, index.Values.OrderBy(e => e.Box ?? int.MaxValue).ThenBy(e => e.Slot ?? int.MaxValue).ThenBy(e => e.Species));
        }
    }

    private static List<HomeEntryInfo>? ParseIndex(byte[] bytes)
    {
        try
        {
            var entries = JsonSerializer.Deserialize<List<HomeEntryInfo>>(bytes, Json);
            return entries is null || entries.Any(e => e is null) ? null : entries;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Forgets a HOME Pokémon PKForge kept: its record, its entry and its links.</summary>
    public void Forget(ulong tracker)
    {
        lock (_gate)
        {
            WriteList(IndexPath, ReadList<HomeEntryInfo>(IndexPath).Where(e => e.Tracker != tracker));
            WriteList(LinksPath, ReadList<HomeLink>(LinksPath).Where(l => l.Tracker != tracker));
            var path = RecordPath(tracker);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>Adds a link, replacing the HOME Pokémon's old one wherever it was (one per HOME Pokémon).</summary>
    public void SaveLink(HomeLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        UpdateLinks(links => [.. links.Where(l => l.Key != link.Key), link]);
    }

    public void RemoveLink(HomeLink link) => UpdateLinks(links => [.. links.Where(l => l.Key != link.Key)]);

    /// <summary>Reads, changes and writes the links as one step.</summary>
    public IReadOnlyList<HomeLink> UpdateLinks(Func<IReadOnlyList<HomeLink>, IReadOnlyList<HomeLink>> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var links = change(ReadList<HomeLink>(LinksPath));
            WriteList(LinksPath, links);
            return links;
        }
    }

    private string RecordPath(ulong tracker) => Path.Combine(EntriesFolder, HomeTracker.Key(tracker) + ".ph");

    private static List<T> ReadList<T>(string path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<List<T>>(stream, Json) ?? [];
        }
        catch (JsonException)
        {
            // A damaged file is kept aside for a look, never silently replaced by an empty one.
            File.Copy(path, path + ".damaged", overwrite: true);
            return [];
        }
    }

    private void WriteList<T>(string path, IEnumerable<T> items)
    {
        Directory.CreateDirectory(Root);
        AtomicFile.WriteText(path, JsonSerializer.Serialize(items.ToList(), Json));
    }
}
