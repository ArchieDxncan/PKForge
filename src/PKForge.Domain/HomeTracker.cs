namespace PKForge.Domain;

/// <summary>Where a HOME Pokémon was read from.</summary>
public enum HomeSource
{
    /// <summary>A file the HOME-Live-Plugin dumped (.ph1–.ph4, .eh1–.eh4, .pkh, .ekh).</summary>
    Dump = 0,
    /// <summary>Read from the Switch's HOME app over sys-botbase by PKForge itself.</summary>
    Switch = 1,
}

/// <summary>How sure PKForge is that a game's Pokémon is a HOME Pokémon. Persisted by name.</summary>
public enum HomeMatchKind
{
    /// <summary>PKForge copied it from the HOME section into that game itself.</summary>
    Copied = 0,
    /// <summary>Both carry the same HOME tracker (a Switch-era copy).</summary>
    Tracker = 1,
    /// <summary>Same encryption constant and PID (Gen 6+), or HOME's encryption constant is the
    /// game copy's PID with the same IDs and IVs (Gen 3–5): only the same Pokémon can do that.</summary>
    Exact = 2,
    /// <summary>A Gen 1–2 copy with the same trainer and family: those games keep no PID, so the
    /// player confirms it before it counts.</summary>
    Likely = 3,
    /// <summary>The player linked them by hand.</summary>
    Manual = 4,
    /// <summary>PKForge made this copy from one already linked (or from HOME's own copy) by a
    /// conversion that changed its identity: followed by the trail of identities it noted then.</summary>
    Followed = 5,
}

/// <summary>What a link between a HOME Pokémon and its game copy says now.</summary>
public enum HomeLinkState
{
    /// <summary>The game copy is as HOME has it.</summary>
    UpToDate = 0,
    /// <summary>It was played since: HOME's copy is behind (see the changes).</summary>
    ChangedInGame = 1,
    /// <summary>The game copy was not in its save at the last check.</summary>
    CopyNotFound = 2,
    /// <summary>The HOME copy was not in the latest import (moved out of HOME, or released).</summary>
    NotInHome = 3,
    /// <summary>PKForge built an updated copy for HOME; the next import tells whether it arrived.</summary>
    WaitingForHome = 4,
    /// <summary>A likely match the player has not confirmed yet.</summary>
    Unconfirmed = 5,
    /// <summary>HOME's copy moved on (played on the Switch): the game copy is behind.</summary>
    HomeAhead = 6,
    /// <summary>Both moved on separately: the player chooses which one wins.</summary>
    Diverged = 7,
}

/// <summary>
/// One Pokémon as HOME holds it, as PKForge last read it. HOME is read only: PKForge never
/// writes to it, and an entry only changes when a newer import shows it changed.
/// </summary>
/// <param name="Tracker">HOME's unique id for the Pokémon (PKHeX's <c>IHomeTrack.Tracker</c>).</param>
/// <param name="Box">Its HOME box (0-based) when the import knew it.</param>
/// <param name="Slot">Its slot in that box when the import knew it (a live read does).</param>
/// <param name="Hash">SHA-256 of its decrypted bytes: tells a changed copy from the same one.</param>
/// <param name="InLatestImport">False once a whole-HOME import no longer had it.</param>
public sealed record HomeEntryInfo(
    ulong Tracker, int Species, int Form, string Nickname, string OriginalTrainer, int Level, uint Exp,
    bool Shiny, int? Box, int? Slot, HomeSource Source, DateTimeOffset LastSeenUtc, bool InLatestImport,
    int DataVersion, string Hash, int OriginGeneration)
{
    /// <summary>The tracker as HOME tools write it (16 hex digits), used as the file name.</summary>
    public string Key => HomeTracker.Key(Tracker);
}

/// <summary>
/// A HOME Pokémon tied to one copy of it in a game save (or the Bank). The copy is found again
/// by <paramref name="Soul"/> wherever it moved inside the save.
/// </summary>
/// <param name="DocumentId">The save's document id; "bank" for the PKForge Bank.</param>
/// <param name="Soul">The game copy's identity (<see cref="ParkIdentity.Soul"/>).</param>
/// <param name="UpdateHash">Set when PKForge built an updated copy for HOME: the HOME entry's
/// hash then, so the next import that changes it clears the wait.</param>
/// <param name="HomeAtLink">HOME's copy as it was when linked, in game terms: what HOME's own
/// changes (made on the Switch) are measured from.</param>
/// <param name="Baseline">The game copy as it was when linked (always for a copy PKForge made):
/// what play is measured from for moves, EVs, nickname, friendship and ribbons, which a
/// conversion to an older format rewrites on its own.</param>
/// <param name="Discarded">Set when the player discarded the game copy's changes
/// (<see cref="HomeTracker.DiscardKey"/> of HOME's copy and the game copy then): while both stay as
/// they were, the game copy's changes are not listed.</param>
public sealed record HomeLink(
    ulong Tracker, string DocumentId, string GameLabel, string Soul, int Box, int Slot,
    HomeMatchKind Match, DateTimeOffset LinkedUtc, bool Confirmed = true, string? UpdateHash = null,
    HomeBaseline? Baseline = null, HomeBaseline? HomeAtLink = null, string? Discarded = null)
{
    public const string BankDocument = "bank";

    /// <summary>One link per HOME Pokémon: it follows the Pokémon wherever it is (see <see cref="HomeLinking"/>).</summary>
    public string Key => HomeTracker.Key(Tracker);
}

/// <summary>A game copy's play-related values at one moment (see <see cref="HomeLink.Baseline"/>).</summary>
public sealed record HomeBaseline(
    int Species, uint Exp, IReadOnlyList<int> Moves, IReadOnlyList<int> EffortValues,
    string Nickname, int Friendship, IReadOnlyList<string> Ribbons);

/// <summary>
/// A Pokémon in a game (or the Bank) that matches no HOME Pokémon: caught since the last HOME
/// read, or never transferred. Found by the same check as the links.
/// </summary>
public sealed record HomeMissing(
    string DocumentId, string GameLabel, int Box, int Slot, string Soul,
    int Species, int Form, bool Shiny, string Nickname, int Level, int Generation)
{
    public string Key => $"{DocumentId}|{Soul}";
}

/// <summary>One thing that changed in the game copy since HOME's copy.</summary>
public sealed record HomeChange(HomeChangeKind Kind, string Text);

public enum HomeChangeKind { Evolved, Level, Moves, EffortValues, Nickname, Friendship, Ribbons }

/// <summary>A link and what it says now: what the game copy did that HOME lacks
/// (<paramref name="Changes"/>), and what HOME has that the game copy lacks (<paramref name="HomeChanges"/>).</summary>
public sealed record HomeLinkStatus(HomeLink Link, HomeLinkState State, IReadOnlyList<HomeChange> Changes, DateTimeOffset CheckedUtc,
    IReadOnlyList<HomeChange>? HomeChanges = null)
{
    public IReadOnlyList<HomeChange> HomeSide => HomeChanges ?? [];
}

public static class HomeTracker
{
    public static string Key(ulong tracker) => tracker.ToString("X16");

    /// <summary>What a discard is tied to: HOME's copy (its hash) and the game copy's bytes. Either
    /// changing (played again, or a new HOME read with other data) makes the changes show again.</summary>
    public static string DiscardKey(string homeHash, byte[] gameData) =>
        homeHash + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(gameData));

    /// <summary>Links that need the player: either copy behind the other, or waiting on a confirmation.</summary>
    public static int NeedingAttention(IEnumerable<HomeLinkStatus> statuses) =>
        statuses.Count(s => s.State is HomeLinkState.ChangedInGame or HomeLinkState.Unconfirmed
            or HomeLinkState.HomeAhead or HomeLinkState.Diverged);

    /// <summary>
    /// The state a link is in, from what the last import and the last check of its save found.
    /// A built update waits until HOME's copy changes; a changed copy outranks a missing one only
    /// when it was found.
    /// </summary>
    public static HomeLinkState StateOf(HomeLink link, HomeEntryInfo? entry, bool copyFound, int changes, int homeChanges = 0)
    {
        if (entry is null || !entry.InLatestImport) return HomeLinkState.NotInHome;
        if (link.UpdateHash is { } waiting && waiting == entry.Hash) return HomeLinkState.WaitingForHome;
        if (!link.Confirmed) return HomeLinkState.Unconfirmed;
        if (!copyFound) return HomeLinkState.CopyNotFound;
        return (changes > 0, homeChanges > 0) switch
        {
            (true, true) => HomeLinkState.Diverged,
            (true, false) => HomeLinkState.ChangedInGame,
            (false, true) => HomeLinkState.HomeAhead,
            _ => HomeLinkState.UpToDate,
        };
    }

    /// <summary>
    /// The HOME box a dump folder stands for: the plugin names them "Box 001" (the word is
    /// translated), so the number at the end is the box, 1-based. Null when there is none.
    /// </summary>
    public static int? BoxFromFolder(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName)) return null;
        var end = folderName.Length;
        var start = end;
        while (start > 0 && char.IsAsciiDigit(folderName[start - 1])) start--;
        if (start == end || end - start > 3) return null;
        var box = int.Parse(folderName.AsSpan(start, end - start), System.Globalization.CultureInfo.InvariantCulture);
        return box is >= 1 and <= 300 ? box - 1 : null;
    }

    /// <summary>The extensions a HOME dump can have (HOME-Live-Plugin and PKHeX).</summary>
    public static readonly string[] DumpExtensions = [".ph4", ".eh4", ".ph3", ".eh3", ".ph2", ".eh2", ".ph1", ".eh1", ".pkh", ".ekh"];

    public static bool IsDumpFile(string fileName) =>
        DumpExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);
}
