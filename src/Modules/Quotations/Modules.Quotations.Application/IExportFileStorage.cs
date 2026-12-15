using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Sube el Excel de una exportación y lo registra en Storage como archivo del tenant. No entrega ninguna URL prefirmada: la descarga
/// va por <c>POST /files/{id}/download-url</c> con la sesión de quien abre el enlace. Puerto en Application y
/// adaptador en el composition root, igual que <c>ICustomerExportStorage</c>: Quotations no puede
/// referenciar Storage (QuotationsLayerTests lo impide).
///
/// Recibe la ruta del temporal y no los bytes: el writer arma el Excel en streaming a disco para
/// no tener las filas en memoria, y si algún día Storage acepta un stream, el cambio queda en el
/// adaptador —hoy lo lee entero, pero ya comprimido—.
/// </summary>
public interface IExportFileStorage
{
    Task<ExportFileUpload> UploadAsync(
        Guid tenantId,
        Guid fileId,
        ExportJobKind kind,
        string fileName,
        string filePath,
        CancellationToken cancellationToken);
}

/// <summary>Hasta cuándo Storage emite la descarga: el correo dice el vencimiento.</summary>
public sealed record ExportFileUpload(DateTimeOffset ExpiresAt);
