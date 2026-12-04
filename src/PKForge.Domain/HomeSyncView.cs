namespace PKForge.Domain;

/// <summary>One copy of a Pokémon on the summary's HOME page: where it is, and what differs.</summary>
public sealed record HomeSyncCopy(string Title, string State, IReadOnlyList<string> InGame, IReadOnlyList<string> InHome);

/// <summary>
/// The summary's HOME page: whether the Pokémon is as HOME has it, or what has changed on each
/// side, from the last HOME check (<see cref="HomeLinkStatus"/>). <see cref="Linked"/> false: no
/// HOME Pokémon is linked to it.
/// </summary>
public sealed record HomeSyncView(bool Linked, bool InSync, string Verdict, string Detail, IReadOnlyList<HomeSyncCopy> Copies,
    DateTimeOffset? Checked)
{
    public static HomeSyncView NotLinked { get; } = new(false, false, "Not in HOME",
        "No HOME Pokémon is linked to this one. Read HOME on the HOME page, then check your games, to link it.", [], null);

    /// <summary>What the statuses of one Pokémon's links say (a game or Bank Pokémon has one; a HOME
    /// Pokémon one per game copy).</summary>
    public static HomeSyncView From(IReadOnlyCollection<HomeLinkStatus> statuses)
    {
        if (statuses.Count == 0) return NotLinked;
        var copies = statuses.Select(s => new HomeSyncCopy(s.Link.GameLabel, StateText(s.State),
            [.. s.Changes.Select(c => c.Text)], [.. s.HomeSide.Select(c => c.Text)])).ToArray();
        var checkedAt = statuses.Max(s => s.CheckedUtc);
        if (statuses.All(s => s.State == HomeLinkState.UpToDate))
            return new(true, true, "In sync", statuses.Count == 1
                ? $"Same as HOME's copy at the last check."
                : $"All {statuses.Count} copies are the same as HOME's at the last check.", copies, checkedAt);
        var worst = statuses.Select(s => s.State).Where(s => s != HomeLinkState.UpToDate).OrderBy(Rank).First();
        var changes = statuses.Sum(s => s.Changes.Count + s.HomeSide.Count);
        return new(true, false, StateText(worst), changes switch
        {
            0 => Explain(worst),
            1 => "1 change since HOME's copy.",
            _ => $"{changes} changes since HOME's copy.",
        }, copies, checkedAt);
    }

    // Which state the headline shows when copies differ: the one that needs the player most.
    private static int Rank(HomeLinkState state) => state switch
    {
        HomeLinkState.Diverged => 0,
        HomeLinkState.ChangedInGame => 1,
        HomeLinkState.HomeAhead => 2,
        HomeLinkState.Unconfirmed => 3,
        HomeLinkState.WaitingForHome => 4,
        HomeLinkState.CopyNotFound => 5,
        HomeLinkState.NotInHome => 6,
        _ => 7,
    };

    public static string StateText(HomeLinkState state) => state switch
    {
        HomeLinkState.UpToDate => "In sync",
        HomeLinkState.ChangedInGame => "Changed in game",
        HomeLinkState.HomeAhead => "Changed in HOME",
        HomeLinkState.Diverged => "Changed in both",
        HomeLinkState.CopyNotFound => "Copy not found",
        HomeLinkState.NotInHome => "No longer in HOME",
        HomeLinkState.WaitingForHome => "Waiting for HOME",
        HomeLinkState.Unconfirmed => "Match not confirmed",
        _ => state.ToString(),
    };

    private static string Explain(HomeLinkState state) => state switch
    {
        HomeLinkState.CopyNotFound => "It was not in its save at the last check.",
        HomeLinkState.NotInHome => "HOME's copy was not in the latest HOME read.",
        HomeLinkState.WaitingForHome => "An update was made for HOME: read HOME again to see it arrive.",
        HomeLinkState.Unconfirmed => "A likely match: confirm it on the HOME page.",
        _ => "It differs from HOME's copy.",
    };
}
