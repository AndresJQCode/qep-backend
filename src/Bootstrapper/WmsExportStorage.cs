using Modules.Storage.Domain;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Adapta el almacenamiento de <c>Storage</c> al puerto que <c>wms</c> declara para dejar ahí el Excel de saldos (§24.3, S14). El export
/// queda registrado como <see cref="FileResource"/> de dueño <see cref="FileOwnerType.WmsExport"/> (por <see cref="ServerExportFileStore"/>):
/// el <c>fileId</c> que recibe la pantalla se descarga por <c>POST /files/{id}/download-url</c>, y listarlo o descargarlo exige además
/// <c>wms.stock.export</c>. Ninguna URL prefirmada viaja en el evento ni en el correo.
/// </summary>
internal sealed class WmsExportStorage(ServerExportFileStore store) : IWmsExportStorage
{
    public async Task<WmsExportUpload> UploadAsync(
        Guid tenantId, Guid fileId, string fileName, byte[] content, CancellationToken cancellationToken) =>
        new(await store.StoreAsync(tenantId, fileId, FileOwnerType.WmsExport, "wms", fileName, content, cancellationToken));
}
