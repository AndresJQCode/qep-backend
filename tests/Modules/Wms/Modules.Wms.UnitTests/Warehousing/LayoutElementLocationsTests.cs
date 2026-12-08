using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (mesa de trabajo) criterio 5: la regla de qué ubicación acepta cada tipo de elemento, la misma para
/// guardar el plano y para listar las ubicaciones de las mesas.</summary>
public sealed class LayoutElementLocationsTests
{
    [Theory]
    [InlineData(LocationKind.Bin, LocationRole.Packing, false, true)]
    [InlineData(LocationKind.Bin, LocationRole.Storage, false, false)]
    [InlineData(LocationKind.Bin, LocationRole.Handling, false, false)]
    [InlineData(LocationKind.Dock, LocationRole.Packing, false, false)]
    [InlineData(LocationKind.Zone, LocationRole.Packing, false, false)]
    [InlineData(LocationKind.Bin, LocationRole.Packing, true, false)]
    public void AStationOnlyAcceptsANonVirtualPackingBin(LocationKind kind, LocationRole role, bool isVirtual, bool accepted) =>
        Assert.Equal(accepted, LayoutElementLocations.Accepts(LayoutElementKind.Station, kind, role, isVirtual));

    [Theory]
    [InlineData(LayoutElementKind.Rack, LocationKind.Rack, false, true)]
    [InlineData(LayoutElementKind.Zone, LocationKind.Zone, false, true)]
    [InlineData(LayoutElementKind.Dock, LocationKind.Dock, false, true)]
    [InlineData(LayoutElementKind.Rack, LocationKind.Zone, false, false)]
    [InlineData(LayoutElementKind.Dock, LocationKind.Bin, false, false)]
    [InlineData(LayoutElementKind.Rack, LocationKind.Rack, true, false)]
    [InlineData(LayoutElementKind.Zone, LocationKind.Zone, true, false)]
    [InlineData(LayoutElementKind.Dock, LocationKind.Dock, true, false)]
    public void RackZoneAndDockAcceptTheirOwnKind(LayoutElementKind element, LocationKind kind, bool isVirtual, bool accepted) =>
        Assert.Equal(accepted, LayoutElementLocations.Accepts(element, kind, LocationRole.Storage, isVirtual));
}
