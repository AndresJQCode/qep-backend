using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.2 y §6.3: puntos del plano, origen, distancia y niveles cómodos.</summary>
public sealed class RelocationGeometryTests
{
    private static LayoutElementDto Element(
        string kind = "Rack",
        decimal x = 0,
        decimal z = 0,
        decimal width = 9,
        decimal depth = 1,
        decimal height = 2,
        decimal rotation = 0,
        int? levels = null,
        int? positions = null,
        Guid? id = null) =>
        new(id ?? Guid.NewGuid(), kind, null, "E", x, z, width, depth, height, rotation, levels, positions);

    private static LayoutLeaf Leaf(
        LayoutElementDto element, int level = 1, int position = 1, LocationRole role = LocationRole.Storage, Guid? id = null)
    {
        var locationId = id ?? Guid.NewGuid();
        var location = new LayoutLocationFact(
            locationId, null, "B", "BOG/" + locationId, LocationKind.Bin, role, LocationStatus.Active, false, true, null, null, null);
        return new LayoutLeaf(location, element.Id, level, position, [], 0, 0, 0, [], LayoutDisplayState.Available, 0, null, null, null);
    }

    private static LayoutDto Layout(params LayoutElementDto[] elements) => new(1, new LayoutBuildingDto(50, 50, 8), elements);

    [Fact]
    public void TheCenterOfAnUnrotatedElementIsItsMiddle() =>
        Assert.Equal(new RelocationPoint(14.5m, 21m), RelocationGeometry.CenterOf(Element(x: 10, z: 20, width: 9, depth: 2)));

    [Fact]
    public void BinsSpreadAlongTheRackInPositionOrder()
    {
        var rack = Element(x: 10, z: 20, width: 9, depth: 2);

        var points = Enumerable.Range(1, 3).Select(position => RelocationGeometry.LeafPoint(rack, position, 3)).ToList();

        Assert.Equal([new(11.5m, 21m), new(14.5m, 21m), new(17.5m, 21m)], points);
    }

    [Theory]
    [InlineData(90, 4.5, -2)]
    [InlineData(180, 7.5, 1)]
    [InlineData(270, 4.5, 4)]
    [InlineData(-90, 4.5, 4)]
    [InlineData(360, 1.5, 1)]
    public void ARightAngleRotationIsExact(int rotation, double x, double z)
    {
        // Centro (4.5, 1) y la primera de tres posiciones: desplazamiento local u = -3.
        var rack = Element(width: 9, depth: 2, rotation: rotation);

        Assert.Equal(new RelocationPoint((decimal)x, (decimal)z), RelocationGeometry.LeafPoint(rack, 1, 3));
    }

    [Fact]
    public void AnyRotationIsRoundedToMillimetres()
    {
        var rack = Element(width: 9, depth: 2, rotation: 45);

        // u = -3; cos 45 = sin 45 = 0.70710678…
        Assert.Equal(new RelocationPoint(2.379m, -1.121m), RelocationGeometry.LeafPoint(rack, 1, 3));
    }

    [Fact]
    public void ABinOfAZoneOrADockSitsAtTheCenterOfItsElement()
    {
        Assert.Equal(new RelocationPoint(4.5m, 0.5m), RelocationGeometry.LeafPoint(Element("Zone", rotation: 30), 3, 3));
        Assert.Equal(new RelocationPoint(4.5m, 0.5m), RelocationGeometry.LeafPoint(Element("Dock"), 1, 3));
    }

    [Fact]
    public void DistanceIsTheRectilinearMinimumToAnOrigin()
    {
        var distance = RelocationGeometry.DistanceTo(new RelocationPoint(2, 3), [new(10, 10), new(0, 0.5m)]);

        Assert.Equal(4.5m, distance);
    }

    [Fact]
    public void TheOriginFallsBackFromPackingToShippingToDockToTheCorner()
    {
        var floor = Element("Zone", x: 10, z: 10, width: 2, depth: 2);
        var dock = Element("Dock", x: 20, z: 0, width: 4, depth: 2);
        var rack = Element();
        var storage = Leaf(rack);
        var packing = Leaf(floor, role: LocationRole.Packing);
        var shipping = Leaf(floor, role: LocationRole.Shipping);

        var withPacking = RelocationGeometry.OriginsOf(Layout(floor, dock, rack), [storage, shipping, packing]);
        var withShipping = RelocationGeometry.OriginsOf(Layout(floor, dock, rack), [storage, shipping]);
        var withDock = RelocationGeometry.OriginsOf(Layout(floor, dock, rack), [storage]);
        var bare = RelocationGeometry.OriginsOf(Layout(rack), [storage]);

        Assert.Equal("Packing", withPacking.TravelOrigin);
        Assert.Equal([new RelocationPoint(11, 11)], withPacking.Points);
        Assert.Equal("Shipping", withShipping.TravelOrigin);
        Assert.Equal([new RelocationPoint(11, 11)], withShipping.Points);
        Assert.Equal("Dock", withDock.TravelOrigin);
        Assert.Equal([new RelocationPoint(22, 1)], withDock.Points);
        Assert.Equal("BuildingCorner", bare.TravelOrigin);
        Assert.Equal([new RelocationPoint(0, 0)], bare.Points);
    }

    [Fact]
    public void AStationIsThePackingOrigin()
    {
        var station = Element("Station", x: 4, z: 6, width: 2, depth: 1);
        var dock = Element("Dock", x: 20, z: 0, width: 4, depth: 2);

        var origins = RelocationGeometry.OriginsOf(Layout(station, dock), [Leaf(station, role: LocationRole.Packing)]);

        Assert.Equal("Packing", origins.TravelOrigin);
        Assert.Equal([new RelocationPoint(5, 6.5m)], origins.Points);
    }

    [Theory]
    [InlineData(2, 5, 4, true)]
    [InlineData(2, 5, 5, false)]
    [InlineData(6, 4, 2, true)]
    [InlineData(6, 4, 3, false)]
    [InlineData(3.2, 2, 2, false)]
    public void ComfortLevelsAreThoseWhoseBaseIsBelowOnePointSixMetres(double height, int levels, int level, bool comfortable)
    {
        Assert.Equal(1.6m, RelocationGeometry.ComfortMaxBaseHeightM);
        Assert.Equal(comfortable, RelocationGeometry.IsComfortable(Element(height: (decimal)height), level, levels));
    }

    [Fact]
    public void AZoneBinIsAlwaysComfortable() =>
        Assert.True(RelocationGeometry.IsComfortable(Element("Zone", height: 10), 5, 5));

    [Fact]
    public void MissingLevelsOrPositionsComeFromTheBinsOfTheElement()
    {
        var derived = Element(width: 9, depth: 2, height: 6);
        var low = Leaf(derived, level: 1, position: 1);
        var second = Leaf(derived, level: 1, position: 3);
        var top = Leaf(derived, level: 4, position: 1);
        var declared = Element(x: 100, width: 9, depth: 2, height: 6, levels: 2, positions: 9);
        var alone = Leaf(declared, level: 1, position: 1);

        var placed = RelocationGeometry.Place(Layout(derived, declared), [low, second, top, alone]);

        // Nivel 1: dos huecos según la mayor posición (3) → x 1.5 y 7.5; nivel 4: un solo hueco → el centro.
        Assert.Equal(new RelocationPoint(1.5m, 1m), placed.ByLocation[low.Location.Id].Point);
        Assert.Equal(new RelocationPoint(7.5m, 1m), placed.ByLocation[second.Location.Id].Point);
        Assert.Equal(new RelocationPoint(4.5m, 1m), placed.ByLocation[top.Location.Id].Point);
        // Con cuatro niveles derivados de las hojas, el 4 queda a 4.5 m: no es cómodo.
        Assert.True(placed.ByLocation[low.Location.Id].Comfortable);
        Assert.False(placed.ByLocation[top.Location.Id].Comfortable);
        // Lo declarado manda sobre lo derivado.
        Assert.Equal(new RelocationPoint(100.5m, 1m), placed.ByLocation[alone.Location.Id].Point);
        Assert.Equal("BuildingCorner", placed.TravelOrigin);
        Assert.Equal(101.5m, placed.ByLocation[alone.Location.Id].DistanceM);
    }
}
