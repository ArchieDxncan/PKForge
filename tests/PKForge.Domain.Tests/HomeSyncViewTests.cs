using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>The summary's HOME page: in sync, or what changed.</summary>
public sealed class HomeSyncViewTests
{
    private static readonly DateTimeOffset Checked = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static HomeLinkStatus Status(HomeLinkState state, HomeChange[]? game = null, HomeChange[]? home = null, string label = "Sword") =>
        new(new HomeLink(1, "doc", label, "soul", 0, 0, default, Checked), state, game ?? [], Checked, home);

    [Fact]
    public void NoLinkIsNotInHome()
    {
        var view = HomeSyncView.From([]);
        Assert.False(view.Linked);
        Assert.Equal("Not in HOME", view.Verdict);
    }

    [Fact]
    public void UpToDateIsInSync()
    {
        var view = HomeSyncView.From([Status(HomeLinkState.UpToDate)]);
        Assert.True(view.InSync);
        Assert.Equal("In sync", view.Verdict);
    }

    [Fact]
    public void ChangesAreListedOnEachSide()
    {
        var view = HomeSyncView.From([Status(HomeLinkState.Diverged,
            [new(HomeChangeKind.Level, "Level 30 → 34")], [new(HomeChangeKind.Nickname, "Nickname: Sparky")])]);
        Assert.False(view.InSync);
        Assert.Equal("Changed in both", view.Verdict);
        Assert.Equal("2 changes since HOME's copy.", view.Detail);
        Assert.Equal(["Level 30 → 34"], view.Copies[0].InGame);
        Assert.Equal(["Nickname: Sparky"], view.Copies[0].InHome);
    }

    [Fact]
    public void AHomePokemonWithManyCopiesHeadlinesTheOneThatNeedsYou()
    {
        var view = HomeSyncView.From([Status(HomeLinkState.UpToDate, label: "Sword"),
            Status(HomeLinkState.ChangedInGame, [new(HomeChangeKind.Moves, "Learned Surf")], label: "Scarlet")]);
        Assert.Equal("Changed in game", view.Verdict);
        Assert.Equal(2, view.Copies.Count);
    }
}
