namespace Modules.Wms.Application;

/// <summary>Cuándo vence un Excel exportado. La descarga va por <c>download-url</c> de Storage con el <c>fileId</c>, no por una URL prefirmada.</summary>
public sealed record WmsExportUpload(DateTimeOffset ExpiresAt);

/// <summary>Deja el Excel de saldos en el almacenamiento y lo registra como archivo descargable con <c>wms.stock.export</c>. Wms no referencia Storage: el adaptador está en Bootstrapper,
/// como el de Suppliers. <c>fileId</c> lo genera el handler para que el evento, la auditoría y la clave del objeto lo compartan.</summary>
public interface IWmsExportStorage
{
    Task<WmsExportUpload> UploadAsync(Guid tenantId, Guid fileId, string fileName, byte[] content, CancellationToken cancellationToken);
}
