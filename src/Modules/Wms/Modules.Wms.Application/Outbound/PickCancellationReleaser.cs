using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T6 §5.9 (D-16, V-16): el supervisor cancela un <c>Pick</c> o una de sus líneas. Lo no tomado de cada línea cancelada se suelta
/// (<see cref="PickReleases"/>) y la línea del pedido queda <c>Short</c>; <b>no re-asigna</b>: quien cancela decidió no recoger eso, y «Asignar» lo
/// reintenta. Toma <c>task-seq</c> antes de su única llamada al ledger: si la tarea cierra, el gancho del pedido puede crear el siguiente
/// <c>Pick</c>, que numera (numeraciones antes que saldos). Corre bajo el candado del documento que tomó <see cref="SupervisorTaskRunner"/>.
/// Un pedido cancelado no hace nada: su cancelación ya soltó todo.
/// </summary>
public sealed class PickCancellationReleaser(
    IOutboundOrderRepository outboundOrders,
    PickReleases pickReleases,
    IWarehouseTaskRepository tasks,
    IInventoryLedger ledger,
    IDemandReservations demandReservations)
{
    public async Task ReleaseAsync(
        WarehouseTask task, IReadOnlyCollection<Guid> cancelledLineIds, Guid actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(cancelledLineIds);
        if (task.Type != WarehouseTaskType.Pick
            || task.SourceType != TaskSourceType.OutboundOrder
            || task.SourceId is not { } outboundOrderId
            || cancelledLineIds.Count == 0)
        {
            return;
        }

        var order = await outboundOrders.GetAsync(task.TenantId, outboundOrderId, cancellationToken);
        if (order is null || order.Status == OutboundOrderStatus.Cancelled)
        {
            return;
        }

        await tasks.LockNumberingAsync(task.TenantId, cancellationToken);
        var releases = await pickReleases.ReleaseUntakenAsync(order, task, cancelledLineIds, cancellationToken);
        if (releases.Count > 0)
        {
            var batchId = Guid.CreateVersion7();
            await ledger.PostAsync(
                new LedgerBatch(
                    task.TenantId,
                    batchId,
                    $"pick-cancel:{task.Id:N}:{batchId:N}",
                    new LedgerActor(actor, LedgerActorType.Human, null),
                    [],
                    [.. releases.Select(pair => new ReservationShift(pair.Key, -pair.Value))]),
                cancellationToken);
        }

        await demandReservations.EnqueueChangesAsync(cancellationToken);
        order.ObservePicking(task.Lines.Any(line => line.QuantityTaken > 0m) && task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled));
    }
}
