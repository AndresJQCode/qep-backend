namespace Modules.Wms.Domain.Shifts;

/// <summary>Spec 2026-12-01 §4.1: cómo terminó un turno del operario. Viaja y se guarda por nombre.</summary>
public enum ShiftEndReason
{
    /// <summary>El operario marcó «Fuera de turno» (o cerró sesión).</summary>
    Operator,

    /// <summary>Cierre automático por horario: el «Fin de turno» del owner.</summary>
    ShiftEnd,

    /// <summary>Cierre automático al cumplirse la duración máxima del tenant.</summary>
    MaxDuration,
}

/// <summary>
/// Spec 2026-12-01 §4.6: el turno del operario (<c>wms.operator_shifts</c>), una fila por turno iniciado. Lo abre el <c>PUT /me/availability</c>
/// que pasa a <c>Available</c> desde fuera de turno, con lo que resolvió <see cref="ShiftScheduleCalculator.Resolve"/> en la bodega pedida; su
/// fin queda fijo al abrir (D-5: editar el horario no lo mueve). Inmutable salvo la extensión (S3) y el cierre. <b>A lo sumo uno abierto por
/// membresía</b> (índice único parcial <c>IX_operator_shifts_open</c>). El motivo «Fin de turno» vive aquí (<see cref="EndReason"/>) y no en
/// <c>PauseReason</c> (§4.7): el historial de disponibilidad sólo ve un <c>OffShift</c> con <c>source = System</c>.
/// </summary>
public sealed class OperatorShift
{
    private OperatorShift()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>La membresía (Tenancy); entra en <c>WmsUserReferenceProbe</c>.</summary>
    public Guid MemberId { get; private set; }

    /// <summary>La bodega donde inició. Cambiar de bodega en turno no la cambia ni recalcula el fin.</summary>
    public Guid WarehouseId { get; private set; }

    /// <summary>El turno del horario que abrió; sin FK, el turno puede borrarse después. <c>null</c> fuera de horario.</summary>
    public Guid? ScheduleShiftId { get; private set; }

    /// <summary>Copia del nombre al abrir: la pantalla no depende de que el turno siga en el horario.</summary>
    public string? ShiftName { get; private set; }

    /// <summary>El día al que pertenece: el día local en que empieza la ocurrencia (decisión 3), o el del inicio sin turno.</summary>
    public DateOnly BusinessDay { get; private set; }

    /// <summary>El mismo instante que <c>OperatorAvailability.ShiftStartedAt</c>.</summary>
    public DateTimeOffset StartedAt { get; private set; }

    /// <summary>El fin al abrir, sin extensiones.</summary>
    public DateTimeOffset ScheduledEndsAt { get; private set; }

    /// <summary>El fin vigente; sube con cada extensión (S3).</summary>
    public DateTimeOffset EndsAt { get; private set; }

    public ShiftEndKind EndKind { get; private set; }

    /// <summary>La marca de la decisión 5: inició fuera del horario de una bodega que tiene turnos.</summary>
    public bool OutOfSchedule { get; private set; }

    /// <summary>Suma de las extensiones (lectura barata para el tablero). Cero hasta S3.</summary>
    public int ExtendedMinutes { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    public ShiftEndReason? EndReason { get; private set; }

    public bool IsOpen => EndedAt is null;

    /// <summary>El motivo de un cierre automático: <see cref="ShiftEndReason.ShiftEnd"/> si el fin salió del horario,
    /// <see cref="ShiftEndReason.MaxDuration"/> si salió de la duración máxima.</summary>
    public ShiftEndReason AutomaticEndReason => EndKind == ShiftEndKind.Schedule ? ShiftEndReason.ShiftEnd : ShiftEndReason.MaxDuration;

    /// <summary>Abre el turno de quien pulsó «Iniciar turno» en <paramref name="startedAt"/>, con lo que resolvió el calculador.</summary>
    public static OperatorShift Open(Guid tenantId, Guid memberId, Guid warehouseId, OpenedShift opened, DateTimeOffset startedAt)
    {
        ArgumentNullException.ThrowIfNull(opened);
        var ends = opened.EndsAt.ToUniversalTime();
        return new OperatorShift
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MemberId = memberId,
            WarehouseId = warehouseId,
            ScheduleShiftId = opened.ScheduleShiftId,
            ShiftName = opened.Name,
            BusinessDay = opened.BusinessDay,
            StartedAt = startedAt.ToUniversalTime(),
            ScheduledEndsAt = ends,
            EndsAt = ends,
            EndKind = opened.EndKind,
            OutOfSchedule = opened.OutOfSchedule,
            ExtendedMinutes = 0,
        };
    }

    /// <summary>El cierre real con la tolerancia de ahora (§4.4: la tolerancia se lee al barrer, así que cambiarla mueve los abiertos).</summary>
    public DateTimeOffset ClosesAt(int graceMinutes) => ShiftClosePolicy.ClosesAt(EndsAt, EndKind, graceMinutes);

    /// <summary>Cuándo suena el aviso «Tu turno termina en 15 min» (D-4).</summary>
    public DateTimeOffset WarnAt(int graceMinutes) => ShiftClosePolicy.WarnAt(ClosesAt(graceMinutes));

    /// <summary>Abierto y ya en su cierre: lo que revalida el cierre automático bajo los candados.</summary>
    public bool IsDue(DateTimeOffset now, int graceMinutes) => IsOpen && now.ToUniversalTime() >= ClosesAt(graceMinutes);

    /// <summary>Cierra el turno con su motivo. Devuelve <c>false</c> y no cambia nada si ya estaba cerrado (gana el primer cierre).</summary>
    public bool Close(DateTimeOffset now, ShiftEndReason reason)
    {
        if (!IsOpen)
        {
            return false;
        }

        EndedAt = now.ToUniversalTime();
        EndReason = reason;
        return true;
    }
}
