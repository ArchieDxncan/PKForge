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
    public void APartySideHasOnlyThePartysRow()
    {
        static PairedSpot P(PairedSpot at, int dx, int dy) => PairedStorage.Step(at, dx, dy, hasRight: true, rightParty: true);
        // Crossing over from any row of the Bank lands on the party's row.
        Assert.Equal(new PairedSpot(PairedSpot.Right, PairedStorage.PartyCell(0)), P(new(PairedSpot.Left, 5), 1, 0));
        Assert.Equal(new PairedSpot(PairedSpot.Right, PairedStorage.PartyCell(0)), P(new(PairedSpot.Left, 29), 1, 0));
        // Up and Down leave the row; coming back lands on it.
        var second = new PairedSpot(PairedSpot.Right, PairedStorage.PartyCell(1));
        Assert.Equal(PairedSpot.Banner, P(second, 0, -1).Slot);
        Assert.Equal(PairedSpot.SpacesButton, P(second, 0, 1).Slot);
        Assert.Equal(PairedStorage.PartyRow, P(new(PairedSpot.Right, PairedSpot.Banner), 0, 1).Slot / PairedStorage.Columns);
        Assert.Equal(PairedStorage.PartyRow, P(new(PairedSpot.Right, PairedSpot.SpacesButton), 0, -1).Slot / PairedStorage.Columns);
        // Left off the party's first member goes back to the Bank's same row; Right stops at the sixth.
        Assert.Equal(new PairedSpot(PairedSpot.Left, PairedStorage.PartyCell(5)), P(new(PairedSpot.Right, PairedStorage.PartyCell(0)), -1, 0));
        Assert.Equal(PairedStorage.PartyCell(5), P(new(PairedSpot.Right, PairedStorage.PartyCell(5)), 1, 0).Slot);
        Assert.Equal(1, PairedStorage.PartyIndex(PairedStorage.PartyCell(1)));
        Assert.Equal(-1, PairedStorage.PartyIndex(3));
    }

    [Fact]
    public void ALiftedGroupKeepsItsShapeAndRefusesToHangOffTheBox()
    {
        // An L of three lifted with the cursor on its corner (slot 7), put down two to the right.
        Assert.Equal([2, 8, 9], PairedStorage.Shifted([0, 6, 7], anchor: 7, cursor: 9));
        // Its left column would fall off the left edge.
        Assert.Null(PairedStorage.Shifted([0, 6, 7], anchor: 7, cursor: 6));
        // A row sliding right by one moves its far end first.
        var from = new[] { 0, 1, 2 };
        var to = PairedStorage.Shifted(from, 2, 3)!;
        Assert.Equal([2, 1, 0], PairedStorage.MoveOrder(from, to));
        Assert.Equal([0, 1, 2], PairedStorage.MoveOrder(to, from));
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
    [InlineData(PairedSideKind.Bank, PairedSideKind.Pokeldn, PairedRoute.BankToPokeldn)]
    [InlineData(PairedSideKind.Pokeldn, PairedSideKind.Bank, PairedRoute.PokeldnToBank)]
    [InlineData(PairedSideKind.Pokeldn, PairedSideKind.Pokeldn, PairedRoute.WithinPokeldn)]
    [InlineData(PairedSideKind.Game, PairedSideKind.Pokeldn, PairedRoute.Refused)]
    [InlineData(PairedSideKind.Bank, PairedSideKind.Home, PairedRoute.Refused)]
    [InlineData(PairedSideKind.Home, PairedSideKind.Home, PairedRoute.Refused)]
    [InlineData(PairedSideKind.Bank, PairedSideKind.Empty, PairedRoute.Refused)]
    public void RoutesFollowTheSides(PairedSideKind from, PairedSideKind to, PairedRoute route)
    {
        Assert.Equal(route, PairedStorage.Route(from, to));
        Assert.Equal(route == PairedRoute.Refused, PairedStorage.Refusal(from, to) is not null);
    }

    [Theory]
    [InlineData(30, 6, 5)]
    [InlineData(20, 4, 5)] // a Game Boy save's box
    [InlineData(25, 5, 5)] // Let's Go's
    [InlineData(0, 6, 5)]
    public void A_box_fills_the_block_its_size_makes(int size, int columns, int rows)
    {
        Assert.Equal(new BoxShape(columns, rows), BoxShape.For(size));
    }

    [Fact]
    public void A_Game_Boy_box_maps_its_20_slots_to_4_across_and_5_down()
    {
        var shape = BoxShape.For(20);

        Assert.Equal(0, shape.SlotOf(0));
        Assert.Equal(3, shape.SlotOf(3));
        Assert.Equal(-1, shape.SlotOf(4)); // past its fourth column
        Assert.Equal(-1, shape.SlotOf(5));
        Assert.Equal(4, shape.SlotOf(6));
        Assert.Equal(19, shape.SlotOf(27)); // the last row's fourth
        Assert.Equal(-1, shape.SlotOf(28));
        Assert.Equal(Enumerable.Range(0, 20), Enumerable.Range(0, 20).Select(slot => shape.SlotOf(shape.CellOf(slot))));
        Assert.Equal(-1, shape.CellOf(20));
    }

    [Fact]
    public void The_cursor_stays_on_a_Game_Boy_box()
    {
        var shape = BoxShape.For(20);
        var right = PairedSpot.Right;

        // Right from its last column stays; Down from its last row goes to the button under it.
        Assert.Equal(new PairedSpot(right, 3), PairedStorage.Step(new PairedSpot(right, 3), 1, 0, true, rightShape: shape));
        Assert.Equal(new PairedSpot(right, PairedSpot.SpacesButton), PairedStorage.Step(new PairedSpot(right, 27), 0, 1, true, rightShape: shape));
        // Over from the Bank's bottom row it lands on the box's bottom row; the banner's › arrow drops onto its last column.
        Assert.Equal(new PairedSpot(right, 24), PairedStorage.Step(new PairedSpot(PairedSpot.Left, 29), 1, 0, true, rightShape: shape));
        Assert.Equal(new PairedSpot(right, 3), PairedStorage.Step(new PairedSpot(right, PairedSpot.NextArrow), 0, 1, true, rightShape: shape));
        // Up from the button comes back inside the box.
        Assert.True(shape.Has(PairedStorage.Step(new PairedSpot(right, PairedSpot.SpacesButton), 0, -1, true, rightShape: shape).Slot));
    }

    [Fact]
    public void The_Transfer_Bank_only_copies_out_to_the_Bank()
    {
        Assert.Equal(PairedRoute.TransferToBank, PairedStorage.Route(PairedSideKind.Transfer, PairedSideKind.Bank));
        Assert.Equal(PairedRoute.Refused, PairedStorage.Route(PairedSideKind.Transfer, PairedSideKind.Transfer));
        Assert.Equal(PairedRoute.Refused, PairedStorage.Route(PairedSideKind.Bank, PairedSideKind.Transfer));
        Assert.NotNull(PairedStorage.Refusal(PairedSideKind.Bank, PairedSideKind.Transfer));
        Assert.Null(PairedStorage.Refusal(PairedSideKind.Transfer, PairedSideKind.Bank));
    }
}
