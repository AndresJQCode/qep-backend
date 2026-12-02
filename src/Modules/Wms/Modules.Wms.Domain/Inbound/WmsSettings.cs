namespace Modules.Wms.Domain.Inbound;

/// <summary>
/// Spec WMS 2026-11-28 §4.7: who gets a push when a task nobody was assigned becomes urgent. Stored by name in a <c>varchar(24)</c>
/// (<c>CK_settings_urgent_free_task_push</c>); a value that is not here is a new migration, not a new string.
/// </summary>
public enum UrgentFreeTaskPushMode
{
    /// <summary>Nobody (the default, and what a tenant without a row means): the feature costs nothing.</summary>
    Off,

    /// <summary>The active members who can perform that kind of task and read documents, except whoever made the change.</summary>
    WarehouseOperators,
}

public static class UrgentFreeTaskPushModes
{
    /// <summary>Exact names only (no numbers, no case folding): the API takes the name and the screen sends it back.</summary>
    public static bool TryParse(string? text, out UrgentFreeTaskPushMode mode)
    {
        mode = UrgentFreeTaskPushMode.Off;
        return text is not null
            && Enum.GetNames<UrgentFreeTaskPushMode>().Contains(text, StringComparer.Ordinal)
            && Enum.TryParse(text, ignoreCase: false, out mode);
    }
}

/// <summary>Los ajustes del WMS por tenant (spec T3a §5.1, T4 §5.7 y spec WMS 2026-11-28 §4.7): una fila por tenant, sin fila = todo en
/// su valor por defecto. La fila es única por empresa y cada sección tiene su <c>PUT</c>: <c>ReceivingEnabled</c> nace apagado y lo
/// cambia <c>PUT /settings/receiving</c> (T4); <c>UrgentFreeTaskPush</c> nace en <see cref="UrgentFreeTaskPushMode.Off"/> y lo cambia
/// <c>PUT /settings/task-push</c>. La versión es de la fila entera.</summary>
public sealed class WmsSettings
{
    private WmsSettings()
    {
    }

    public Guid TenantId { get; private set; }

    public bool ReceivingEnabled { get; private set; }

    /// <summary>T7 §5.9 (O-4): si el supervisor puede despachar un pedido corto con lo que hay (<c>accept-short</c>). Apagado por defecto: un
    /// pedido corto espera stock o se cancela (D-12).</summary>
    public bool PartialDispatchEnabled { get; private set; }

    public UrgentFreeTaskPushMode UrgentFreeTaskPush { get; private set; }

    // Spec 2026-11-30 §4.4 y §6.4 (R2): los dos umbrales por tenant. Defaults del owner (10 y 30); rangos propuestos por el spec y aprobados.
    public const short DefaultSignalLostMinutes = 10;
    public const short MinSignalLostMinutes = 2;
    public const short MaxSignalLostMinutes = 60;
    public const short DefaultInactivityMinutes = 30;
    public const short MinInactivityMinutes = 5;
    public const short MaxInactivityMinutes = 240;

    /// <summary>Sin hub ni señal durante este tiempo, el operario queda «Sin señal» (lo usa el barrido de R3).</summary>
    public short SignalLostMinutes { get; private set; }

    /// <summary>Minutos <c>Disponible</c> sin ninguna acción antes de «¿Sigues ahí?». Lo cuenta el celular; el backend sólo lo entrega.</summary>
    public short InactivityMinutes { get; private set; }

    // Spec 2026-12-01 §4.4: la tolerancia tras el fin del turno (decisión 2 del owner: 30 min) y la duración máxima de un turno fuera de
    // horario o de una bodega sin turnos (decisión 6: 10 h). Rangos propuestos por el spec y aprobados.
    public const short DefaultShiftGraceMinutes = 30;
    public const short MinShiftGraceMinutes = 0;
    public const short MaxShiftGraceMinutes = 120;
    public const short DefaultMaxShiftMinutes = 600;
    public const short MinMaxShiftMinutes = 60;
    public const short MaxMaxShiftMinutes = 960;

    /// <summary>Minutos después del fin de un turno del horario antes del cierre automático; también la ventana de inicio anticipado (D-3).
    /// Se lee al barrer: cambiarla mueve el cierre de los turnos ya abiertos.</summary>
    public short ShiftGraceMinutes { get; private set; }

    /// <summary>Duración de un turno <c>MaxDuration</c>. Se aplica al abrir el turno: cambiarla rige desde el siguiente.</summary>
    public short MaxShiftMinutes { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static WmsSettings Create(Guid tenantId, DateTimeOffset now) => Create(tenantId, false, now);

    /// <summary>La fila nace con la versión 1 y el valor que pidió quien la crea (<c>PUT</c> con <c>version = 0</c>).</summary>
    public static WmsSettings Create(Guid tenantId, bool receivingEnabled, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            ReceivingEnabled = receivingEnabled,
            UrgentFreeTaskPush = UrgentFreeTaskPushMode.Off,
            SignalLostMinutes = DefaultSignalLostMinutes,
            InactivityMinutes = DefaultInactivityMinutes,
            ShiftGraceMinutes = DefaultShiftGraceMinutes,
            MaxShiftMinutes = DefaultMaxShiftMinutes,
            Version = 1,
            UpdatedAt = now.ToUniversalTime(),
        };

    /// <summary>
    /// Cambia los dos umbrales (spec §4.4). <b>No</b> sube la versión: la sección de asignación cambia además los modos, que viven en otra
    /// tabla, y el handler sube la versión una sola vez con <see cref="MarkChanged"/> si algo cambió. Fuera de rango es un
    /// <see cref="ArgumentOutOfRangeException"/>: el validador de la petición ya lo frena con el campo.
    /// </summary>
    public bool SetThresholds(short signalLostMinutes, short inactivityMinutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(signalLostMinutes, MinSignalLostMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(signalLostMinutes, MaxSignalLostMinutes);
        ArgumentOutOfRangeException.ThrowIfLessThan(inactivityMinutes, MinInactivityMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(inactivityMinutes, MaxInactivityMinutes);

        if (SignalLostMinutes == signalLostMinutes && InactivityMinutes == inactivityMinutes)
        {
            return false;
        }

        SignalLostMinutes = signalLostMinutes;
        InactivityMinutes = inactivityMinutes;
        return true;
    }

    /// <summary>
    /// Cambia la tolerancia y la duración máxima (spec 2026-12-01 §4.4). Como <see cref="SetThresholds"/>, <b>no</b> sube la versión: el
    /// handler la sube una vez con <see cref="MarkChanged"/>. Fuera de rango es un <see cref="ArgumentOutOfRangeException"/>: el validador
    /// ya lo frena con el campo.
    /// </summary>
    public bool SetShiftLimits(short graceMinutes, short maxShiftMinutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(graceMinutes, MinShiftGraceMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(graceMinutes, MaxShiftGraceMinutes);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxShiftMinutes, MinMaxShiftMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxShiftMinutes, MaxMaxShiftMinutes);

        if (ShiftGraceMinutes == graceMinutes && MaxShiftMinutes == maxShiftMinutes)
        {
            return false;
        }

        ShiftGraceMinutes = graceMinutes;
        MaxShiftMinutes = maxShiftMinutes;
        return true;
    }

    /// <summary>Sube la versión de la fila entera: algo de la sección de asignación (umbrales o modos) cambió.</summary>
    public void MarkChanged(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>Enciende la recepción. Devuelve <c>false</c> y no toca nada si ya estaba encendida: repetir el <c>PUT</c> es 200 sin
    /// subir la versión.</summary>
    public bool Enable(DateTimeOffset now) => Set(true, now);

    /// <summary>Apaga la recepción. Quien llama comprueba antes que no haya documentos de entrada abiertos (T3a §5.1). Devuelve
    /// <c>false</c> y no toca nada si ya estaba apagada.</summary>
    public bool Disable(DateTimeOffset now) => Set(false, now);

    private bool Set(bool enabled, DateTimeOffset now)
    {
        if (ReceivingEnabled == enabled)
        {
            return false;
        }

        ReceivingEnabled = enabled;
        Version++;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>T7 §5.9: <c>PUT /settings/dispatch</c>. Devuelve <c>false</c> y no toca nada si ya tenía ese valor (200 sin subir la versión).</summary>
    public bool SetPartialDispatch(bool enabled, DateTimeOffset now)
    {
        if (PartialDispatchEnabled == enabled)
        {
            return false;
        }

        PartialDispatchEnabled = enabled;
        Version++;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>T7 §5.9: la primera escritura del despacho parcial crea la fila (versión 1, como las otras secciones).</summary>
    public static WmsSettings CreateWithPartialDispatch(Guid tenantId, bool enabled, DateTimeOffset now)
    {
        var settings = Create(tenantId, now);
        settings.PartialDispatchEnabled = enabled;
        return settings;
    }

    /// <summary>The first write of the task push switch creates the row (the client read <c>version = 0</c> from the defaults).</summary>
    public static WmsSettings CreateWithTaskPush(Guid tenantId, UrgentFreeTaskPushMode mode, DateTimeOffset now)
    {
        var settings = Create(tenantId, now);
        settings.UrgentFreeTaskPush = mode;
        return settings;
    }

    public void SetUrgentFreeTaskPush(UrgentFreeTaskPushMode mode, DateTimeOffset now)
    {
        UrgentFreeTaskPush = mode;
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }
}
