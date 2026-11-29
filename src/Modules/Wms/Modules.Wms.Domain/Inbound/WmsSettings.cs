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

    public UrgentFreeTaskPushMode UrgentFreeTaskPush { get; private set; }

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
            Version = 1,
            UpdatedAt = now.ToUniversalTime(),
        };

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
