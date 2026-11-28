using BuildingBlocks.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;

namespace Modules.Wms.Application;

/// <summary>
/// La ruta única de dominio para cancelar un pedido de salida (spec T5 §5.8, §6.5): el supervisor (<c>POST …/cancel</c>) hoy y la anulación por evento
/// (T5c) después. Pasa el pedido a <c>Cancelled</c>, libera <b>todas</b> sus asignaciones por ubicación (<c>reserved</c> baja por el ledger, en un
/// solo <see cref="LedgerBatch"/>) y su demanda restante, y deja la fila del inventario básico en <c>Released</c>. Corre bajo el candado
/// <c>inventory-document:Order:{id}</c> y dentro de la transacción del llamador. Orden de bloqueos: documento → saldos (ledger) → cola.
/// </summary>
public sealed class OutboundCancellation(
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IDocumentStockStates stockStates,
    IInventoryLedger ledger,
    IClock clock)
{
    public async Task CancelAsync(OutboundOrder order, string reason, LedgerActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(actor);

        var now = clock.UtcNow;
        order.Cancel(reason, now);

        var located = await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken);
        var shifts = new Dictionary<StockKey, decimal>();
        foreach (var reservation in located)
        {
            var key = new StockKey(
                reservation.OwnerId, reservation.LocationId!.Value, reservation.VariantId, reservation.LotId?.Value, StockStatus.Available);
            shifts[key] = shifts.GetValueOrDefault(key) - reservation.Quantity;
            reservation.Close();
        }

        // La demanda restante también se libera: el resumen de stock no puede seguir contando un pedido cancelado.
        await demandReservations.CloseAllAsync(order.TenantId, InventoryDocumentTypes.Order, order.OrderId, cancellationToken);
        if (shifts.Count > 0)
        {
            var batchId = Guid.CreateVersion7();
            await ledger.PostAsync(
                new LedgerBatch(
                    order.TenantId,
                    batchId,
                    $"outbound-cancel:{order.Id:N}:{batchId:N}",
                    actor,
                    [],
                    [.. shifts.Select(pair => new ReservationShift(pair.Key, pair.Value))]),
                cancellationToken);
        }

        await demandReservations.EnqueueChangesAsync(cancellationToken);

        var state = await stockStates.FindAsync(order.TenantId, InventoryDocumentTypes.Order, order.OrderId, cancellationToken);
        state?.Advance(state.LastVersion, DocumentStockStatus.Released, now);
    }
}
