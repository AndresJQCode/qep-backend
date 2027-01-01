using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>La estantería que se cuenta, su bodega y las ubicaciones que físicamente cuelgan de ella.</summary>
public sealed record RfidCountRackScope(Warehouse Warehouse, Location Rack, IReadOnlyList<Guid> LocationIds);

public static class RfidCountRack
{
    /// <summary>La estantería se busca dentro de la bodega del tenant, así que la de otra empresa o de otra bodega no existe: el mismo
    /// 404 que una inventada.</summary>
    public static async Task<RfidCountRackScope> ResolveAsync(
        IWarehouseRepository warehouses, Guid tenantId, Guid warehouseId, Guid locationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouses);

        var warehouse = await warehouses.GetAsync(tenantId, new WarehouseId(warehouseId), cancellationToken)
            ?? throw WmsNotFound.Warehouse(warehouseId);
        var rack = warehouse.FindLocation(new LocationId(locationId)) ?? throw WmsNotFound.Location(locationId);
        if (rack.Kind != LocationKind.Rack)
        {
            throw new WmsDomainException(WmsErrorCodes.RfidCountLocationNotRack, "La ubicación no es una estantería.");
        }

        return new RfidCountRackScope(
            warehouse, rack, [.. warehouse.PhysicalSubtreeOf(rack.Id).Select(location => location.Id.Value)]);
    }

    /// <summary>Cada ubicación de <c>placements</c>, en el orden del cuerpo y cortando en la primera que falle: tiene que ser un slot
    /// (<c>Bin</c>) de la estantería. La que no existe en la bodega es el mismo 404 que una inventada.</summary>
    public static void EnsureSlots(RfidCountRackScope scope, IEnumerable<Guid> locationIds)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(locationIds);

        foreach (var locationId in locationIds)
        {
            var location = scope.Warehouse.FindLocation(new LocationId(locationId)) ?? throw WmsNotFound.Location(locationId);
            if (location.Kind != LocationKind.Bin || !scope.LocationIds.Contains(locationId))
            {
                throw new WmsDomainException(
                    WmsErrorCodes.RfidCountSlotNotInRack,
                    $"La ubicación {location.Code} no es un slot de la estantería {scope.Rack.Code}.");
            }
        }
    }
}
