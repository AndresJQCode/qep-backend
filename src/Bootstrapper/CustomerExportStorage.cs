using Modules.Customers.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// Adapta el almacenamiento de <c>Storage</c> al puerto que <c>customers</c> declara para dejar ahí el Excel exportado. Mismo criterio que
/// <see cref="QuotationFileLookup"/> y <c>ProductImageLookup</c>: ningún módulo de negocio referencia al otro, y el composition root
/// —que ya referencia a los dos— es el único lugar donde ese acoplamiento es legítimo.
///
/// El archivo queda registrado como <see cref="FileResource"/> de dueño <see cref="FileOwnerType.CustomerExport"/> (por
/// <see cref="ServerExportFileStore"/>): se descarga por <c>POST /files/{id}/download-url</c> con la sesión de quien lo pide y el permiso
/// de lectura de clientes. No se entrega ninguna URL prefirmada reenviable.
/// </summary>
internal sealed class CustomerExportStorage(ServerExportFileStore store) : ICustomerExportStorage
{
    public async Task<CustomerExportUpload> UploadAsync(
        Guid tenantId, Guid fileId, string fileName, byte[] content, CancellationToken cancellationToken) =>
        new(await store.StoreAsync(tenantId, fileId, FileOwnerType.CustomerExport, "customers", fileName, content, cancellationToken));
}
