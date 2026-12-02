using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Revisión T7a #4 (plan V-2): el supervisor cancela un <c>Pack</c> o una de sus líneas. Lo que la línea cubría sigue suelto en la estación,
/// asignado al pedido; sin una línea que lo apunte nadie podría empacarlo y <c>finish</c> se trabaría en <c>wms.pack.loose_stock_left</c>. Así
/// que, como en cualquier otro camino, <see cref="OutboundPackPlanner"/> vuelve a cubrirlo: le agrega una línea al <c>Pack</c> si sigue abierto, o
/// crea otro si se cerró y el pedido sigue <c>Picked</c>. Corre bajo el candado del documento que tomó <see cref="SupervisorTaskRunner"/>, antes del
/// cierre. Un pedido cancelado no hace nada.
/// <para>T7c (lo que T7b dejó abierto): cancelar el <c>Pack</c> entero con algo empacado lo cierra <c>Done</c> (DA-35) sin <c>finish</c>, y sus placas
/// quedarían con mercancía del pedido sin tarea que las termine. Coherente con D-22, lo empacado se suelta del pedido (la fila de la placa se cierra,
/// vuelve a ser demanda y baja lo entregado y lo asignado: <see cref="OutboundOrder.ReleaseFromPacking"/>) y vuelve por un <c>Putaway</c> de
/// devolución que rompe la placa (<see cref="OutboundReturns"/>). Sin re-asignar, como la cancelación de un <c>Pick</c> (D-16): el pedido queda
/// <c>Short</c> y el supervisor asigna. Orden de bloqueos: documento → tarea → <c>task-seq</c> → placas → saldos (una llamada al ledger).</para>
/// </summary>
public sealed class PackCancellationResync(
    IOutboundOrderRepository outboundOrders,
    OutboundPackPlanner packPlanner,
    OutboundReturns returns,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IInventoryLedger ledger)
{
    public async Task ResyncAsync(WarehouseTask task, Guid actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.Type != WarehouseTaskType.Pack
            || task.SourceType != TaskSourceType.OutboundOrder
            || task.SourceId is not { } outboundOrderId)
        {
            return;
        }

        var order = await outboundOrders.GetAsync(task.TenantId, outboundOrderId, cancellationToken);
        if (order is null || order.Status == OutboundOrderStatus.Cancelled)
        {
            return;
        }

        if (task.Status == WarehouseTaskStatus.Done)
        {
            await ReturnPackedAsync(order, actor, now, cancellationToken);
        }

        await packPlanner.SyncAsync(order, now, cancellationToken);
    }

    private async Task ReturnPackedAsync(OutboundOrder order, Guid actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var boxes = (await returns.BoxesOfAsync(order, cancellationToken)).Select(unit => unit.Id).ToHashSet();
        if (boxes.Count == 0)
        {
            return;
        }

        var stock = await returns.InBoxesAsync(order.TenantId, boxes, cancellationToken);
        await returns.CreateAsync(order, stock, now, cancellationToken);
        await returns.SealAsync(order.TenantId, boxes, stock.Select(item => item.HandlingUnitId!.Value).ToHashSet(), now, cancellationToken);

        var rows = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(row => row.HandlingUnitId is { } unit && boxes.Contains(unit))
            .ToList();
        if (rows.Count == 0)
        {
            return;
        }

        var shifts = new Dictionary<StockKey, decimal>();
        var byOrderLine = new Dictionary<Guid, decimal>();
        foreach (var row in rows)
        {
            var key = new StockKey(row.OwnerId, row.LocationId!.Value, row.VariantId, row.LotId?.Value, StockStatus.Available, row.HandlingUnitId);
            shifts[key] = shifts.GetValueOrDefault(key) - row.Quantity;
            byOrderLine[row.DemandLineId!.Value] = byOrderLine.GetValueOrDefault(row.DemandLineId!.Value) + row.Quantity;
            row.Close();
        }

        foreach (var (orderLineId, quantity) in byOrderLine)
        {
            await demandReservations.RestoreAsync(order.TenantId, InventoryDocumentTypes.Order, order.OrderId, orderLineId, quantity, cancellationToken);
        }

        order.ReleaseFromPacking(
        [
            .. byOrderLine.Select(pair => new OutboundLineRelease(order.Lines.Single(line => line.OrderLineId == pair.Key).Id, pair.Value)),
        ]);
        var batchId = Guid.CreateVersion7();
        await ledger.PostAsync(
            new LedgerBatch(
                order.TenantId,
                batchId,
                $"pack-cancel:{order.Id:N}:{batchId:N}",
                new LedgerActor(actor, LedgerActorType.Human, null),
                [],
                [.. shifts.Select(pair => new ReservationShift(pair.Key, pair.Value))]),
            cancellationToken);
        await demandReservations.EnqueueChangesAsync(cancellationToken);
    }
}
