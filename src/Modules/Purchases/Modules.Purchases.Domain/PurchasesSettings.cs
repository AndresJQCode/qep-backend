namespace Modules.Purchases.Domain;

/// <summary>
/// Los ajustes de Compras por tenant (spec 2026-12-03): una fila por tenant, y sin fila todo está en su valor por defecto
/// (<see cref="AutoConfirmOnSend"/> apagado, versión 0 para el cliente). La versión es de la fila entera y viaja en el cuerpo
/// del <c>PUT</c>.
/// </summary>
public sealed class PurchasesSettings
{
    private PurchasesSettings()
    {
    }

    public Guid TenantId { get; private set; }

    /// <summary>
    /// Si enviar una orden externa la deja confirmada en el mismo guardado, tal cual se pidió. Las órdenes vinculadas lo
    /// ignoran: las confirma el mayorista.
    /// </summary>
    public bool AutoConfirmOnSend { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>La fila nace con la versión 1 y el valor que pidió quien la crea (<c>PUT</c> con <c>version = 0</c>).</summary>
    public static PurchasesSettings Create(Guid tenantId, bool autoConfirmOnSend, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            AutoConfirmOnSend = autoConfirmOnSend,
            Version = 1,
            UpdatedAt = now.ToUniversalTime(),
        };

    /// <summary>
    /// Cambia el valor. Devuelve <c>false</c> y no toca nada si ya tenía ese valor: repetir el <c>PUT</c> es 200 sin subir la
    /// versión.
    /// </summary>
    public bool SetAutoConfirmOnSend(bool value, DateTimeOffset now)
    {
        if (AutoConfirmOnSend == value)
        {
            return false;
        }

        AutoConfirmOnSend = value;
        Version++;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }
}
