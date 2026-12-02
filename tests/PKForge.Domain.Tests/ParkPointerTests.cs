using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>The pad's pointer in the Poképark: the D-pad goes to the nearest thing that way.</summary>
public sealed class ParkPointerTests
{
    private static readonly ParkPointerTarget[] Park =
    [
        new("pikachu", 100, 100),
        new("east-near", 140, 104),
        new("east-far", 220, 100),
        new("north", 100, 40),
        new("south-east", 150, 160),
        new("statue", 30, 100),
    ];

    [Theory]
    [InlineData(1, 0, "east-near")]
    [InlineData(-1, 0, "statue")]
    [InlineData(0, -1, "north")]
    [InlineData(0, 1, "south-east")]
    public void EachDirectionGoesToTheNearestThatWay(int dx, int dy, string expected)
    {
        Assert.Equal(expected, ParkPointer.Next(100, 100, dx, dy, Park, current: "pikachu")?.Id);
    }

    [Fact]
    public void StraightAheadBeatsCloserButFarOffToTheSide()
    {
        ParkPointerTarget[] targets = [new("aside", 120, 140), new("ahead", 160, 100)];
        Assert.Equal("ahead", ParkPointer.Next(100, 100, 1, 0, targets)?.Id);
    }

    [Fact]
    public void NothingThatWayIsNull()
    {
        Assert.Null(ParkPointer.Next(100, 100, 0, -1, [new("below", 100, 150)]));
        Assert.Null(ParkPointer.Next(100, 100, 1, 0, []));
        Assert.Null(ParkPointer.Next(100, 100, 0, 0, Park));
    }

    [Fact]
    public void ItRestsOnTheNearestWithinReach()
    {
        Assert.Equal("pikachu", ParkPointer.Under(105, 103, Park)?.Id);
        Assert.Null(ParkPointer.Under(60, 60, Park));
    }
}
