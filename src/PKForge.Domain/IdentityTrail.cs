namespace PKForge.Domain;

/// <summary>
/// Which identities (<see cref="ParkIdentity.Soul"/>) are one Pokémon: a conversion into another
/// format can give a Pokémon a new identity (a new PID, an encryption constant), and every time
/// PKForge converts one it notes the pair. Always kept, unlike the opt-in Pokémon History, and
/// tiny: two identities per transfer. The HOME tracker follows it to know a Pokémon wherever
/// PKForge took it.
/// </summary>
public interface IIdentityTrail
{
    /// <summary>Notes that each pair's two identities are one Pokémon.</summary>
    void Link(IEnumerable<(string From, string To)> pairs);

    /// <summary>Every identity known to be the same Pokémon as <paramref name="soul"/>, itself included.</summary>
    IReadOnlySet<string> Group(string soul);
}

/// <summary>An <see cref="IIdentityTrail"/> in memory, saved by whoever holds it (see <see cref="Pairs"/>).</summary>
public class IdentityTrail : IIdentityTrail
{
    private readonly Dictionary<string, HashSet<string>> _next = new(StringComparer.Ordinal);
    private readonly List<(string From, string To)> _pairs = [];
    private readonly Lock _gate = new();

    public IdentityTrail(IEnumerable<(string From, string To)>? pairs = null)
    {
        foreach (var pair in pairs ?? []) Add(pair);
    }

    /// <summary>Every pair noted, in order: what a store writes down.</summary>
    public IReadOnlyList<(string From, string To)> Pairs
    {
        get { lock (_gate) return [.. _pairs]; }
    }

    public virtual void Link(IEnumerable<(string From, string To)> pairs)
    {
        lock (_gate)
            foreach (var pair in pairs) Add(pair);
    }

    public IReadOnlySet<string> Group(string soul)
    {
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { soul };
            var queue = new Queue<string>([soul]);
            while (queue.TryDequeue(out var at))
                if (_next.TryGetValue(at, out var linked))
                    foreach (var other in linked)
                        if (seen.Add(other)) queue.Enqueue(other);
            return seen;
        }
    }

    private void Add((string From, string To) pair)
    {
        if (string.IsNullOrEmpty(pair.From) || string.IsNullOrEmpty(pair.To) || pair.From == pair.To) return;
        if (_next.TryGetValue(pair.From, out var known) && known.Contains(pair.To)) return;
        Edge(pair.From, pair.To);
        Edge(pair.To, pair.From);
        _pairs.Add(pair);
    }

    private void Edge(string from, string to)
    {
        if (!_next.TryGetValue(from, out var set)) _next[from] = set = new HashSet<string>(StringComparer.Ordinal);
        set.Add(to);
    }
}
