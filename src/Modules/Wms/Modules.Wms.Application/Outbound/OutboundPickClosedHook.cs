using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T6 §5.6 (D-3): cuando un <c>Pick</c> de un pedido de salida cierra, el planificador crea el siguiente si quedó algo descubierto (lo que
/// no cupo en las 100 líneas, o lo que llegó de una reposición mientras el anterior estaba en curso). Corre dentro de la transacción del cierre,
/// después de <see cref="OutboundReplenishClosedHook"/> y antes de <see cref="UnblockDependentsHook"/>, bajo el candado del documento que tomó
/// quien cierra (<see cref="TaskDocumentLock"/>); quien cierra un <c>Pick</c> ya tomó <c>task-seq</c>. Un pedido cancelado no hace nada.
/// </summary>
public sealed class OutboundPickClosedHook(IOutboundOrderRepository outboundOrders, OutboundPickPlanner pickPlanner) : ITaskClosedHook
{
    public async Task OnClosedAsync(TaskClosed closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        var task = closed.Task;
        if (task.Type != WarehouseTaskType.Pick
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

        await pickPlanner.SyncAsync(order, null, closed.Now, cancellationToken);
    }
}
