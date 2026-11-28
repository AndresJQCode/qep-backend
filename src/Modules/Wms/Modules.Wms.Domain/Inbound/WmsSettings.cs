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

/// <summary>Los ajustes del WMS por tenant (spec T3a §5.1): una fila por tenant, sin fila = todo en su valor por defecto.
/// <c>ReceivingEnabled</c> nace apagado y T3a no tiene método ni ruta que lo encienda: lo hace T4 (almacenamiento dirigido).
/// <c>UrgentFreeTaskPush</c> (spec WMS 2026-11-28 §4.7) nace en <see cref="UrgentFreeTaskPushMode.Off"/>.</summary>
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

    public static WmsSettings Create(Guid tenantId, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            ReceivingEnabled = false,
            UrgentFreeTaskPush = UrgentFreeTaskPushMode.Off,
            Version = 1,
            UpdatedAt = now.ToUniversalTime(),
        };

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
