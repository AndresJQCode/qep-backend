using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-01 §5.3 pasos 2 a 5: cierra un turno vencido que listó el barrido, en su propia transacción. Orden de candados de
/// <c>wms.md</c>: <c>task-member:{id}</c> → fila de disponibilidad (<c>FOR UPDATE</c>) → turno abierto (<c>FOR UPDATE</c>), y revalida bajo
/// ellos: sigue abierto, es el mismo turno y ya llegó a su cierre con el <c>ends_at</c> y la tolerancia de ahora (una extensión o un cambio de
/// tolerancia entre la lista y el candado lo sacan). Repetirlo, o correrlo en dos pods, cierra una sola vez. Tiene el efecto de un cierre
/// manual: <c>OffShift</c> con <see cref="AvailabilitySource.System"/> (sin dispositivo) y <see cref="OperatorStopsWorking"/>, el mismo
/// paso del <c>PUT</c>: suelta la oferta pendiente y hace correr el plazo del reclamo de la tarea en curso desde el cierre (sigue suya, no es
/// un <c>Unclaim</c>). Guarda por
/// <see cref="IWmsUnitOfWork"/>, así que <c>wmsAvailabilityChanged</c> y <c>wmsOperatorsChanged</c> salen solos tras el commit.
/// </summary>
public sealed class ShiftCloser(
    IWmsUnitOfWork unitOfWork,
    IOperatorAvailabilityRepository availability,
    IOperatorShiftRepository shifts,
    IWmsSettingsRepository settings,
    OperatorStopsWorking stopsWorking)
{
    /// <summary>Devuelve <c>true</c> si cerró el turno; <c>false</c> si la revalidación lo sacó (nada se escribe).</summary>
    public async Task<bool> CloseAsync(DueOperatorShift due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(TaskMemberLocks.For(due.MemberId), cancellationToken);
        var row = await availability.LockForUpdateAsync(due.TenantId, due.MemberId, cancellationToken);
        var shift = await shifts.LockOpenAsync(due.TenantId, due.MemberId, cancellationToken);
        if (shift is null || shift.Id != due.ShiftId)
        {
            return false;
        }

        var grace = (await settings.FindAsync(due.TenantId, cancellationToken))?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
        if (!shift.IsDue(now, grace))
        {
            return false;
        }

        shift.Close(now, shift.AutomaticEndReason);

        // Como el composer: el turno sólo es de la sesión de la fila si empezó en el mismo instante. Un pod viejo (sin turnos) pudo cerrar
        // y abrir otra sesión sin tocarlo; ese turno viejo se cierra, pero la sesión nueva sigue.
        if (row?.ShiftStartedAt is { } sessionStartedAt && !SameInstant(sessionStartedAt, shift.StartedAt))
        {
            row = null;
        }

        // Ya fuera de turno (una carrera): Change devuelve null y la fila no cambia; sólo se cierra el turno.
        if (row?.Change(OperatorAvailabilityState.OffShift, null, null, null, AvailabilitySource.System, now) is { } entry)
        {
            availability.AddEvent(entry);
            await stopsWorking.ApplyAsync(due.TenantId, due.MemberId, row, now, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static bool SameInstant(DateTimeOffset a, DateTimeOffset b) => (a - b).Duration() < TimeSpan.FromMilliseconds(1);
}
