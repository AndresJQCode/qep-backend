using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec T6 D-14: una bodega recibe pedidos de salida sólo si tiene dónde entregar lo recogido, una estación de empaque física y activa.</summary>
internal static class OutboundPackingStations
{
    public static bool HasActive(Warehouse warehouse)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        return warehouse.Locations.Any(location =>
            location.Role == LocationRole.Packing && location.Status == LocationStatus.Active && !location.IsVirtual);
    }
}
