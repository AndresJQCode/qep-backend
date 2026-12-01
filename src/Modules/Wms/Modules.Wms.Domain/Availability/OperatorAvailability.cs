namespace Modules.Wms.Domain.Availability;

/// <summary>
/// Spec 2026-11-30 §4.3: el estado del operario, una fila por <b>membresía</b> (<c>wms.operator_availability</c>, PK
/// <c>tenant_id, member_id</c>): es de la persona en la empresa, no del celular, así que dos celulares del mismo operario ven lo mismo.
/// <see cref="Change"/> es la única puerta (también para la tarjeta de turnos, con <see cref="AvailabilitySource.System"/>). Pausar o salir
/// de turno <b>no toca</b> la tarea en curso: el reclamo sigue hasta su <c>LeaseDuration</c> (decisión del owner).
/// </summary>
public sealed class OperatorAvailability
{
    /// <summary>El mismo largo que el dispositivo de una tarea (<c>WarehouseTask.DeviceIdMaxLength</c>): la app manda el mismo id. Repetido
    /// y no referenciado para que esta área del dominio no dependa de <c>Tasks</c>.</summary>
    public const int DeviceIdMaxLength = 64;

    private OperatorAvailability()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid MemberId { get; private set; }

    public OperatorAvailabilityState State { get; private set; }

    /// <summary>Obligatorio si y sólo si <see cref="State"/> es <see cref="OperatorAvailabilityState.Paused"/> (<c>CK_operator_availability_pause</c>).</summary>
    public PauseReason? PauseReason { get; private set; }

    /// <summary>La bodega donde inició o cambió el turno. Se conserva al salir: el tablero de esa bodega lo sigue mostrando «Fuera de turno».</summary>
    public Guid? WarehouseId { get; private set; }

    /// <summary>El dispositivo del último cambio; <c>null</c> si lo hizo el sistema.</summary>
    public string? DeviceId { get; private set; }

    /// <summary>Hora del servidor del último cambio efectivo: el contador «En pausa desde» la usa, no la del celular.</summary>
    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>Se fija al pasar de <see cref="OperatorAvailabilityState.OffShift"/> a <see cref="OperatorAvailabilityState.Available"/>; lo
    /// conservan las pausas y la salida (es el inicio del último turno).</summary>
    public DateTimeOffset? ShiftStartedAt { get; private set; }

    /// <summary>Última señal (spec §6). Un cambio de estado es señal; el hub la escribe desde R3.</summary>
    public DateTimeOffset SignalSeenAt { get; private set; }

    /// <summary>Lo pone el barrido de señal (R3) y lo limpia cualquier señal. Con él, la lectura dice <c>NoSignal</c>.</summary>
    public DateTimeOffset? SignalLostAt { get; private set; }

    /// <summary>Sube en cada cambio efectivo; ordena los <c>wmsAvailabilityChanged</c> del hub. Una fila nueva nace en 0.</summary>
    public long Version { get; private set; }

    /// <summary>Una fila que todavía no existía: fuera de turno y versión 0, igual que la lectura sin fila. Quien la crea la cambia enseguida.</summary>
    public static OperatorAvailability Create(Guid tenantId, Guid memberId, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            MemberId = memberId,
            State = OperatorAvailabilityState.OffShift,
            ChangedAt = now.ToUniversalTime(),
            SignalSeenAt = now.ToUniversalTime(),
            Version = 0,
        };

    /// <summary>
    /// Aplica un cambio y devuelve su entrada del historial, o <c>null</c> si no cambia nada (repetir el mismo estado, motivo y bodega es
    /// idempotente y no sube la versión). <c>OffShift</c> → <c>Paused</c> es 422 <c>wms.availability.invalid_transition</c>: primero se
    /// inicia turno. Con <c>OffShift</c> la bodega que llega se ignora y se conserva la anterior. Lo que el validador de la petición ya
    /// rechaza (motivo con un estado que no es pausa, pausa sin motivo, sin bodega, sin dispositivo) aquí es un <see cref="ArgumentException"/>.
    /// </summary>
    public OperatorAvailabilityEvent? Change(
        OperatorAvailabilityState state,
        PauseReason? reason,
        Guid? warehouseId,
        string? deviceId,
        AvailabilitySource source,
        DateTimeOffset now)
    {
        if ((state == OperatorAvailabilityState.Paused) != reason.HasValue)
        {
            throw new ArgumentException("A pause needs a reason, and only a pause has one.", nameof(reason));
        }

        if (state != OperatorAvailabilityState.OffShift && warehouseId is null)
        {
            throw new ArgumentException("Starting or keeping a shift needs a warehouse.", nameof(warehouseId));
        }

        var device = source == AvailabilitySource.Operator ? NormalizeDevice(deviceId) : null;

        if (State == OperatorAvailabilityState.OffShift && state == OperatorAvailabilityState.Paused)
        {
            throw new WmsDomainException(
                WmsErrorCodes.AvailabilityInvalidTransition,
                "Para pausar primero tienes que iniciar el turno.");
        }

        var warehouse = state == OperatorAvailabilityState.OffShift ? WarehouseId : warehouseId;
        if (State == state && PauseReason == reason && WarehouseId == warehouse)
        {
            return null;
        }

        var at = now.ToUniversalTime();
        if (State == OperatorAvailabilityState.OffShift && state == OperatorAvailabilityState.Available)
        {
            ShiftStartedAt = at;
        }

        State = state;
        PauseReason = reason;
        WarehouseId = warehouse;
        DeviceId = device;
        ChangedAt = at;
        SignalSeenAt = at;
        SignalLostAt = null;
        Version++;

        return OperatorAvailabilityEvent.Record(TenantId, MemberId, state, reason, warehouse, device, source, at);
    }

    /// <summary>
    /// Spec 2026-12-01 §4.6 (S3): el turno se extendió. Sólo sube <see cref="Version"/>, sin evento de historial ni cambio de estado: así
    /// <c>WmsUnitOfWork</c> manda <c>wmsAvailabilityChanged</c> a los otros dispositivos del operario (publica sólo si la versión se movió) y
    /// <c>wmsOperatorsChanged</c> a su bodega, y la app reprograma la alarma de <c>warnAt</c>. Sólo en turno.
    /// </summary>
    public void TouchShift()
    {
        if (State == OperatorAvailabilityState.OffShift)
        {
            throw new InvalidOperationException("Only an operator on shift can extend it.");
        }

        Version++;
    }

    /// <summary>
    /// Spec 2026-11-30 §6.1 y §6.3 (R3): una señal (el hub conectó o desconectó, o el barrido lo vio conectado). Fija
    /// <see cref="SignalSeenAt"/> (nunca hacia atrás) y limpia <see cref="SignalLostAt"/>. Devuelve <c>true</c> si recuperó la señal. No sube
    /// la versión ni va al historial: no es un cambio de estado.
    /// </summary>
    public bool SeeSignal(DateTimeOffset now)
    {
        var at = now.ToUniversalTime();
        if (at > SignalSeenAt)
        {
            SignalSeenAt = at;
        }

        var recovered = SignalLostAt is not null;
        SignalLostAt = null;
        return recovered;
    }

    /// <summary>
    /// Spec §6.3: el barrido no lo encontró conectado pasado el umbral del tenant. Sólo en turno (fuera de turno no hay señal que perder) y
    /// una vez: si ya estaba sin señal conserva el primer momento. Devuelve <c>true</c> si la perdió ahora. No sube la versión.
    /// </summary>
    public bool LoseSignal(DateTimeOffset now)
    {
        if (State == OperatorAvailabilityState.OffShift || SignalLostAt is not null)
        {
            return false;
        }

        SignalLostAt = now.ToUniversalTime();
        return true;
    }

    private static string NormalizeDevice(string? deviceId)
    {
        var trimmed = deviceId?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > DeviceIdMaxLength
            ? throw new ArgumentException($"The device id has between 1 and {DeviceIdMaxLength} characters.", nameof(deviceId))
            : trimmed;
    }
}

/// <summary>
/// Spec §4.3: una fila de <c>wms.operator_availability_events</c> por cambio efectivo. Inmutable: es lo que la productividad leerá para
/// descontar pausas y fuera de turno. Las transiciones de señal no van aquí (son ruido): quedan en la fila del estado.
/// </summary>
public sealed class OperatorAvailabilityEvent
{
    private OperatorAvailabilityEvent()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MemberId { get; private set; }

    public OperatorAvailabilityState State { get; private set; }

    public PauseReason? PauseReason { get; private set; }

    public Guid? WarehouseId { get; private set; }

    /// <summary><c>null</c> si lo hizo el sistema.</summary>
    public string? DeviceId { get; private set; }

    public AvailabilitySource Source { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    internal static OperatorAvailabilityEvent Record(
        Guid tenantId,
        Guid memberId,
        OperatorAvailabilityState state,
        PauseReason? reason,
        Guid? warehouseId,
        string? deviceId,
        AvailabilitySource source,
        DateTimeOffset occurredAt) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MemberId = memberId,
            State = state,
            PauseReason = reason,
            WarehouseId = warehouseId,
            DeviceId = deviceId,
            Source = source,
            OccurredAt = occurredAt,
        };
}
