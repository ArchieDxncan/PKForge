using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>One link per HOME Pokémon, following it; gone from the games or from HOME, no link.</summary>
public sealed class HomeLinkingTests
{
    private static readonly DateTimeOffset Then = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static HomeLink Link(ulong tracker, string document, string soul, HomeMatchKind kind = HomeMatchKind.Exact, int minutes = 0) =>
        new(tracker, document, document, soul, 0, 0, kind, Then.AddMinutes(minutes));

    private static IReadOnlyList<HomeLink> Resolve(HomeLink[] existing, HomeLink[] found, (string Doc, string Soul)[] present,
        string[]? read = null, ulong[]? notInHome = null) =>
        HomeLinking.Resolve(existing, found.Select(l => new HomeLinkCandidate(l)),
            (doc, soul) => present.Contains((doc, soul)),
            (read ?? ["emerald", "sword", "bank"]).ToHashSet(),
            tracker => notInHome?.Contains(tracker) != true);

    [Fact]
    public void AMoveToAnotherGameMovesTheLink()
    {
        var links = Resolve([Link(1, "emerald", "a")], [Link(1, "bank", "b", HomeMatchKind.Followed, 5)], [("bank", "b")]);
        var link = Assert.Single(links);
        Assert.Equal("bank", link.DocumentId);
        Assert.Equal("b", link.Soul);
    }

    [Fact]
    public void ACopyStillWhereItWasKeepsItsLinkAndNoSecondIsMade()
    {
        var links = Resolve([Link(1, "emerald", "a")], [Link(1, "emerald", "a"), Link(1, "sword", "c", minutes: 5)],
            [("emerald", "a"), ("sword", "c")]);
        Assert.Equal("emerald", Assert.Single(links).DocumentId);
    }

    [Fact]
    public void OldDuplicateLinksBecomeOne()
    {
        var links = Resolve([Link(1, "emerald", "a"), Link(1, "bank", "b", minutes: 5)], [], [("bank", "b")]);
        Assert.Equal("bank", Assert.Single(links).DocumentId);
    }

    [Fact]
    public void NotFoundInAnyGameRemovesTheLink()
    {
        Assert.Empty(Resolve([Link(1, "emerald", "a")], [], []));
    }

    [Fact]
    public void ASaveThatCouldNotBeReadKeepsItsLink()
    {
        var links = Resolve([Link(1, "emerald", "a")], [], [], read: ["bank"]);
        Assert.Equal("emerald", Assert.Single(links).DocumentId);
    }

    [Fact]
    public void GoneFromHomeLeavesNoLink()
    {
        Assert.Empty(Resolve([Link(1, "emerald", "a")], [Link(1, "emerald", "a")], [("emerald", "a")], notInHome: [1]));
    }

    [Fact]
    public void ANewlyFoundPokemonIsLinkedOnce()
    {
        var links = Resolve([], [Link(2, "sword", "x", HomeMatchKind.Likely), Link(2, "emerald", "y", HomeMatchKind.Exact)],
            [("sword", "x"), ("emerald", "y")]);
        Assert.Equal("emerald", Assert.Single(links).DocumentId);
    }

    [Fact]
    public void AMovedLinkKeepsItsConfirmation()
    {
        var links = Resolve([Link(1, "emerald", "a")], [Link(1, "bank", "b", HomeMatchKind.Followed) with { Confirmed = false }], [("bank", "b")]);
        Assert.True(Assert.Single(links).Confirmed);
    }

    [Fact]
    public void A_loose_Game_Boy_link_is_dropped_and_only_an_exact_match_links_again()
    {
        // Linked by the old rule to the wrong Crystal Pidgeotto, still in its save.
        var links = Resolve([Link(1, "crystal", "pidgeotto", HomeMatchKind.Likely)], [], [("crystal", "pidgeotto")]);
        Assert.Empty(links);

        // The check found its exact match: linked there instead.
        links = Resolve([Link(1, "crystal", "pidgeotto", HomeMatchKind.Likely)], [Link(1, "crystal", "pidgey", minutes: 5)],
            [("crystal", "pidgeotto"), ("crystal", "pidgey")]);
        Assert.Equal("pidgey", Assert.Single(links).Soul);

        // One the player linked by hand stays.
        links = Resolve([Link(1, "crystal", "pidgeotto", HomeMatchKind.Manual)], [], [("crystal", "pidgeotto")]);
        Assert.Single(links);
    }

    [Fact]
    public void Discarded_changes_stay_discarded_when_the_link_follows_its_Pokemon()
    {
        var key = HomeTracker.DiscardKey("hash", [1, 2, 3]);
        var links = Resolve([Link(1, "emerald", "a") with { Discarded = key }], [Link(1, "bank", "b", HomeMatchKind.Followed, 5)], [("bank", "b")]);
        Assert.Equal(key, Assert.Single(links).Discarded);
        Assert.NotEqual(key, HomeTracker.DiscardKey("hash", [1, 2, 4]));
        Assert.NotEqual(key, HomeTracker.DiscardKey("other", [1, 2, 3]));
    }
}
