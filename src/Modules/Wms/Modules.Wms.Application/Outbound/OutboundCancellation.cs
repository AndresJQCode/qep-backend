using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// La ruta única de dominio para cancelar un pedido de salida (spec T5 §5.8, §6.5): el supervisor (<c>POST …/cancel</c>) hoy y la anulación por evento
/// (T5c) después. Pasa el pedido a <c>Cancelled</c>, libera <b>todas</b> sus asignaciones por ubicación (<c>reserved</c> baja por el ledger, en un
/// solo <see cref="LedgerBatch"/>) y su demanda restante, y deja la fila del inventario básico en <c>Released</c>. Corre bajo el candado
/// <c>inventory-document:Order:{id}</c> y dentro de la transacción del llamador. Orden de bloqueos (spec T5 §6.5): documento → tareas (por id, con sus
/// dependientes) → saldos (ledger) → cola.
/// <para>Las tareas abiertas del pedido (los <c>Replenish</c> hoy; <c>Pick</c> con T6) se cancelan <b>por el sistema y por el
/// <see cref="TaskClosedNotifier"/></b>, el mismo punto por el que cierra cualquier tarea: el gancho del pedido no hace nada (el pedido ya está
/// cancelado y esta ruta suelta todas las asignaciones, también las que esperaban reposición) y el de dependientes deja <c>Blocked</c> a quien las
/// esperaba.</para>
/// <para>La anulación del pedido en Quotations entra por <see cref="CancelBySourceAsync"/> (D-15), la misma ruta con el sistema de actor.</para>
/// </summary>
public sealed partial class OutboundCancellation(
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IDocumentStockStates stockStates,
    IInventoryLedger ledger,
    IWmsAuditRecorder auditRecorder,
    IWarehouseTaskRepository tasks,
    TaskClosedNotifier closed,
    OutboundReturns returns,
    IClock clock,
    ILogger<OutboundCancellation> logger,
    IIncidentRepository incidents) : IOutboundCancellation
{
    private const string CancelledReason = "Pedido de salida cancelado";

    private static readonly LedgerActor SystemActor = new(Guid.Empty, LedgerActorType.System, null);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Anulación del pedido {OrderId} (tenant {TenantId}) ignorada: el pedido de salida {OutboundOrderId} ya está despachado")]
    private static partial void LogCancellationOfShippedIgnored(ILogger logger, Guid orderId, Guid tenantId, Guid outboundOrderId);

    public async Task CancelBySourceAsync(Guid tenantId, Guid orderId, string reason, CancellationToken cancellationToken)
    {
        var order = await outboundOrders.FindActiveByOrderAsync(tenantId, orderId, cancellationToken);
        if (order is null)
        {
            // La fila decía «liberado» pero no hay pedido de salida vivo: sólo queda la demanda, y no puede seguir contando.
            await demandReservations.CloseAllAsync(tenantId, InventoryDocumentTypes.Order, orderId, cancellationToken);
            return;
        }

        // G3 (owner, 2026-12-02): la mercancía ya salió. Cancelar lanzaría invalid_transition y trabaría para siempre los eventos del pedido en
        // la cola; se ignora con registro y el pedido de salida queda Shipped. La devolución física es otro flujo.
        if (order.Status == OutboundOrderStatus.Shipped)
        {
            LogCancellationOfShippedIgnored(logger, orderId, tenantId, order.Id);
            return;
        }

        await CancelAsync(order, reason, SystemActor, cancellationToken);
        auditRecorder.Record(
            tenantId,
            Guid.Empty,
            WmsActorType.System,
            WmsAuditActions.OutboundCancelled,
            WmsAuditActions.Resources.OutboundOrder,
            order.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["orderNumber"] = order.OrderNumber,
                ["reason"] = reason,
                ["cancelledVia"] = "SourceEvent",
            },
            clock.UtcNow);
    }

    // Por id, de a una, como manda el orden de bloqueos: la fila de la tarea y sus dependientes antes que cualquier saldo. Devuelve las asignaciones
    // del muelle que un CrossDock declaró cortas (riesgo T8 #4): se sueltan con las demás, pero no vuelven con un Putaway.
    private async Task<HashSet<Guid>> CancelOpenTasksAsync(OutboundOrder order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Primera pasada: todas las tareas que se van a tocar, bloqueadas por id con sus dependientes.
        var open = new List<WarehouseTask>();
        foreach (var taskId in await tasks.ListOpenIdsBySourceAsync(order.TenantId, TaskSourceType.OutboundOrder, order.Id, cancellationToken))
        {
            if (!await tasks.LockAsync(order.TenantId, taskId, cancellationToken))
            {
                continue;
            }

            var task = await tasks.GetAsync(order.TenantId, taskId, cancellationToken);
            // T7 §5.11: un Putaway de devolución mueve stock que ya no es del pedido; sigue su curso.
            if (task is null || task.Status is WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled || task.Type == WarehouseTaskType.Putaway)
            {
                continue;
            }

            if (TaskTypePolicy.CanHaveDependents(task.Type))
            {
                await tasks.LockDependentsAsync(order.TenantId, taskId, cancellationToken);
            }

            open.Add(task);
        }

        // Riesgo T8 R-b: si el Count de una línea corta sigue abierto, se espera a que termine con el mismo candado del cierre (las tareas → los
        // Count). Una sola vez y en orden ascendente global, como Adjust: tarea por tarea tomaría los Count fuera de orden y se trabaría con el cierre
        // de otro CrossDock que comparte esos Count del muelle.
        await CrossDockShorts.LockPendingCountsAsync(incidents, tasks, order.TenantId, open, cancellationToken);

        var missing = new HashSet<Guid>();
        foreach (var task in open)
        {
            // Riesgo T8 #3 (revisión M1): lo que el Count encontró sin diferencia sí está y vuelve con las demás filas.
            missing.UnionWith(CrossDockShorts.MissingRows(
                [task], await CrossDockShorts.FoundByCountAsync(incidents, order.TenantId, [task], cancellationToken)));
            var before = task.Status;
            // T6 §5.9 (D-8): un Pick con mercancía en la mano no se cancela: deja de tomar y sigue abierto para entregarla a almacenamiento
            // (DeliveryKind Storage); las filas que tiene en la mano se sueltan abajo con las demás.
            if (task.Type == WarehouseTaskType.Pick && task.HasStockInHand)
            {
                task.StopTaking(CancelledReason, now);
                continue;
            }

            // T7 §5.10: una Exchange abierta sólo pierde lo que traía para el pedido (la asignación de A se suelta abajo); devolver lo equivocado
            // sigue, porque está físicamente en la estación y el ledger ya lo dice.
            if (task.Type == WarehouseTaskType.Exchange
                && task.Lines.Any(line => line.Status == TaskLineStatus.Open && line.ReservationId is null))
            {
                foreach (var bring in task.Lines.Where(line => line.Status == TaskLineStatus.Open && line.ReservationId is not null).ToList())
                {
                    task.CancelLine(bring.Id, CancelledReason, Guid.Empty, now);
                }

                await closed.NotifyIfClosedAsync(before, new TaskClosed(task, Guid.Empty, null, now, now), cancellationToken);
                continue;
            }

            task.Cancel(CancelledReason, Guid.Empty, now);
            await closed.NotifyIfClosedAsync(before, new TaskClosed(task, Guid.Empty, null, now, now), cancellationToken);
        }

        return missing;
    }

    public async Task CancelAsync(OutboundOrder order, string reason, LedgerActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(actor);

        var now = clock.UtcNow;
        order.Cancel(reason, now);
        var missing = await CancelOpenTasksAsync(order, now, cancellationToken);

        var located = await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken);

        // T7 §5.11 (D-22): lo que estaba en estaciones o carriles vuelve por un Putaway por saldo. task-seq y las placas antes que los saldos. Lo que
        // un CrossDock declaró corto no estaba en el muelle: se suelta abajo con el resto, sin Putaway (riesgo T8 #4).
        var returning = await returns.OfOrderAsync(order, [.. located.Where(row => !missing.Contains(row.Id))], cancellationToken);
        await returns.CreateAsync(order, returning, now, cancellationToken);
        var boxes = await returns.BoxesOfAsync(order, cancellationToken);
        await returns.SealAsync(
            order.TenantId,
            [.. boxes.Select(unit => unit.Id)],
            returning.Where(item => item.HandlingUnitId is not null).Select(item => item.HandlingUnitId!.Value).ToHashSet(),
            now,
            cancellationToken);

        var shifts = new Dictionary<StockKey, decimal>();
        foreach (var reservation in located)
        {
            // T7 §5.3.6: una asignación dentro de una placa se suelta en la clave de la placa; sin la unidad caería en la suelta y descuadraría.
            var key = new StockKey(
                reservation.OwnerId, reservation.LocationId!.Value, reservation.VariantId, reservation.LotId?.Value, StockStatus.Available,
                reservation.HandlingUnitId);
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
