using Microsoft.EntityFrameworkCore;
using Modules.Coordinadora.Domain;
using Modules.Coordinadora.Infrastructure.Persistence;
using Modules.Quotations.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="IOrderDeletionBlockers"/> (tarjeta 606): una guía viva de Coordinadora (<c>Pending</c>,
/// <c>Created</c> o <c>Unknown</c>, los tres de <c>CoordinadoraShipment.IsLive</c>, que no está mapeado) o el pedido en manos de
/// la bodega (<c>HandedToOutbound</c>). Una reserva abierta sola no bloquea: la libera el evento del borrado.
///
/// No mira si el módulo está prendido: la guía y la salida existen aunque se apague, y negar el borrado es el lado seguro
/// porque anular sigue disponible.
/// </summary>
internal sealed class OrderDeletionBlockers(CoordinadoraDbContext coordinadora, WmsDbContext wms) : IOrderDeletionBlockers
{
    public async Task<bool> AnyAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        await coordinadora.Set<CoordinadoraShipment>().AsNoTracking().AnyAsync(
            shipment => shipment.TenantId == tenantId
                && shipment.OrderId == orderId
                && (shipment.Status == CoordinadoraShipmentStatus.Pending
                    || shipment.Status == CoordinadoraShipmentStatus.Created
                    || shipment.Status == CoordinadoraShipmentStatus.Unknown),
            cancellationToken)
        || await wms.DocumentStockStates.AsNoTracking().AnyAsync(
            state => state.TenantId == tenantId
                && state.DocumentType == InventoryDocumentTypes.Order
                && state.DocumentId == orderId
                && state.Status == DocumentStockStatus.HandedToOutbound,
            cancellationToken);
}
