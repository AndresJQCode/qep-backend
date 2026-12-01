using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-11-30 §5.4 (R4) y spec 2026-12-01 §5.3 paso 4: quien deja de estar disponible suelta en el acto su oferta automática
/// (<c>OfferReleased</c>, sin enfriamiento). Lo comparten el <c>PUT /me/availability</c> y el cierre automático del turno, para que un cierre
/// del sistema tenga exactamente el efecto de uno manual: <b>lo que un día se agregue a «dejar de estar disponible» va aquí</b>, no en uno
/// solo de los dos caminos. Exige el candado del operario ya tomado (<c>task-member:{id}</c>), así que bloquear la tarea respeta el orden de
/// <c>wms.md</c> (operario → tarea). También suelta la oferta de otra bodega si cambió de bodega. La asignación de un supervisor no lleva
/// plazo y no se toca, y la tarea en curso tampoco: pausar o salir no la toca.
/// </summary>
public sealed class OperatorOfferRelease(IWarehouseTaskRepository tasks)
{
    public async Task ReleaseAsync(Guid tenantId, Guid member, OperatorAvailability row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        var offers = await tasks.ListOffersToMemberAsync(tenantId, member, cancellationToken);
        foreach (var taskId in offers)
        {
            if (await tasks.LockAsync(tenantId, taskId, cancellationToken)
                && await tasks.GetAsync(tenantId, taskId, cancellationToken) is { } task
                && task.AssignedMemberId == member
                && (row.State != OperatorAvailabilityState.Available || row.WarehouseId != task.WarehouseId.Value))
            {
                task.WithdrawOffer(now, AutoAssignmentPolicy.OfferReleased);
            }
        }
    }
}
