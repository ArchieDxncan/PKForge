using System.Text.Json;

namespace PKForge.Domain;

/// <summary>
/// Friendship a resident has earned in the Poképark (pats, games, a loved berry…) that has not
/// gone back to its real Pokémon yet. <see cref="Today"/> holds what each earned today, so a day's
/// gain stays small (<see cref="ParkFriendship.DailyCap"/>); <see cref="Pending"/> what is waiting.
/// </summary>
public sealed record ParkFriendshipLedger(DateOnly Day, IReadOnlyDictionary<string, int> Today, IReadOnlyDictionary<string, int> Pending)
{
    public static ParkFriendshipLedger Empty { get; } = new(default, new Dictionary<string, int>(), new Dictionary<string, int>());

    public int PendingFor(string id) => Pending.GetValueOrDefault(id);
}

/// <summary>
/// How time in the park turns into friendship for the real Pokémon: a little for each thing done
/// together, at most <see cref="DailyCap"/> a day each, and never more than a Pokémon can hold.
/// The points wait in the ledger until they are written back (when the player leaves the park,
/// with the daycare's "Write back to saves" on).
/// </summary>
public static class ParkFriendship
{
    /// <summary>The most a resident earns in one day.</summary>
    public const int DailyCap = 20;

    /// <summary>The most that can wait for one Pokémon (a friendship value never goes past 255).</summary>
    public const int MostPending = 255;

    /// <summary>What one thing done together is worth.</summary>
    public static int Points(ParkDeed deed) => deed switch
    {
        ParkDeed.LovedBerry or ParkDeed.Brushed => 3,
        ParkDeed.Pat or ParkDeed.Fetch or ParkDeed.Found or ParkDeed.RaceWon or ParkDeed.Sparred or ParkDeed.Dug => 2,
        ParkDeed.Called or ParkDeed.Talked => 1,
        _ => 0,
    };

    /// <summary>The ledger after <paramref name="id"/> did <paramref name="deed"/> with the player on <paramref name="today"/>.</summary>
    public static ParkFriendshipLedger Earn(ParkFriendshipLedger ledger, string id, ParkDeed deed, DateOnly today)
    {
        var earnedToday = ledger.Day == today ? new Dictionary<string, int>(ledger.Today) : [];
        var room = Math.Min(DailyCap - earnedToday.GetValueOrDefault(id), MostPending - ledger.PendingFor(id));
        var points = Math.Min(Points(deed), Math.Max(0, room));
        if (points == 0) return ledger.Day == today ? ledger : ledger with { Day = today, Today = earnedToday };
        earnedToday[id] = earnedToday.GetValueOrDefault(id) + points;
        var pending = new Dictionary<string, int>(ledger.Pending) { [id] = ledger.PendingFor(id) + points };
        return new(today, earnedToday, pending);
    }

    /// <summary>The ledger once <paramref name="id"/>'s points went back to its Pokémon (or it left the park).</summary>
    public static ParkFriendshipLedger Settled(ParkFriendshipLedger ledger, string id)
    {
        if (!ledger.Pending.ContainsKey(id)) return ledger;
        var pending = new Dictionary<string, int>(ledger.Pending);
        pending.Remove(id);
        return ledger with { Pending = pending };
    }

    private sealed record Stored(DateOnly Day, Dictionary<string, int> Today, Dictionary<string, int> Pending);

    public static string Save(ParkFriendshipLedger ledger) =>
        JsonSerializer.Serialize(new Stored(ledger.Day, new(ledger.Today), new(ledger.Pending)));

    public static ParkFriendshipLedger Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return ParkFriendshipLedger.Empty;
        try
        {
            return JsonSerializer.Deserialize<Stored>(json) is { } stored
                ? new(stored.Day, stored.Today ?? [], stored.Pending ?? [])
                : ParkFriendshipLedger.Empty;
        }
        catch (JsonException) { return ParkFriendshipLedger.Empty; }
    }
}
