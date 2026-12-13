using Modules.Catalog.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// Adapta el almacenamiento de <c>Storage</c> al puerto que <c>catalog</c> declara para dejar ahí el Excel exportado. Gemelo de
/// <see cref="CustomerExportStorage"/>, y por el mismo motivo vive acá: ningún módulo de negocio referencia al otro, y el composition
/// root es el único lugar donde ese acoplamiento es legítimo.
///
/// El archivo queda registrado como <see cref="FileResource"/> de dueño <see cref="FileOwnerType.ProductExport"/> (por
/// <see cref="ServerExportFileStore"/>): se descarga por <c>POST /files/{id}/download-url</c> con la sesión de quien lo pide y el permiso
/// de lectura de productos. No se entrega ninguna URL prefirmada reenviable.
/// </summary>
internal sealed class ProductExportStorage(ServerExportFileStore store) : IProductExportStorage
{
    public async Task<ProductExportUpload> UploadAsync(
        Guid tenantId, Guid fileId, string fileName, byte[] content, CancellationToken cancellationToken) =>
        new(await store.StoreAsync(tenantId, fileId, FileOwnerType.ProductExport, "catalog", fileName, content, cancellationToken));
}
