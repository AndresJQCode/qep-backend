namespace Modules.Wms.Domain.Inbound;

/// <summary>Los ajustes del WMS por tenant (spec T3a §5.1): una fila por tenant, sin fila = todo apagado. <c>ReceivingEnabled</c> nace
/// apagado y T3a no tiene método ni ruta que lo encienda: lo hace T4 (almacenamiento dirigido).</summary>
public sealed class WmsSettings
{
    private WmsSettings()
    {
    }

    public Guid TenantId { get; private set; }

    public bool ReceivingEnabled { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static WmsSettings Create(Guid tenantId, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            ReceivingEnabled = false,
            Version = 1,
            UpdatedAt = now.ToUniversalTime(),
        };
}
