using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T6 §5.7: soltar lo que una línea de un <c>Pick</c> no tomó (faltante, línea o tarea cancelada). Por cada línea, la fila que sigue en el
/// bin (la de su <c>reservation_id</c>, abierta y en su origen) se cierra, vuelve a contar como demanda
/// (<see cref="IDemandReservations.RestoreAsync"/>) y baja <c>allocated</c> de su línea del pedido (<see cref="OutboundOrder.ReleaseAllocated"/>,
/// V-9). Lo que ya viajó a la mano o a empaque no se toca. Devuelve lo soltado por clave de saldo, en positivo: quien llama lo postea como
/// <see cref="ReservationShift"/> negativo en su única llamada al ledger (la del alocador, si re-asigna).
/// </summary>
public sealed class PickReleases(IOutboundReservations reservations, IDemandReservations demandReservations)
{
    public async Task<IReadOnlyDictionary<StockKey, decimal>> ReleaseUntakenAsync(
        OutboundOrder order, WarehouseTask pick, IReadOnlyCollection<Guid> lineIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(pick);
        ArgumentNullException.ThrowIfNull(lineIds);
        var lines = lineIds
            .Select(id => pick.FindLine(id) ?? throw new InvalidOperationException($"Line {id} is not in pick {pick.Id}."))
            .Where(line => line.ReservationId is not null)
            .ToList();
        var releases = new Dictionary<StockKey, decimal>();
        if (lines.Count == 0)
        {
            return releases;
        }

        // Rastreadas: la fila del resto que el ledger acaba de partir en esta transacción todavía no está en la base.
        var held = await reservations.GetManyAsync(order.TenantId, [.. lines.Select(line => line.ReservationId!.Value)], cancellationToken);
        var restored = new Dictionary<Guid, decimal>();
        var released = new Dictionary<Guid, decimal>();
        foreach (var line in lines)
        {
            if (!held.TryGetValue(line.ReservationId!.Value, out var reservation)
                || reservation.Status != ReservationStatus.Open
                || reservation.LocationId != line.FromLocationId.Value
                || order.Lines.FirstOrDefault(candidate => candidate.OrderLineId == reservation.DemandLineId) is not { } orderLine)
            {
                continue;
            }

            var key = new StockKey(reservation.OwnerId, line.FromLocationId.Value, reservation.VariantId, reservation.LotId?.Value, StockStatus.Available);
            releases[key] = releases.GetValueOrDefault(key) + reservation.Quantity;
            restored[orderLine.OrderLineId] = restored.GetValueOrDefault(orderLine.OrderLineId) + reservation.Quantity;
            released[orderLine.Id] = released.GetValueOrDefault(orderLine.Id) + reservation.Quantity;
            reservation.Close();
        }

        foreach (var (orderLineId, quantity) in restored)
        {
            await demandReservations.RestoreAsync(order.TenantId, InventoryDocumentTypes.Order, order.OrderId, orderLineId, quantity, cancellationToken);
        }

        order.ReleaseAllocated([.. released.Select(pair => new OutboundLineRelease(pair.Key, pair.Value))]);
        return releases;
    }
}
