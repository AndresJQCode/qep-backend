using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class FloorTests
{
    private static readonly DateTimeOffset Now = PosFixtures.Now;

    private static Floor NewFloor() => Floor.CreateDefault(PosFixtures.TenantId);

    private static Floor FloorWith(FloorLayoutInput layout)
    {
        var floor = NewFloor();
        floor.Replace(layout, NoneOccupied, Now);
        return floor;
    }

    private static RestaurantLayoutException Rejected(
        Floor floor, FloorLayoutInput layout, IReadOnlySet<Guid>? occupied = null) =>
        Assert.Throws<RestaurantLayoutException>(() => floor.Replace(layout, occupied ?? NoneOccupied, Now));

    [Fact]
    public void ANewFloorIsEighteenByTwelveWithVersionZero()
    {
        var floor = NewFloor();

        Assert.Equal(PosFixtures.TenantId, floor.TenantId);
        Assert.Equal((18m, 12m, 0L), (floor.WidthM, floor.LengthM, floor.Version));
        Assert.Empty(floor.Zones);
        Assert.Empty(floor.Tables);
        Assert.Empty(floor.Elements);
    }

    [Fact]
    public void ReplaceStoresTheLayoutInOrderAndBumpsTheVersion()
    {
        var floor = NewFloor();
        var zones = new[] { Zone(3m, 3m, name: "Terraza"), Zone(10m, 3m, name: "Barra") };
        var tables = new[] { Table("Mesa 2", 2m, 2m), Table("Mesa 1", 5m, 2m) };
        var elements = new[] { Element(FloorElementKind.Door, 9m, 12m), Element(FloorElementKind.Plant, 16m, 10m) };

        var changed = floor.Replace(Layout(tables, zones, elements, width: 20m, length: 15m), NoneOccupied, Now);

        Assert.True(changed);
        Assert.Equal((20m, 15m, 1L, Now), (floor.WidthM, floor.LengthM, floor.Version, floor.UpdatedAt));
        Assert.Equal(zones.Select(zone => zone.Id), floor.Zones.Select(zone => zone.Id));
        Assert.Equal(tables.Select(table => table.Id), floor.Tables.Select(table => table.Id));
        Assert.Equal(elements.Select(element => element.Id), floor.Elements.Select(element => element.Id));

        // Reordenar, quitar y agregar también es un cambio, y las que siguen son la misma instancia.
        var kept = floor.FindTable(tables[1].Id);
        var added = Table("Mesa 3", 8m, 2m);
        Assert.True(floor.Replace(Layout([tables[1], added], zones, elements, 20m, 15m), NoneOccupied, Now));
        Assert.Equal([tables[1].Id, added.Id], floor.Tables.Select(table => table.Id));
        Assert.Same(kept, floor.FindTable(tables[1].Id));
        Assert.Null(floor.FindTable(tables[0].Id));
        Assert.Equal(2L, floor.Version);
    }

    [Fact]
    public void AnIdenticalReplaceReturnsFalseAndKeepsTheVersion()
    {
        var table = Table("Mesa 1", 2m, 2m, rotation: 10m);
        var floor = FloorWith(Layout([table], [Zone(3m, 3m)], [Element(FloorElementKind.Bar, 9m, 9m)]));
        var zone = floor.Zones[0];
        var element = floor.Elements[0];
        var same = Layout(
            [table with { Name = " Mesa 1 ", RotationDeg = 370m, X = 2.0001m }],
            [new DiningZoneInput(zone.Id, zone.Name, zone.X, zone.Z, zone.WidthM, zone.DepthM, zone.FloorStyle)],
            [new FloorElementInput(
                element.Id, element.Kind, "  ", element.X, element.Z, element.WidthM, element.DepthM, element.RotationDeg)]);

        var changed = floor.Replace(same, NoneOccupied, Now.AddHours(1));

        Assert.False(changed);
        Assert.Equal((1L, Now), (floor.Version, floor.UpdatedAt));
    }

    [Theory]
    [InlineData(-90, 270)]
    [InlineData(360, 0)]
    [InlineData(359.999, 0)]
    public void RotationIsStoredBetweenZeroAndThreeSixty(double sent, double stored)
    {
        var floor = FloorWith(Layout([Table("Mesa 1", 2m, 2m, rotation: (decimal)sent)]));

        Assert.Equal((decimal)stored, floor.Tables[0].RotationDeg);
    }

    [Fact]
    public void TwoTablesWithTheSameNameAreRejected()
    {
        var second = Table(" mesa 1 ", 5m, 2m);

        var error = Rejected(NewFloor(), Layout([Table("Mesa 1", 2m, 2m), second]));

        Assert.Equal("restaurant.table.name_taken", error.Code);
        Assert.Equal("tables[1].name", Assert.Single(error.FieldErrors).Key);
        Assert.Equal(second.Id, error.ProblemExtensions["id"]);
    }

    [Fact]
    public void RemovingAnOccupiedTableIsRejected()
    {
        var table = Table("Mesa 1", 2m, 2m);
        var floor = FloorWith(Layout([table]));

        var error = Rejected(floor, Layout(), new HashSet<Guid> { table.Id });

        Assert.Equal("restaurant.table.in_use", error.Code);
        Assert.Equal(table.Id, error.ProblemExtensions["id"]);
    }

    [Fact]
    public void MovingAnOccupiedTableIsAccepted()
    {
        var table = Table("Mesa 1", 2m, 2m);
        var floor = FloorWith(Layout([table]));

        Assert.True(floor.Replace(Layout([table with { X = 6m }]), new HashSet<Guid> { table.Id }, Now));
        Assert.Equal(6m, floor.Tables[0].X);
    }

    [Fact]
    public void ATableOutsideTheRoomIsRejectedWithItsId()
    {
        var table = Table("Mesa 1", 17.9m, 2m);

        var error = Rejected(NewFloor(), Layout([table]));

        Assert.Equal("restaurant.layout.out_of_bounds", error.Code);
        Assert.Equal(table.Id, error.ProblemExtensions["id"]);
    }

    [Fact]
    public void AZoneOutsideTheRoomIsRejectedWithItsId()
    {
        var zone = Zone(17m, 3m);

        var error = Rejected(NewFloor(), Layout(zones: [zone]));

        Assert.Equal("restaurant.layout.out_of_bounds", error.Code);
        Assert.Equal(zone.Id, error.ProblemExtensions["id"]);
    }

    [Fact]
    public void AWallOnTheEdgeIsAccepted()
    {
        var floor = NewFloor();

        Assert.True(floor.Replace(
            Layout(elements: [Element(FloorElementKind.Wall, 9m, 0m, 18m, 0.14m)]), NoneOccupied, Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(FloorElementKind.Wall)]
    [InlineData(FloorElementKind.Bar)]
    [InlineData(FloorElementKind.Column)]
    [InlineData(FloorElementKind.Plant)]
    public void ATableOverAnObstacleIsRejected(FloorElementKind? kind)
    {
        var table = Table("Mesa 1", 2m, 2m);
        var other = Table("Mesa 2", 2.5m, 2m);
        var element = kind is { } value ? Element(value, 2.5m, 2m) : null;
        var layout = element is null ? Layout([table, other]) : Layout([table], elements: [element]);

        var error = Rejected(NewFloor(), layout);

        Assert.Equal("restaurant.layout.overlap", error.Code);
        Assert.Equal(table.Id, error.ProblemExtensions["id"]);
        Assert.Equal(element?.Id ?? other.Id, error.ProblemExtensions["otherId"]);
    }

    [Fact]
    public void ATableOverADoorAWindowOrAZoneIsAccepted()
    {
        var layout = Layout(
            [Table("Mesa 1", 2m, 2m)],
            [Zone(3m, 3m)],
            [Element(FloorElementKind.Door, 2m, 2m), Element(FloorElementKind.Window, 2m, 2m)]);

        Assert.True(NewFloor().Replace(layout, NoneOccupied, Now));
    }

    [Fact]
    public void TwoElementsMayOverlap()
    {
        var layout = Layout(elements: [Element(FloorElementKind.Wall, 2m, 2m), Element(FloorElementKind.Column, 2m, 2m)]);

        Assert.True(NewFloor().Replace(layout, NoneOccupied, Now));
    }

    [Fact]
    public void ARejectedReplaceChangesNothing()
    {
        var table = Table("Mesa 1", 2m, 2m);
        var floor = FloorWith(Layout([table]));
        var occupied = new HashSet<Guid> { table.Id };
        var broken = new[]
        {
            Layout([table, Table("Mesa 1", 8m, 2m)], width: 30m),
            Layout(width: 30m),
            Layout([table, Table("Mesa 2", 40m, 2m)], width: 30m),
            Layout([table, Table("Mesa 2", 2.5m, 2m)], width: 30m),
        };

        foreach (var layout in broken)
        {
            Rejected(floor, layout, occupied);

            Assert.Equal((18m, 12m, 1L), (floor.WidthM, floor.LengthM, floor.Version));
            var stored = Assert.Single(floor.Tables);
            Assert.Equal((table.Id, 2m), (stored.Id, stored.X));
        }
    }

    [Fact]
    public void TheFirstBrokenRuleWins()
    {
        var table = Table("Mesa 1", 2m, 2m);
        var floor = FloorWith(Layout([table]));
        var layout = Layout([Table("Mesa 2", 5m, 2m), Table("Mesa 2", 40m, 2m)]);

        var error = Rejected(floor, layout, new HashSet<Guid> { table.Id });

        Assert.Equal("restaurant.table.name_taken", error.Code);
    }
}
