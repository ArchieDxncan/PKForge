using PKForge.Chrome;
using PKForge.Domain;
using PKForge.Engine.Home;

namespace PKForge.App.Services;

/// <summary>
/// The HOME sync badge outside HOME's own boxes: on a game's or the Bank's Pokémon that is linked
/// to a HOME Pokémon (a white H: green in sync, amber HOME behind, blue the game copy behind, red
/// both changed; see StoragePaint.HomeSyncBadge). A Pokémon with no HOME link
/// gets none. Each Pokémon is matched to its link by its identity (its "soul"), never by the
/// slot the link last saw it in, so one moved since the last check still shows the right badge.
/// Off by default (<see cref="BoxBadges.HomeSync"/>); the souls of a box are read once per
/// version of that box and kept, never on every frame.
/// </summary>
public static class HomeBadges
{
    private static readonly Dictionary<string, HomeSync?[]> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// What a Pokémon's links say together: both sides changed (or one copy is behind while another
    /// is ahead) first, then HOME behind, then a game copy behind, then in sync; a link that could
    /// not be compared (still to confirm, its copy not found, waiting for HOME, gone from HOME) is
    /// still a link: grey. Null only with no link at all.
    /// </summary>
    public static HomeSync? Combine(IEnumerable<HomeLinkState> states)
    {
        var all = states.ToList();
        var homeBehind = all.Contains(HomeLinkState.ChangedInGame);
        var gameBehind = all.Contains(HomeLinkState.HomeAhead);
        if (all.Contains(HomeLinkState.Diverged) || (homeBehind && gameBehind)) return HomeSync.Diverged;
        if (homeBehind) return HomeSync.HomeBehind;
        if (gameBehind) return HomeSync.GameBehind;
        if (all.Contains(HomeLinkState.UpToDate)) return HomeSync.InSync;
        return all.Count > 0 ? HomeSync.Linked : null;
    }

    /// <summary>
    /// Each slot's badge (null: none) for one box of <paramref name="documentId"/> (a save's
    /// document, or <see cref="HomeLink.BankDocument"/>). <paramref name="version"/> changes whenever
    /// the box's Pokémon may have; <paramref name="read"/> gives a slot's bytes and format, or null
    /// when it is empty. Null when the setting is off or nothing in that document is linked.
    /// </summary>
    public static HomeSync?[]? For(string? documentId, int box, string version, int slots, Func<int, (byte[] Data, string? Format)?> read)
    {
        if (!BoxBadges.HomeSync || documentId is null) return null;
        if (IPlatformApplication.Current?.Services.GetService<HomeTrackerService>() is not { } tracking) return null;
        var statuses = tracking.Statuses;
        var bySoul = new Dictionary<string, HomeSync>(StringComparer.Ordinal);
        foreach (var status in statuses.Where(s => s.Link.DocumentId == documentId))
            if (Combine([status.State]) is { } state) bySoul[status.Link.Soul] = state;
        if (bySoul.Count == 0) return null;

        var key = $"{documentId}|{box}|{version}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(statuses)}";
        if (Cache.TryGetValue(key, out var known)) return known;
        var badges = new HomeSync?[slots];
        for (var slot = 0; slot < slots; slot++)
        {
            try
            {
                if (read(slot) is { } mon && HomeTracking.SoulOf(mon.Data, mon.Format) is { } soul && bySoul.TryGetValue(soul, out var state))
                    badges[slot] = state;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
                // An unreadable slot just has no badge.
            }
        }
        if (Cache.Count > 16) Cache.Clear();
        Cache[key] = badges;
        return badges;
    }
}
