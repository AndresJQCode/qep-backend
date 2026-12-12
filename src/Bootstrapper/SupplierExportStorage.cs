using Modules.Storage.Domain;
using Modules.Suppliers.Application;

namespace Bootstrapper;

/// <summary>
/// Adapta el almacenamiento de <c>Storage</c> al puerto que <c>suppliers</c> declara para dejar ahí el Excel exportado. Mismo criterio que
/// <see cref="CustomerExportStorage"/>: ningún módulo de negocio referencia al otro, y el composition root es el único lugar donde ese
/// acoplamiento es legítimo.
///
/// El archivo queda registrado como <see cref="FileResource"/> de dueño <see cref="FileOwnerType.SupplierExport"/> (por
/// <see cref="ServerExportFileStore"/>): se descarga por <c>POST /files/{id}/download-url</c> con la sesión de quien lo pide y el permiso
/// de lectura de proveedores. No se entrega ninguna URL prefirmada reenviable.
/// </summary>
internal sealed class SupplierExportStorage(ServerExportFileStore store) : ISupplierExportStorage
{
    public async Task<SupplierExportUpload> UploadAsync(
        Guid tenantId, Guid fileId, string fileName, byte[] content, CancellationToken cancellationToken) =>
        new(await store.StoreAsync(tenantId, fileId, FileOwnerType.SupplierExport, "suppliers", fileName, content, cancellationToken));
}
