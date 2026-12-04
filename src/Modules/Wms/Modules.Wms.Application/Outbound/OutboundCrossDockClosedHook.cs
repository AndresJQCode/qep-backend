using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Lo que el pedido de salida hace cuando se cierra uno de sus <c>CrossDock</c> (spec T8 §5.5), dentro de la transacción del cierre. Es el molde de
/// <see cref="OutboundReplenishClosedHook"/> con una diferencia: lo confirmado <b>llegó a empaque</b> y cuenta como entregado
/// (<see cref="OutboundOrder.ApplyCrossDock"/>). Lo que sigue apartado en el muelle se suelta y vuelve a ser demanda; si la línea se canceló la
/// mercancía sigue ahí y vuelve por un <c>Putaway</c> de devolución, y si quedó corta no estaba: la verifica el <c>Count</c> del muelle (DA-18). Con
/// algo soltado o alguna línea corta la estrategia corre otra vez, con lo soltado en el mismo lote del ledger. Siempre al final,
/// <see cref="OutboundPackPlanner"/>.
/// <para>Lo que distingue una línea cancelada es su motivo, no su estado: cancelar una con algo movido la deja <c>Short</c> (DA-35). Lo cubierto es lo
/// confirmado más lo que sigue en el muelle: lo que un <c>Adjust</c> ya soltó no se descuenta dos veces.</para>
/// <para>Un pedido cancelado no se toca: su cancelación ya soltó todo. Corre bajo el candado del documento que tomó quien cierra; toma
/// <c>task-seq</c> antes de los saldos también cuando el cierre no pasó por el ledger (un faltante o una cancelación).</para>
/// </summary>
public sealed class OutboundCrossDockClosedHook(
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IWarehouseTaskRepository tasks,
    OutboundReturns returns,
    OutboundAllocator allocator,
    OutboundPickPlanner pickPlanner,
    OutboundPackPlanner packPlanner,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IIncidentRepository incidents) : ITaskClosedHook
{
    public async Task OnClosedAsync(TaskClosed closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        var task = closed.Task;
        if (task.Type != WarehouseTaskType.CrossDock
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

        // Riesgo T8 #3 (revisión M1): una línea corta cuyo Count ya terminó sin diferencia sí tenía su mercancía y se devuelve. Si ese conteo sigue
        // abierto, se espera a que termine bloqueando su fila (la tarea → el Count, el mismo orden del faltante que lo enlazó, y antes de task-seq):
        // si no, el conteo vería la tarea abierta y no devolvería, y aquí la novedad todavía no estaría resuelta.
        foreach (var countId in await CrossDockShorts.PendingCountsAsync(incidents, task.TenantId, task, cancellationToken))
        {
            await tasks.LockAsync(task.TenantId, countId, cancellationToken);
        }

        var foundByCount = await CrossDockShorts.FoundByCountAsync(incidents, task.TenantId, [task], cancellationToken);
        await tasks.LockNumberingAsync(task.TenantId, cancellationToken);
        var held = await reservations.GetManyAsync(
            task.TenantId,
            [.. task.Lines.Where(line => line.ReservationId is not null).Select(line => line.ReservationId!.Value)],
            cancellationToken);

        var results = new Dictionary<Guid, (decimal Confirmed, decimal Covered)>();
        var restored = new Dictionary<Guid, decimal>();
        var releases = new Dictionary<StockKey, decimal>();
        var returning = new List<ReturnStock>();
        foreach (var line in task.Lines)
        {
            if (line.ReservationId is not { } reservationId
                || !held.TryGetValue(reservationId, out var reservation)
                || order.Lines.FirstOrDefault(candidate => candidate.OrderLineId == reservation.DemandLineId) is not { } orderLine)
            {
                continue;
            }

            var released = CrossDockShorts.ReleaseAtDock(line, reservation, foundByCount);
            var left = released?.Quantity ?? 0m;
            var (confirmed, covered) = results.GetValueOrDefault(orderLine.Id);
            results[orderLine.Id] = (confirmed + line.QuantityConfirmed, covered + line.QuantityConfirmed + left);
            if (released is null)
            {
                continue;
            }

            releases[released.Key] = releases.GetValueOrDefault(released.Key) + left;
            restored[orderLine.OrderLineId] = restored.GetValueOrDefault(orderLine.OrderLineId) + left;
            if (released.Return is { } returned)
            {
                returning.Add(returned);
            }
        }

        order.ApplyCrossDock(
        [
            .. results
                .Where(pair => pair.Value.Covered > 0m)
                .Select(pair => new OutboundLineReplenishment(pair.Key, pair.Value.Confirmed, pair.Value.Covered)),
        ]);
        foreach (var (orderLineId, quantity) in restored)
        {
            await demandReservations.RestoreAsync(task.TenantId, InventoryDocumentTypes.Order, order.OrderId, orderLineId, quantity, cancellationToken);
        }

        // Numerado antes que los saldos que bloquea el alocador.
        await returns.CreateAsync(order, returning, closed.Now, cancellationToken);
        if (releases.Count > 0 || order.Lines.Any(line => line.LineStatus != OutboundLineStatus.Cancelled && line.QuantityShort > 0m))
        {
            await ReallocateAsync(order, closed, releases, cancellationToken);
        }
        else
        {
            await pickPlanner.SyncAsync(order, null, closed.Now, cancellationToken);
        }

        await packPlanner.SyncAsync(order, closed.Now, cancellationToken);
    }

    private async Task ReallocateAsync(
        OutboundOrder order, TaskClosed closed, Dictionary<StockKey, decimal> releases, CancellationToken cancellationToken)
    {
        var system = closed.ActorMemberId == Guid.Empty;
        var actor = new LedgerActor(closed.ActorMemberId, system ? LedgerActorType.System : LedgerActorType.Human, null);
        var allocated = await allocator.AllocateAsync(order, actor, cancellationToken, releases);
        if (allocated <= 0m)
        {
            return;
        }

        auditRecorder.Record(
            order.TenantId,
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
}
