using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) M-2 y M-3: dónde queda cada ubicación en el plano y de dónde sale un viaje.</summary>
public sealed class LayoutRouteIndexTests
{
    private static RoutePoint At(LayoutRouteIndex index, Guid location)
    {
        Assert.True(index.TryGet(location, out var stop));
        return stop.Point;
    }

    [Theory]
    [InlineData(0, 10.5, 20.5, 13.5, 20.5)]
    [InlineData(90, 10.5, 20.5, 10.5, 23.5)]
    public void ABinTakesItsPositionAlongTheRotatedLongAxis(int rotation, double firstX, double firstZ, double lastX, double lastZ)
    {
        var plan = new PlanBuilder();
        var rack = plan.Location("R1", LocationKind.Rack);
        var bins = Enumerable.Range(1, 4).Select(number => plan.Location($"B{number}", LocationKind.Bin, rack)).ToList();
        plan.Element(rack, 10, 20, width: 4, depth: 1, rotation: rotation, positions: 4);

        var index = plan.Index();

        Assert.Equal(new RoutePoint((decimal)firstX, (decimal)firstZ), At(index, bins[0]));
        Assert.Equal(new RoutePoint((decimal)lastX, (decimal)lastZ), At(index, bins[3]));
    }

    [Fact]
    public void AFloorBinTakesTheElementCenter()
    {
        var plan = new PlanBuilder();
        var zone = plan.Location("Z", LocationKind.Zone);
        var first = plan.Location("F1", LocationKind.Bin, zone);
        var second = plan.Location("F2", LocationKind.Bin, zone);
        plan.Element(zone, 2, 4, width: 6, depth: 2, kind: "Zone");

        var index = plan.Index();

        Assert.Equal(new RoutePoint(5, 5), At(index, first));
        Assert.Equal(new RoutePoint(5, 5), At(index, second));
        Assert.Equal(new RoutePoint(5, 5), At(index, zone));
    }

    [Fact]
    public void ALocationWithoutElementUpTheTreeIsOffRoute()
    {
        var plan = new PlanBuilder();
        var zone = plan.Location("Z", LocationKind.Zone);
        var rack = plan.Location("R1", LocationKind.Rack, zone);
        var firstLevel = plan.Location("N1", LocationKind.Level, rack);
        var secondLevel = plan.Location("N2", LocationKind.Level, rack);
        var upper = plan.Location("B1", LocationKind.Bin, secondLevel);
        var loose = plan.Location("LOOSE", LocationKind.Bin, zone);
        var virtualBin = plan.Location("VIRT", LocationKind.Bin, rack, isVirtual: true);
        plan.Element(rack, 0, 0, width: 2, depth: 1);

        var index = plan.Index();

        Assert.False(index.TryGet(loose, out _));
        Assert.False(index.TryGet(zone, out _));
        Assert.False(index.TryGet(virtualBin, out _));
        Assert.True(index.TryGet(upper, out var stop));
        Assert.Equal((2, zone, true), (stop.Level, stop.ZoneId!.Value, stop.InRackOrAisle));
        Assert.True(index.TryGet(firstLevel, out var node));
        Assert.Equal((1, new RoutePoint(1, 0.5m)), (node.Level, node.Point));
        Assert.True(index.TryGet(secondLevel, out var second));
        Assert.Equal(2, second.Level);
        Assert.False(plan.Index(withLayout: false).TryGet(upper, out _));
        Assert.False(plan.Index(withLayout: false).HasLayout);
    }

    [Fact]
    public void TheDepotIsThePackingStationThenADockThenTheCorner()
    {
        var plan = new PlanBuilder();
        var packing = plan.Location("EMPAQUE", LocationKind.Bin, role: LocationRole.Packing);
        plan.Element(null, 20, 0, width: 2, depth: 2, kind: "Dock", name: "Muelle B");
        plan.Element(null, 30, 0, width: 2, depth: 2, kind: "Dock", name: "Muelle A");

        Assert.Equal(new RoutePoint(31, 1), plan.Index().Depot);

        plan.Element(packing, 4, 6, width: 2, depth: 2, kind: "Zone");

        Assert.Equal(new RoutePoint(5, 7), plan.Index().Depot);
        Assert.Equal(new RoutePoint(0, 0), new PlanBuilder().Index().Depot);
    }

    [Fact]
    public void TheDepotIsTheCenterOfAStation()
    {
        var plan = new PlanBuilder();
        var packing = plan.Location("PACK-1", LocationKind.Bin, role: LocationRole.Packing);
        plan.Element(null, 20, 0, width: 2, depth: 2, kind: "Dock", name: "Muelle A");
        plan.Element(packing, 4, 6, width: 2, depth: 1, kind: "Station");

        Assert.Equal(new RoutePoint(5, 6.5m), plan.Index().Depot);
    }

    [Fact]
    public void AnAisleGoesFromTheFirstToTheLastOfItsLeaves()
    {
        var plan = new PlanBuilder();
        var aisle = plan.Location("P1", LocationKind.Aisle);
        var left = plan.Location("R1", LocationKind.Rack, aisle);
        var right = plan.Location("R2", LocationKind.Rack, aisle);
        var leftBins = new[] { plan.Location("A1", LocationKind.Bin, left), plan.Location("A2", LocationKind.Bin, left) };
        var rightBins = new[] { plan.Location("C1", LocationKind.Bin, right), plan.Location("C2", LocationKind.Bin, right) };
        // Dos estanterías enfrentadas, largas en z: el eje del pasillo corre en z, por el medio.
        plan.Element(left, 0, 0, width: 1, depth: 10, positions: 2);
        plan.Element(right, 3, 0, width: 1, depth: 10, positions: 2);

        var index = plan.Index();

        Assert.True(index.TryGet(leftBins[0], out var stop));
        Assert.True(index.TryGet(rightBins[1], out var other));
        Assert.Equal(stop.AisleKey, other.AisleKey);
        var span = index.Aisles[stop.AisleKey];
        Assert.Equal(new RoutePoint(2, 2.5m), span.Low);
        Assert.Equal(new RoutePoint(2, 7.5m), span.High);
        Assert.Equal(new RoutePoint(0.5m, 5), span.Center);
    }
}
