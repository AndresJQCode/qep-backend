namespace Modules.Suppliers.Application;

/// <summary>
/// Encola el aviso de que una exportación quedó lista para que Notifications mande el correo.
/// Va por outbox: commitea en la misma transacción que la auditoría y un fallo del proveedor de
/// correo no tumba el request que ya subió el archivo. El evento lleva el <c>fileId</c>, no una URL prefirmada:
/// Notifications arma el enlace a la pantalla de la SPA, que pide <c>download-url</c> con la sesión de quien lo abre.
/// </summary>
public interface ISupplierExportEventPublisher
{
    void Publish(
        Guid tenantId,
        Guid subjectId,
        Guid fileId,
        string fileName,
        int supplierCount,
        DateTimeOffset expiresAt,
        DateTimeOffset occurredAt);
}
