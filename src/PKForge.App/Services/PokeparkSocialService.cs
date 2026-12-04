using System.Text.Json;
using PKForge.Domain;

namespace PKForge.App.Services;

/// <summary>Persists Poképark relationships and produces bounded offline social history.
/// Relationships are kept by each Pokémon's identity (<see cref="ParkIdentity"/>), not by its
/// visit, so a resident that leaves and comes back finds its friends again.
///
/// The state lives in memory once read. The park records moments several times a second, and on
/// Windows (an unpackaged app) every Preferences write rewrites the whole settings file: reading
/// and writing the state for each moment froze the park until Windows gave up on it. A change
/// is written a few seconds later, off the UI thread, and at once by <see cref="Flush"/> (the
/// park leaving the screen, the app going to the background).</summary>
public sealed class PokeparkSocialService
{
    private IReadOnlyDictionary<string, string> _souls = new Dictionary<string, string>();

    /// <summary>Today's residents: their id in the park to who they are. The park sets it on every reload.</summary>
    public IReadOnlyDictionary<string, string> Souls
    {
        get => _souls;
        set
        {
            lock (_gate)
            {
                _souls = value ?? new Dictionary<string, string>();
                // Relationships kept by visit id move onto the new identities on the next read.
                _normalized = false;
            }
        }
    }

    private string SoulOf(string id) => _souls.GetValueOrDefault(id, id);

    private const string StateKey = "pkforge.pokepark.social.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan WriteAfter = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private ParkSocialState? _state;
    private bool _normalized;
    private bool _dirty;
    private bool _writeQueued;

    public ParkSocialState Load(DateTimeOffset? now = null)
    {
        var current = now ?? DateTimeOffset.Now;
        lock (_gate)
        {
            if (_state is null)
            {
                _state = Read(current);
                _normalized = false;
            }
            if (!_normalized || _state.LastSimulatedAt > current)
            {
                _state = Normalize(_state, current);
                _normalized = true;
            }
            return _state;
        }
    }

    private static ParkSocialState Read(DateTimeOffset now)
    {
        try
        {
            var json = Preferences.Default.Get(StateKey, "");
            return (string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<ParkSocialState>(json, JsonOptions))
                ?? ParkSocialState.Empty(now);
        }
        catch (JsonException)
        {
            return ParkSocialState.Empty(now);
        }
    }

    public IReadOnlyList<ParkSocialEvent> SimulateOffline(IReadOnlyList<ParkSocialPokemon> residents,
        DateTimeOffset? now = null, Random? random = null, int maximumEvents = 8)
    {
        var current = now ?? DateTimeOffset.Now;
        lock (_gate)
        {
            var (state, events) = ParkSocialSimulation.Simulate(Load(current), residents, current, random, maximumEvents);
            Save(state);
            return events;
        }
    }

    /// <summary>Records a moment seen live: the journal gains a line and the pair's relationship moves.</summary>
    public void Witness(ParkMoment moment, string first, string second, DateTimeOffset? now = null)
    {
        var current = now ?? DateTimeOffset.Now;
        lock (_gate)
        {
            var known = moment with { FirstId = SoulOf(moment.FirstId), SecondId = SoulOf(moment.SecondId) };
            Save(ParkSocialSimulation.Witness(Load(current), known, first, second, current).State);
        }
    }

    /// <summary>How every pair gets on, for the park's life to pick friends and rivals.</summary>
    public IReadOnlyDictionary<string, (int Friendship, int Rivalry)> Relations(DateTimeOffset? now = null)
    {
        lock (_gate) return ParkIdentity.Relations(Load(now).Relationships, _souls);
    }

    public ParkRelationship Relationship(string firstId, string secondId, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            var key = ParkRelationship.KeyFor(SoulOf(firstId), SoulOf(secondId));
            return Load(now).Relationships.FirstOrDefault(r => r.Key == key)
                ?? new ParkRelationship(SoulOf(firstId), SoulOf(secondId));
        }
    }

    public IReadOnlyList<ParkSocialEvent> Journal(int count = 30, DateTimeOffset? now = null)
    {
        // Lines saved before the journal stopped repeating itself show once.
        lock (_gate)
            return Load(now).Journal.OrderByDescending(e => e.OccurredAt).DistinctBy(e => e.Text).Take(Math.Clamp(count, 0, 100)).ToArray();
    }

    public void RemoveResident(string id, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            var state = Load(now);
            Save(state with
            {
                Relationships = state.Relationships.Where(r => r.FirstId != SoulOf(id) && r.SecondId != SoulOf(id)).ToArray()
            });
        }
    }

    public void Reset(DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            _state = null;
            _dirty = false;
            Preferences.Default.Remove(StateKey);
            if (now is not null) Save(ParkSocialState.Empty(now.Value));
        }
    }

    /// <summary>Writes a change still waiting, now (the park left the screen, the app went to the background).</summary>
    public void Flush()
    {
        string json;
        lock (_gate)
        {
            if (!_dirty || _state is null) return;
            _dirty = false;
            json = JsonSerializer.Serialize(_state, JsonOptions);
        }
        Write(json);
    }

    // Relationships saved by visit id move onto the identity of today's residents.
    private ParkSocialState Normalize(ParkSocialState state, DateTimeOffset now)
    {
        var last = state.LastSimulatedAt == default || state.LastSimulatedAt > now ? now : state.LastSimulatedAt;
        return state with
        {
            Relationships = ParkIdentity.Rekey((state.Relationships ?? []).Where(r => !string.IsNullOrWhiteSpace(r.FirstId) &&
                !string.IsNullOrWhiteSpace(r.SecondId) && r.FirstId != r.SecondId)
                .GroupBy(r => r.Key).Select(g => g.Last().Normalize()), SoulOf),
            Journal = (state.Journal ?? []).Where(e => !string.IsNullOrWhiteSpace(e.Text))
                .OrderBy(e => e.OccurredAt).TakeLast(100).ToArray(),
            LastSimulatedAt = last
        };
    }

    // Kept in memory at once; written a little later, once for however many changes came meanwhile.
    private void Save(ParkSocialState state)
    {
        lock (_gate)
        {
            _state = state;
            _dirty = true;
            if (_writeQueued) return;
            _writeQueued = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(WriteAfter).ConfigureAwait(false);
            lock (_gate) _writeQueued = false;
            Flush();
        });
    }

    private static void Write(string json)
    {
        try { Preferences.Default.Set(StateKey, json); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("pokepark", $"The park's friendships could not be saved: {error.Message}");
        }
    }
}
