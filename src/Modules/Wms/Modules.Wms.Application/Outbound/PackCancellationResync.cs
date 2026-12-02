using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Revisión T7a #4 (plan V-2): el supervisor cancela un <c>Pack</c> o una de sus líneas. Lo que la línea cubría sigue suelto en la estación,
/// asignado al pedido; sin una línea que lo apunte nadie podría empacarlo y <c>finish</c> se trabaría en <c>wms.pack.loose_stock_left</c>. Así
/// que, como en cualquier otro camino, <see cref="OutboundPackPlanner"/> vuelve a cubrirlo: le agrega una línea al <c>Pack</c> si sigue abierto, o
/// crea otro si se cerró y el pedido sigue <c>Picked</c>. Corre bajo el candado del documento que tomó <see cref="SupervisorTaskRunner"/>, antes del
/// cierre; numerar (<c>task-seq</c>) no cruza saldos. Un pedido cancelado no hace nada.
/// </summary>
public sealed class PackCancellationResync(IOutboundOrderRepository outboundOrders, OutboundPackPlanner packPlanner)
{
    public async Task ResyncAsync(WarehouseTask task, DateTimeOffset now, CancellationToken cancellationToken)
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

        await packPlanner.SyncAsync(order, now, cancellationToken);
    }
}
