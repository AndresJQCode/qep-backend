using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Lo que el pedido de salida hace cuando se cierra uno de sus <c>Replenish</c> (spec T5 §5.5), dentro de la transacción del cierre y el
/// <b>primer</b> gancho del <see cref="TaskClosedNotifier"/> (el de dependientes va último). Por cada línea de la tarea: lo confirmado llegó al
/// bin de picking con su asignación y pasa a <c>allocated</c>; lo que la tarea cubría deja de ser <c>awaiting</c>; y si la asignación sigue en la
/// reserva (la línea quedó corta o se canceló) se suelta, vuelve a contar como demanda y la estrategia corre otra vez sobre lo que falta (otro
/// <c>Replenish</c> desde otra reserva, o <c>Short</c>). Lo que se soltó viaja en el mismo lote del ledger que la nueva asignación: una transacción
/// llama al ledger una sola vez. El estado del pedido sale de <see cref="OutboundOrder.Recompute"/>. Un pedido cancelado no se toca: su
/// cancelación ya soltó todo (y cancela estas tareas por este mismo notificador).
/// <para>Lo que la re-asignación aparta se audita como la asignación a mano (<c>wms.outbound.allocated</c>, sólo si apartó algo): con el
/// actor humano de la petición que cerró la tarea o, sin él (un cierre del sistema, <c>ActorMemberId</c> vacío), con el de sistema.</para>
/// <para>Corre bajo el candado <c>inventory-document:Order:{id}</c> que tomó quien cierra la tarea (<see cref="TaskDocumentLock"/>).</para>
/// <para>T6 §5.6: al final, con o sin re-asignación, <see cref="OutboundPickPlanner"/> lleva lo que llegó al picking al <c>Pick</c> del pedido.</para>
/// </summary>
public sealed class OutboundReplenishClosedHook(
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    OutboundAllocator allocator,
    OutboundPickPlanner pickPlanner,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext) : ITaskClosedHook
{
    public async Task OnClosedAsync(TaskClosed closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        var task = closed.Task;
        if (task.Type != WarehouseTaskType.Replenish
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

        var held = await reservations.GetManyAsync(
            task.TenantId,
            [.. task.Lines.Where(line => line.ReservationId is not null).Select(line => line.ReservationId!.Value)],
            cancellationToken);

        var results = new Dictionary<Guid, (decimal Confirmed, decimal Released)>();
        var restored = new Dictionary<Guid, decimal>();
        var releases = new Dictionary<StockKey, decimal>();
        foreach (var line in task.Lines)
        {
            if (line.ReservationId is not { } reservationId
                || !held.TryGetValue(reservationId, out var reservation)
                || order.Lines.FirstOrDefault(candidate => candidate.OrderLineId == reservation.DemandLineId) is not { } orderLine)
            {
                continue;
            }

            var (confirmed, covered) = results.GetValueOrDefault(orderLine.Id);
            results[orderLine.Id] = (confirmed + line.QuantityConfirmed, covered + line.QuantityPlanned);

            // Lo que no llegó sigue apartado en la reserva (la fila que quedó en el origen): se suelta. Una fila que ya viajó al picking con
            // lo confirmado es asignación de verdad y se queda.
            if (reservation.Status == ReservationStatus.Open && reservation.LocationId == line.FromLocationId.Value)
            {
                var key = new StockKey(
                    reservation.OwnerId, line.FromLocationId.Value, reservation.VariantId, reservation.LotId?.Value, StockStatus.Available);
                releases[key] = releases.GetValueOrDefault(key) + reservation.Quantity;
                restored[orderLine.OrderLineId] = restored.GetValueOrDefault(orderLine.OrderLineId) + reservation.Quantity;
                reservation.Close();
            }
        }

        order.ApplyReplenishment([.. results.Select(pair => new OutboundLineReplenishment(pair.Key, pair.Value.Confirmed, pair.Value.Released))]);
        foreach (var (orderLineId, quantity) in restored)
        {
            await demandReservations.RestoreAsync(task.TenantId, InventoryDocumentTypes.Order, order.OrderId, orderLineId, quantity, cancellationToken);
        }

        if (releases.Count > 0 || order.Lines.Any(line => line.LineStatus != OutboundLineStatus.Cancelled && line.QuantityShort > 0m))
        {
            var actor = closed.ActorMemberId == Guid.Empty
                ? new LedgerActor(Guid.Empty, LedgerActorType.System, null)
                : new LedgerActor(closed.ActorMemberId, LedgerActorType.Human, null);
            var allocated = await allocator.AllocateAsync(order, actor, cancellationToken, releases);
            if (allocated > 0m)
            {
                var system = closed.ActorMemberId == Guid.Empty;
                auditRecorder.Record(
                    task.TenantId,
                    system ? Guid.Empty : executionContext.SubjectId,
                    system ? WmsActorType.System : WmsActorType.Human,
                    OutboundAllocated,
                    Resources.OutboundOrder,
                    order.Id.ToString(),
                    new Dictionary<string, string?>
                    {
                        ["orderNumber"] = order.OrderNumber,
                        ["quantityAllocated"] = allocated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["status"] = order.Status.ToString(),
                    },
                    closed.Now);
            }

            // La pasada de asignación ya sincronizó el Pick del pedido (OutboundAllocator llama al planificador).
            return;
        }

        // T6 §5.6: lo que llegó al picking pasa al Pick (o lo crea) y, sin otro Replenish abierto, el Pick que esperaba vuelve al pool.
        await pickPlanner.SyncAsync(order, null, closed.Now, cancellationToken);
    }
}
