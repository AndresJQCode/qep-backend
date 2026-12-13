using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// Adapta el puerto de exportaciones de Quotations (<see cref="IExportFileStorage"/>) al almacenamiento compartido de Storage
/// (<see cref="ServerExportFileStore"/>), con el mismo criterio que <see cref="CustomerExportStorage"/>: ningún módulo de negocio
/// referencia al otro, y el composition root es el único lugar donde ese acoplamiento es legítimo.
///
/// El Excel queda registrado como <see cref="FileResource"/> del dueño que le toca al tipo del job
/// (<see cref="FileOwnerType.QuotationExport"/> u <see cref="FileOwnerType.OrderExport"/>), bajo <c>exports/</c>, que es el prefijo de la
/// regla de lifecycle del bucket privado. No se entrega ninguna URL prefirmada: la descarga va por <c>POST /files/{id}/download-url</c>,
/// con la sesión de quien abre el enlace y el permiso del endpoint que pidió la exportación. Cada intento del job trae su propio
/// <c>fileId</c>, porque la fila de Storage no admite repetirlo.
/// </summary>
internal sealed class ExportFileStorage(ServerExportFileStore store) : IExportFileStorage
{
    public async Task<ExportFileUpload> UploadAsync(
        Guid tenantId,
        Guid fileId,
        ExportJobKind kind,
        string fileName,
        string filePath,
        CancellationToken cancellationToken)
    {
        var (ownerType, folder) = kind switch
        {
            ExportJobKind.Quotations => (FileOwnerType.QuotationExport, "quotations"),
            ExportJobKind.Orders => (FileOwnerType.OrderExport, "orders"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The job kind has no export owner type."),
        };

        // A bytes porque IObjectStorage sólo sube byte[]. Es el .xlsx comprimido —órdenes de
        // magnitud menos que el grafo de celdas que armaba ClosedXML—, no las filas.
        var content = await File.ReadAllBytesAsync(filePath, cancellationToken);
        return new ExportFileUpload(
            await store.StoreAsync(tenantId, fileId, ownerType, folder, fileName, content, cancellationToken));
    }
}
