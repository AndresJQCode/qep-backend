namespace Modules.Wms.Domain.Inbound;

/// <summary>Los ajustes del WMS por tenant (spec T3a §5.1 y T4 §5.7): una fila por tenant, sin fila = todo apagado. La fila es única
/// por empresa y la comparte la tarjeta del aviso en vivo (<c>urgent_free_task_push</c>, que suma esa rama); aquí vive
/// <c>ReceivingEnabled</c>, que nace apagado y enciende <c>PUT /settings/receiving</c> (T4).</summary>
public sealed class WmsSettings
{
    private WmsSettings()
    {
    }

    public Guid TenantId { get; private set; }

    public bool ReceivingEnabled { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static WmsSettings Create(Guid tenantId, DateTimeOffset now) => Create(tenantId, false, now);

    /// <summary>La fila nace con la versión 1 y el valor que pidió quien la crea (<c>PUT</c> con <c>version = 0</c>).</summary>
    public static WmsSettings Create(Guid tenantId, bool receivingEnabled, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            ReceivingEnabled = receivingEnabled,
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
}
