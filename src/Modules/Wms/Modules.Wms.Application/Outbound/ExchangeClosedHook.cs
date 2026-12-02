using BuildingBlocks.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T7 §5.10 paso 5: cuando la <c>Exchange</c> de un producto equivocado cierra <c>Done</c>, su novedad <c>WrongItemPicked</c> se resuelve con
/// <c>Accept</c> del sistema, salvo que la línea «traer» (la que lleva la asignación) haya quedado corta: entonces A tampoco estaba, su asignación ya se
/// soltó y se re-asignó, y la novedad queda abierta para el supervisor. En los dos casos <see cref="OutboundPackPlanner"/> vuelve a mirar la estación
/// (lo que volvió suelto sigue en la línea del <c>Pack</c>; lo que no tenga línea la recibe). Corre bajo el candado del documento que tomó quien cierra
/// (<see cref="TaskDocumentLock"/>); quien cierra una <c>Exchange</c> ya tomó <c>task-seq</c> antes del ledger (plan V-9).
/// </summary>
public sealed class ExchangeClosedHook(
    IOutboundOrderRepository outboundOrders,
    IIncidentRepository incidents,
    OutboundPackPlanner packPlanner,
    IClock clock) : ITaskClosedHook
{
    public async Task OnClosedAsync(TaskClosed closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        var task = closed.Task;
        if (task.Type != WarehouseTaskType.Exchange
            || task.SourceType != TaskSourceType.OutboundOrder
            || task.SourceId is not { } outboundOrderId)
        {
            return;
        }

        var now = clock.UtcNow;
        var broughtEverything = task.Lines.Where(line => line.ReservationId is not null).All(line => line.Status == TaskLineStatus.Done);
        if (task.Status == WarehouseTaskStatus.Done
            && broughtEverything
            && await incidents.FindByFollowUpTaskAsync(task.TenantId, task.Id, cancellationToken) is
                { Status: IncidentStatus.Open or IncidentStatus.InReview } incident)
        {
            incident.ResolveBySystem(IncidentResolution.Accept, $"La corrección {task.Number} quedó terminada.", null, now);
        }

        var order = await outboundOrders.GetAsync(task.TenantId, outboundOrderId, cancellationToken);
        if (order is { Status: not OutboundOrderStatus.Cancelled })
        {
            await packPlanner.SyncAsync(order, now, cancellationToken);
        }
    }
}
