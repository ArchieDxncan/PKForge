using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

public sealed class PairedStorageTests
{
    private static PairedSpot Step(PairedSpot at, int dx, int dy, bool hasRight = true) =>
        PairedStorage.Step(at, dx, dy, hasRight);

    [Fact]
    public void TheCursorCrossesBetweenThePanelsOnTheSameRow()
    {
        Assert.Equal(new PairedSpot(PairedSpot.Right, 12), Step(new(PairedSpot.Left, 17), 1, 0)); // row 2, last column → right, first
        Assert.Equal(new PairedSpot(PairedSpot.Left, 17), Step(new(PairedSpot.Right, 12), -1, 0));
        Assert.Equal(new PairedSpot(PairedSpot.Left, 5), Step(new(PairedSpot.Left, 5), 1, 0, hasRight: false));
        Assert.Equal(new PairedSpot(PairedSpot.Left, 0), Step(new(PairedSpot.Left, 0), -1, 0)); // the far left edge stops
    }

    [Fact]
    public void UpAndDownReachTheBannerAndTheButtons()
    {
        Assert.Equal(PairedSpot.Banner, Step(new(PairedSpot.Left, 3), 0, -1).Slot);
        Assert.Equal(2, Step(new(PairedSpot.Left, PairedSpot.Banner), 0, 1).Slot);
        Assert.Equal(PairedSpot.SpacesButton, Step(new(PairedSpot.Left, 27), 0, 1).Slot);
        Assert.Equal(PairedSpot.SpacesButton, Step(new(PairedSpot.Right, PairedSpot.SpacesButton), 1, 0).Slot);
        Assert.Equal(26, Step(new(PairedSpot.Left, PairedSpot.SpacesButton), 0, -1).Slot);
    }

    [Fact]
    public void LeftAndRightOnTheBannerWalkToItsArrowsAndOnToTheOtherSide()
    {
        var name = new PairedSpot(PairedSpot.Left, PairedSpot.Banner);
        Assert.Equal(PairedSpot.PrevArrow, Step(name, -1, 0).Slot);
        Assert.Equal(PairedSpot.NextArrow, Step(name, 1, 0).Slot);
        Assert.Equal(name, Step(name with { Slot = PairedSpot.PrevArrow }, 1, 0));
        Assert.Equal(name with { Slot = PairedSpot.PrevArrow }, Step(name with { Slot = PairedSpot.PrevArrow }, -1, 0)); // the far left edge stops
        Assert.Equal(new PairedSpot(PairedSpot.Right, PairedSpot.PrevArrow), Step(name with { Slot = PairedSpot.NextArrow }, 1, 0));
        Assert.Equal(name with { Slot = PairedSpot.NextArrow }, Step(name with { Slot = PairedSpot.NextArrow }, 1, 0, hasRight: false));
        Assert.Equal(new PairedSpot(PairedSpot.Left, PairedSpot.NextArrow), Step(new(PairedSpot.Right, PairedSpot.PrevArrow), -1, 0));
        Assert.Equal(0, Step(name with { Slot = PairedSpot.PrevArrow }, 0, 1).Slot);
        Assert.Equal(5, Step(name with { Slot = PairedSpot.NextArrow }, 0, 1).Slot);
    }

    [Fact]
    public void ZlAndZrWalkTheTabsRoundInALoop()
    {
        Assert.Equal(PairedCursorMode.Range, PairedStorage.Next(PairedCursorMode.Normal, 1));
        Assert.Equal(PairedCursorMode.Swap, PairedStorage.Next(PairedCursorMode.Range, 1));
        Assert.Equal(PairedCursorMode.Range, PairedStorage.Next(PairedCursorMode.Swap, -1));
        Assert.Equal(PairedCursorMode.Swap, PairedStorage.Next(PairedCursorMode.Normal, -1));
    }

    [Fact]
    public void ARectangleCoversEverySlotBetweenItsCorners()
    {
        Assert.Equal([7, 8, 9, 13, 14, 15], PairedStorage.Rectangle(15, 7));
        Assert.Equal([4], PairedStorage.Rectangle(4, 4));
    }

    [Theory]
    [InlineData(PairedSideKind.Bank, PairedSideKind.Game, PairedRoute.BankToGame)]
    [InlineData(PairedSideKind.Game, PairedSideKind.Bank, PairedRoute.GameToBank)]
    [InlineData(PairedSideKind.Home, PairedSideKind.Bank, PairedRoute.HomeToBank)]
    [InlineData(PairedSideKind.Bank, PairedSideKind.Home, PairedRoute.Refused)]
    [InlineData(PairedSideKind.Home, PairedSideKind.Home, PairedRoute.Refused)]
    [InlineData(PairedSideKind.Bank, PairedSideKind.Empty, PairedRoute.Refused)]
    public void RoutesFollowTheSides(PairedSideKind from, PairedSideKind to, PairedRoute route)
    {
        Assert.Equal(route, PairedStorage.Route(from, to));
        Assert.Equal(route == PairedRoute.Refused, PairedStorage.Refusal(from, to) is not null);
    }
}
