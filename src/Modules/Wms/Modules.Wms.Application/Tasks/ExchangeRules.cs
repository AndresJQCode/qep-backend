using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Lo que comparten <c>confirm</c> y <c>short</c> sobre una línea de <c>Exchange</c> (spec T7 §5.4 tabla de políticas y §5.10).</summary>
public static class ExchangeRules
{
    /// <summary>El estado con que queda el stock en <paramref name="to"/>: el de <see cref="TaskTypePolicy.DestinationStatus(WarehouseTaskType, StockStatus)"/>
    /// salvo en una <c>Exchange</c>, que mira el rol del destino (cuarentena → <c>Quarantine</c>). Los demás tipos no cargan la bodega.</summary>
    public static async Task<StockStatus> DestinationStatusAsync(
        IWarehouseRepository warehouses, WarehouseTask task, WarehouseTaskLine line, Guid to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouses);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(line);
        if (task.Type != WarehouseTaskType.Exchange)
        {
            return TaskTypePolicy.DestinationStatus(task.Type, line.StockStatus);
        }

        var warehouse = await warehouses.GetAsync(task.TenantId, task.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(task.WarehouseId.Value);
        var role = warehouse.FindLocation(new LocationId(to))?.Role ?? LocationRole.Storage;
        return TaskTypePolicy.DestinationStatus(task.Type, line.StockStatus, role);
    }

    /// <summary>
    /// §5.10 paso 5 y §6.2: lo que la línea «traer» de una <c>Exchange</c> no encontró en el bin del pick se suelta como el faltante de un <c>Pick</c>:
    /// la fila que sigue en el bin (la de la línea, que ya siguió al resto si algo viajó) se cierra, vuelve a ser demanda y baja lo entregado y lo
    /// asignado de su línea del pedido (<see cref="OutboundOrder.ReleaseFromPacking"/>: lo que faltó ya contaba como entregado en empaque). Devuelve lo
    /// soltado por clave, en positivo, para el <see cref="ReservationShift"/> negativo del alocador.
    /// </summary>
    public static async Task<IReadOnlyDictionary<StockKey, decimal>> ReleaseUnbroughtAsync(
        IOutboundReservations reservations,
        IDemandReservations demandReservations,
        OutboundOrder order,
        WarehouseTaskLine line,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reservations);
        ArgumentNullException.ThrowIfNull(demandReservations);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(line);
        var releases = new Dictionary<StockKey, decimal>();
        if (line.ReservationId is not { } reservationId)
        {
            return releases;
        }

        // Rastreadas: la fila del resto que el ledger acaba de partir todavía no está en la base.
        var held = await reservations.GetManyAsync(order.TenantId, [reservationId], cancellationToken);
        if (!held.TryGetValue(reservationId, out var row)
            || row.Status != ReservationStatus.Open
            || row.LocationId != line.FromLocationId.Value
            || order.Lines.FirstOrDefault(candidate => candidate.OrderLineId == row.DemandLineId) is not { } orderLine)
        {
            return releases;
        }

        releases[new StockKey(row.OwnerId, line.FromLocationId.Value, row.VariantId, row.LotId?.Value, StockStatus.Available)] = row.Quantity;
        row.Close();
        await demandReservations.RestoreAsync(
            order.TenantId, InventoryDocumentTypes.Order, order.OrderId, orderLine.OrderLineId, row.Quantity, cancellationToken);
        order.ReleaseFromPacking([new OutboundLineRelease(orderLine.Id, row.Quantity)]);
        return releases;
    }
}
