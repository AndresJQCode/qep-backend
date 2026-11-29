using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// El candado del documento que va <b>antes</b> de la fila de la tarea cuando ésta nació de un pedido de salida (spec T5 §6.6:
/// <c>task-member</c> → <c>inventory-document:Order</c> → fila de la tarea). Sin esto, cerrar un <c>Replenish</c> (que toma la fila y
/// después, por el gancho del pedido, el documento) se cruzaría con la cancelación del pedido (que toma el documento y después las filas): un
/// deadlock. Lo toman los dos caminos que cierran tareas: <see cref="OperatorLineRunner"/> y <see cref="SupervisorTaskRunner"/>. Una tarea de
/// cualquier otro origen no toma nada, ni siquiera pide el pedido de salida.
/// </summary>
public sealed class TaskDocumentLock(IWarehouseTaskRepository tasks, IOutboundOrderRepository outboundOrders, IWmsUnitOfWork unitOfWork)
{
    public async Task TakeAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        var origin = await tasks.FindOriginAsync(tenantId, taskId, cancellationToken);
        if (origin is not { SourceType: TaskSourceType.OutboundOrder, SourceId: { } outboundOrderId })
        {
            return;
        }

        if (await outboundOrders.FindSourceOrderIdAsync(tenantId, outboundOrderId, cancellationToken) is { } orderId)
        {
            await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.Order}:{orderId:N}", cancellationToken);
        }
    }
}
