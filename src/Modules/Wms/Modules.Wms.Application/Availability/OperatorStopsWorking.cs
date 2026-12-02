using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Lo que pasa cuando un operario deja de estar disponible (pausa, sale de turno o cambia de bodega), en un solo lugar: lo comparten el
/// <c>PUT /me/availability</c> y el cierre automático del turno (<see cref="ShiftCloser"/>), para que un cierre del sistema tenga exactamente
/// el efecto de uno manual. <b>Lo que un día se agregue a «dejar de estar disponible» va aquí</b>, no en uno solo de los dos caminos: un efecto
/// agregado sólo al handler deja al cierre automático sin él, sin error. Exige el candado del operario ya tomado (<c>task-member:{id}</c>) y la
/// fila de disponibilidad ya cambiada, así que bloquear tareas respeta el orden de <c>wms.md</c> (operario → fila → turno → tarea).
/// </summary>
public sealed class OperatorStopsWorking(IWarehouseTaskRepository tasks)
{
    public async Task ApplyAsync(Guid tenantId, Guid member, OperatorAvailability row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        await StartTheLeaseAsync(tenantId, member, row, now, cancellationToken);
        await ReleaseOffersAsync(tenantId, member, row, now, cancellationToken);
    }

    // Spec 2026-12-01 (reclamo por SignalR) §4.7: con la app conectada en la pausa, el barrido renovaría el reclamo para siempre. Quien queda
    // Paused u OffShift conserva su tarea en curso (no es un Unclaim: wms.md prohíbe soltarla), pero el plazo cuenta desde el cambio; el barrido
    // no la renueva mientras siga así. Volver a Available no la toca: la renueva el barrido en su siguiente pasada.
    private async Task StartTheLeaseAsync(
        Guid tenantId, Guid member, OperatorAvailability row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (row.State == OperatorAvailabilityState.Available
            || await tasks.FindInProgressOfMemberAsync(tenantId, member, cancellationToken) is not { } current)
        {
            return;
        }

        if (await tasks.LockAsync(tenantId, current.Id, cancellationToken)
            && await tasks.GetAsync(tenantId, current.Id, cancellationToken) is { } task
            && task.ClaimedByMemberId == member)
        {
            task.ExtendLeaseTo(now);
        }
    }

    // Spec 2026-11-30 §5.4 (R4) y spec 2026-12-01 §5.3 paso 4: quien deja de estar disponible suelta en el acto su oferta automática
    // (OfferReleased, sin enfriamiento). También la de otra bodega si cambió de bodega. La asignación de un supervisor no lleva plazo y no se toca.
    private async Task ReleaseOffersAsync(
        Guid tenantId, Guid member, OperatorAvailability row, DateTimeOffset now, CancellationToken cancellationToken)
    {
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
