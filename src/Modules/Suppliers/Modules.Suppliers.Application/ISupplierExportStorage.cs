namespace Modules.Suppliers.Application;

/// <summary>
/// Deja el Excel exportado en el almacenamiento, lo registra como archivo descargable con el permiso de
/// lectura de proveedores y devuelve hasta cuándo se puede descargar.
/// Puerto en Application con adaptador en el composition root: este módulo no puede referenciar
/// <c>Modules.Storage</c> (<c>SuppliersLayerTests</c> lo verifica).
/// </summary>
public interface ISupplierExportStorage
{
    Task<SupplierExportUpload> UploadAsync(
        Guid tenantId,
        Guid fileId,
        string fileName,
        byte[] content,
        CancellationToken cancellationToken);
}

/// <summary>Hasta cuándo se puede descargar: el correo tiene que decirle al destinatario cuándo caduca.</summary>
public sealed record SupplierExportUpload(DateTimeOffset ExpiresAt);
