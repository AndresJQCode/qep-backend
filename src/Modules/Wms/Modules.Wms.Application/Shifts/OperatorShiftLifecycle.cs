using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-01 §4.6: abrir y cerrar el turno del operario, siempre dentro de la transacción de quien llama y después de
/// <c>OperatorAvailability.Change</c>, con el candado del operario y la fila de disponibilidad ya tomados (orden: <c>task-member</c> → fila
/// de disponibilidad → turno). No guarda: guarda quien llama, por <see cref="IWmsUnitOfWork"/>.
/// </summary>
public sealed class OperatorShiftLifecycle(
    IOperatorShiftRepository shifts,
    IWarehouseShiftScheduleRepository schedules,
    IWmsSettingsRepository settings,
    ITenantClock tenantClock,
    IWmsUnitOfWork unitOfWork)
{
    /// <summary>
    /// Abre el turno de quien inició turno en <paramref name="warehouseId"/> en <paramref name="startedAt"/>, con el turno vigente del horario
    /// de esa bodega (§4.5, D-3) o, sin turno, la duración máxima del tenant (que queda fija en el fin: cambiarla rige desde el siguiente). Si
    /// quedó un turno abierto de antes (una carrera o un despliegue a medias dejaron la fila fuera de turno con el turno abierto), lo cierra
    /// primero con <see cref="ShiftEndReason.Operator"/> y manda ese cierre antes del alta: el índice único parcial
    /// <c>IX_operator_shifts_open</c> no le dice a EF en qué orden escribir.
    /// </summary>
    public async Task<OperatorShift> OpenAsync(
        Guid tenantId, Guid memberId, Guid warehouseId, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        if (await shifts.LockOpenAsync(tenantId, memberId, cancellationToken) is { } stale)
        {
            stale.Close(startedAt, ShiftEndReason.Operator);
            await unitOfWork.FlushAsync(cancellationToken);
        }

        var schedule = await schedules.FindAsync(tenantId, warehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, tenantId, schedule, cancellationToken);
        var row = await settings.FindAsync(tenantId, cancellationToken);
        int grace = row?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
        int max = row?.MaxShiftMinutes ?? WmsSettings.DefaultMaxShiftMinutes;

        var opened = ShiftScheduleCalculator.Resolve(schedule?.Shifts ?? [], zone, startedAt, grace, max);
        var shift = OperatorShift.Open(tenantId, memberId, warehouseId, opened, startedAt);
        shifts.Add(shift);
        return shift;
    }

    /// <summary>Cierra el turno abierto del miembro con <paramref name="reason"/>. Devuelve el turno, o <c>null</c> si no tenía uno abierto
    /// (un turno de antes de esta tarjeta, sin registro).</summary>
    public async Task<OperatorShift?> CloseAsync(
        Guid tenantId, Guid memberId, ShiftEndReason reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = await shifts.LockOpenAsync(tenantId, memberId, cancellationToken);
        open?.Close(now, reason);
        return open;
    }
}
