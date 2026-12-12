namespace Modules.Catalog.Application;

/// <summary>
/// Deja el Excel exportado en el almacenamiento y lo registra como archivo descargable con el
/// permiso de lectura de productos; devuelve hasta cuando se puede descargar.
///
/// Puerto en Application con adaptador en el composition root, por la misma razon que
/// <see cref="IProductImageLookup"/>: <c>Modules.Catalog.Application</c> no puede referenciar otro
/// modulo de negocio —<c>CatalogLayerTests</c> lo verifica— y el almacenamiento vive en
/// <c>Modules.Storage</c>. Este modulo describe lo que necesita; donde termina el archivo y como se
/// descarga (por <c>download-url</c> de Storage, con la sesion) es problema del adaptador.
/// </summary>
public interface IProductExportStorage
{
    Task<ProductExportUpload> UploadAsync(
        Guid tenantId,
        Guid fileId,
        string fileName,
        byte[] content,
        CancellationToken cancellationToken);
}

/// <summary>
/// Hasta cuando se puede descargar. La expiracion viaja porque el correo se la tiene que decir al
/// destinatario: un enlace que caduca sin aviso se lee como un error del sistema.
/// </summary>
public sealed record ProductExportUpload(DateTimeOffset ExpiresAt);
