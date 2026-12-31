using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class FloorGeometryTests
{
    private static FloorRect Rect(decimal x, decimal z, decimal width, decimal depth, decimal rotation = 0m) =>
        new(x, z, width, depth, rotation);

    [Fact]
    public void TouchingPiecesDoNotOverlap()
    {
        Assert.False(FloorGeometry.Overlaps(Rect(1m, 1m, 0.95m, 0.95m), Rect(1.95m, 1m, 0.95m, 0.95m)));
        Assert.False(FloorGeometry.Overlaps(Rect(0.1m, 1m, 0.1m, 0.1m), Rect(0.2m, 1m, 0.1m, 0.1m)));
    }

    [Fact]
    public void PiecesThatShareAreaOverlap() =>
        Assert.True(FloorGeometry.Overlaps(Rect(1m, 1m, 0.95m, 0.95m), Rect(1.90m, 1m, 0.95m, 0.95m)));

    [Fact]
    public void RotationMakesTwoPiecesOverlap()
    {
        var other = Rect(2m, 3m, 0.6m, 0.6m);

        Assert.False(FloorGeometry.Overlaps(Rect(2m, 2m, 2m, 0.6m), other));
        Assert.True(FloorGeometry.Overlaps(Rect(2m, 2m, 2m, 0.6m, 90m), other));
    }

    [Fact]
    public void RotatedPiecesWhoseBoxesOverlapMayNotTouch() =>
        Assert.False(FloorGeometry.Overlaps(Rect(2m, 2m, 2m, 0.2m, 45m), Rect(2.8m, 1.2m, 0.2m, 0.2m)));

    [Fact]
    public void APieceRotatedOutOfTheRoomIsNotInside()
    {
        Assert.True(FloorGeometry.IsInside(Rect(0.5m, 6m, 2m, 0.85m, 90m), 18m, 12m, RestaurantLimits.ContactToleranceM));
        Assert.False(FloorGeometry.IsInside(Rect(0.5m, 6m, 2m, 0.85m), 18m, 12m, RestaurantLimits.ContactToleranceM));
    }

    [Fact]
    public void AWallCenteredOnTheEdgeIsInsideWithTheEdgeTolerance()
    {
        var wall = Rect(9m, 0m, 18m, 0.14m);

        Assert.True(FloorGeometry.IsInside(wall, 18m, 12m, RestaurantLimits.EdgeToleranceM));
        Assert.False(FloorGeometry.IsInside(wall, 18m, 12m, RestaurantLimits.ContactToleranceM));
    }

    [Fact]
    public void TheLastZoneThatContainsTheCenterWins()
    {
        var first = Zone(4m, 4m);
        var second = Zone(6m, 4m, name: "Salón principal");
        var floor = Floor.CreateDefault(Guid.CreateVersion7());
        floor.Replace(Layout(zones: [first, second]), NoneOccupied, PosFixtures.Now);

        Assert.Equal(second.Id, FloorGeometry.ZoneOf(5m, 4m, floor.Zones));
        Assert.Equal(first.Id, FloorGeometry.ZoneOf(3m, 4m, floor.Zones));
        Assert.Equal(first.Id, FloorGeometry.ZoneOf(2m, 4m, floor.Zones));
        Assert.Null(FloorGeometry.ZoneOf(12m, 4m, floor.Zones));
    }
}
