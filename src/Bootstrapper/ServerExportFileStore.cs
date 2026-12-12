using System.Security.Cryptography;
using BuildingBlocks.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// El almacenamiento compartido de las exportaciones a Excel que genera el servidor (clientes, productos, proveedores, saldos de WMS, cotizaciones y pedidos):
/// sube el archivo bajo <c>exports/</c> y lo registra como <see cref="FileResource"/> <c>Available</c> del dueño que le toca
/// (<see cref="ServerGeneratedFiles"/>). No firma ninguna URL: la descarga va por <c>POST /files/{id}/download-url</c>, con la sesión de
/// quien la pide, y <see cref="FileOwnerModules"/> exige el módulo encendido y el permiso de lectura del módulo dueño.
///
/// Cada módulo conserva su puerto en Application (ninguno referencia a Storage) y su adaptador fino de Bootstrapper delega acá.
///
/// El objeto vive bajo <c>exports/</c>, cuya regla de lifecycle del bucket lo borra a los dos días (README «Reportes exportados»): por eso
/// Storage solo emite el enlace durante <see cref="FileResource.ExportDownloadWindow"/> y la fila vencida responde
/// <c>storage.file.expired</c> en vez de un enlace muerto. La fila es del esquema de Storage y se guarda con su propia unidad de trabajo,
/// antes que el evento y la auditoría del módulo productor: si el guardado de éste falla queda una fila sin correo, que vence sola;
/// nunca un correo con un archivo que no se puede descargar.
/// </summary>
internal sealed class ServerExportFileStore(
    IObjectStorage objectStorage,
    IFileResourceRepository files,
    IStorageUnitOfWork storageUnitOfWork,
    IClock clock)
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const string ExportPrefix = "exports";

    // El fileId (v7) es también el nombre del objeto: evita que dos exportaciones del mismo tenant se pisen y que se pueda adivinar.
    internal static string KeyFor(Guid tenantId, string folder, Guid fileId) =>
        $"{ExportPrefix}/tenants/{tenantId:N}/{folder}/{fileId:N}.xlsx";

    /// <returns>Hasta cuándo se puede descargar: <see cref="FileResource.ExportDownloadWindow"/> desde ahora.</returns>
    public async Task<DateTimeOffset> StoreAsync(
        Guid tenantId,
        Guid fileId,
        FileOwnerType ownerType,
        string folder,
        string fileName,
        byte[] content,
        CancellationToken cancellationToken)
    {
        if (!ServerGeneratedFiles.Includes(ownerType))
        {
            throw new ArgumentOutOfRangeException(nameof(ownerType), ownerType, "The owner type is not a server-generated export.");
        }

        var now = clock.UtcNow;

        var key = KeyFor(tenantId, folder, fileId);
        await objectStorage.UploadAsync(key, content, ExcelContentType, cancellationToken);

        // Lo genera el servidor y ya está en el bucket: no hay subida del cliente ni nada que escanear, así que el recurso nace Available.
        var resource = FileResource.CreatePendingUpload(
            new FileResourceId(fileId), tenantId, tenantId, ownerType, fileName, ExcelContentType, content.LongLength, key, now);
        resource.CompleteUpload(Convert.ToHexStringLower(SHA256.HashData(content)), content.LongLength, now);
        resource.MarkClean(now);
        files.Add(resource);
        await storageUnitOfWork.SaveChangesAsync(cancellationToken);

        return now.Add(FileResource.ExportDownloadWindow);
    }
}
