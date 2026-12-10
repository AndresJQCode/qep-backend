using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-06 (plano de la bodega, rebanada 2) §2.2: pivote de la esquina mínima, dentro del edificio y cruces por ejes separadores.</summary>
public sealed class LayoutGeometryTests
{
    private const double Epsilon = 1e-9;

    private static readonly LayoutBuilding Building = new(10m, 10m, 5m);

    private static LayoutFootprint Box(
        decimal x, decimal z, decimal width, decimal depth, decimal height = 1m, decimal rotation = 0m) =>
        new(x, z, width, depth, height, rotation);

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(30)]
    public void CornersPutTheMinimumOfTheTurnedFootprintAtXz(int rotation)
    {
        var corners = LayoutGeometry.Corners(Box(2m, 5m, 20m, 1.2m, rotation: rotation));

        Assert.Equal(4, corners.Count);
        Assert.Equal(2d, corners.Min(corner => corner.X), Epsilon);
        Assert.Equal(5d, corners.Min(corner => corner.Z), Epsilon);
    }

    [Fact]
    public void ANinetyDegreeTurnRunsTheLengthTowardsPositiveZ()
    {
        // El mismo caso que studio-scene-model.test.ts del frontend: x 2, z 5, largo 20, fondo 1,2.
        var corners = LayoutGeometry.Corners(Box(2m, 5m, 20m, 1.2m, rotation: 90m));

        Assert.Equal(3.2d, corners.Max(corner => corner.X), Epsilon);
        Assert.Equal(25d, corners.Max(corner => corner.Z), Epsilon);
    }

    [Fact]
    public void AnElementTouchingTheWallFitsAndOneMillimetreOutDoesNot()
    {
        Assert.True(LayoutGeometry.FitsIn(Building, Box(0m, 0m, 10m, 10m)));
        Assert.True(LayoutGeometry.FitsIn(Building, Box(-0.0005m, 0m, 1m, 1m)));
        Assert.False(LayoutGeometry.FitsIn(Building, Box(-0.001m, 0m, 1m, 1m)));
        Assert.False(LayoutGeometry.FitsIn(Building, Box(9.001m, 0m, 1m, 1m)));
        Assert.False(LayoutGeometry.FitsIn(Building, Box(0m, 9.001m, 1m, 1m)));
    }

    [Fact]
    public void ATurnedElementIsCheckedByItsTurnedFootprint()
    {
        // 90° con largo 8: corre hacia +z, así que en z = 5 ya no cabe (5 + 8 > 10) y en z = 2 sí.
        Assert.True(LayoutGeometry.FitsIn(Building, Box(1m, 2m, 8m, 1m, rotation: 90m)));
        Assert.False(LayoutGeometry.FitsIn(Building, Box(1m, 5m, 8m, 1m, rotation: 90m)));
    }

    [Fact]
    public void ATallerElementThanTheBuildingDoesNotFit()
    {
        Assert.True(LayoutGeometry.FitsIn(Building, Box(1m, 1m, 1m, 1m, height: 5m)));
        Assert.False(LayoutGeometry.FitsIn(Building, Box(1m, 1m, 1m, 1m, height: 5.001m)));
    }

    [Fact]
    public void RacksSharingAnEdgeDoNotOverlap()
    {
        Assert.False(LayoutGeometry.Overlaps(Box(0m, 0m, 2m, 1m), Box(2m, 0m, 2m, 1m)));
        Assert.False(LayoutGeometry.Overlaps(Box(0m, 0m, 2m, 1m), Box(0m, 1m, 2m, 1m)));
        Assert.True(LayoutGeometry.Overlaps(Box(0m, 0m, 2m, 1m), Box(1.5m, 0m, 2m, 1m)));
    }

    [Fact]
    public void TurnedRacksThatCrossOverlap()
    {
        var straight = Box(0m, 0m, 10m, 1m);
        var diagonal = Box(2m, -2m, 6m, 0.5m, rotation: 45m);

        Assert.True(LayoutGeometry.Overlaps(straight, diagonal));
        Assert.True(LayoutGeometry.Overlaps(diagonal, straight));
    }

    [Fact]
    public void TurnedRacksWhoseBoundingBoxesMeetButNotTheirFootprintsDoNotOverlap()
    {
        // Dos tiras paralelas a 45°: sus cajas alineadas a los ejes se pisan, pero las tiras están a ~1,06 m una de otra.
        var first = Box(0m, 0m, 4m, 0.5m, rotation: 45m);
        var second = Box(1.5m, 0m, 4m, 0.5m, rotation: 45m);

        var firstCorners = LayoutGeometry.Corners(first);
        var secondCorners = LayoutGeometry.Corners(second);
        Assert.True(firstCorners.Max(corner => corner.X) > secondCorners.Min(corner => corner.X));
        Assert.False(LayoutGeometry.Overlaps(first, second));
    }

    [Fact]
    public void AZoneNeverCollidesWithARackButZonesCollideWithEachOther()
    {
        Assert.False(LayoutGeometry.Collides(LayoutElementKind.Zone, LayoutElementKind.Rack));
        Assert.False(LayoutGeometry.Collides(LayoutElementKind.Rack, LayoutElementKind.Zone));
        Assert.False(LayoutGeometry.Collides(LayoutElementKind.Zone, LayoutElementKind.Dock));
        Assert.True(LayoutGeometry.Collides(LayoutElementKind.Zone, LayoutElementKind.Zone));
        Assert.True(LayoutGeometry.Collides(LayoutElementKind.Rack, LayoutElementKind.Rack));
        Assert.True(LayoutGeometry.Collides(LayoutElementKind.Rack, LayoutElementKind.Dock));
        Assert.True(LayoutGeometry.Collides(LayoutElementKind.Dock, LayoutElementKind.Rack));
        Assert.True(LayoutGeometry.Collides(LayoutElementKind.Dock, LayoutElementKind.Dock));
    }

    [Theory]
    [InlineData(LayoutElementKind.Rack, true)]
    [InlineData(LayoutElementKind.Dock, true)]
    [InlineData(LayoutElementKind.Station, true)]
    [InlineData(LayoutElementKind.Zone, false)]
    public void AStationCollidesWithRacksDocksAndStationsButNotWithZones(LayoutElementKind other, bool collides)
    {
        Assert.Equal(collides, LayoutGeometry.Collides(LayoutElementKind.Station, other));
        Assert.Equal(collides, LayoutGeometry.Collides(other, LayoutElementKind.Station));
    }

    [Fact]
    public void TheExceptionsCarryTheirCodeAndExtensions()
    {
        var elementId = Guid.NewGuid();
        var otherId = Guid.NewGuid();

        var outside = new LayoutOutOfBuildingException(elementId, "Estantería 1");
        var overlap = new LayoutOverlapException(elementId, "Estantería 1", otherId, "Estantería 2");
        var inUse = new LayoutElementInUseException(elementId, "Estantería 1");
        var tooMany = new LayoutTooManyLocationsException(6000, 5000);

        Assert.Equal("wms.layout.out_of_building", outside.Code);
        Assert.Equal(elementId, outside.ProblemExtensions["elementId"]);
        Assert.Equal("wms.layout.overlap", overlap.Code);
        Assert.Equal(otherId, overlap.ProblemExtensions["otherElementId"]);
        Assert.Equal("Estantería 2", overlap.ProblemExtensions["otherElementName"]);
        Assert.Equal("wms.layout.element_in_use", inUse.Code);
        Assert.Equal("wms.layout.too_many_locations", tooMany.Code);
        Assert.Equal(6000L, tooMany.ProblemExtensions["locationCount"]);
        Assert.Equal(5000, tooMany.ProblemExtensions["maxLocations"]);
    }
}
