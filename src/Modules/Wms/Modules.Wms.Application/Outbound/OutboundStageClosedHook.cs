using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T7 §5.7 (D-24): cuando el <c>Stage</c> de un pedido cierra <c>Done</c> con todas sus líneas confirmadas, todas las placas están en un carril y
/// el pedido pasa a <c>Staged</c> (estado guardado: las placas en el carril no se ven desde las líneas del pedido). Con alguna línea cancelada o
/// corta, el pedido sigue <c>Packed</c>. Corre dentro de la transacción del cierre, bajo el candado del documento que tomó quien cierra
/// (<see cref="TaskDocumentLock"/>).
/// </summary>
public sealed class OutboundStageClosedHook(IOutboundOrderRepository outboundOrders) : ITaskClosedHook
{
    public async Task OnClosedAsync(TaskClosed closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        var task = closed.Task;
        if (task.Type != WarehouseTaskType.Stage
            || task.Status != WarehouseTaskStatus.Done
            || task.SourceType != TaskSourceType.OutboundOrder
            || task.SourceId is not { } outboundOrderId
            || task.Lines.Any(line => line.Status != TaskLineStatus.Done))
        {
            return;
        }

        var order = await outboundOrders.GetAsync(task.TenantId, outboundOrderId, cancellationToken);
        order?.MarkStaged();
    }
}
