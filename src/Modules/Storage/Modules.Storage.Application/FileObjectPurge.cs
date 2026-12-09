using Modules.Storage.Domain;

namespace Modules.Storage.Application;

/// <summary>
/// Borra de R2 todo lo que un archivo pudo dejar, de los dos buckets (spec 2026-12-08 §2.7). Vive aquí, como
/// <see cref="FilePublication"/>, porque las reglas de las claves son de Application: la infraestructura que purga una empresa no
/// arma claves por su cuenta.
/// </summary>
/// <remarks>
/// Sólo para quien borra el archivo para siempre. Es idempotente (borrar una clave que no existe no falla) y un fallo de R2 sube:
/// quien llama no borra la fila y el reintento vuelve a borrar lo mismo.
/// </remarks>
public sealed class FileObjectPurge(IObjectStorage storage, FilePublication filePublication)
{
    public async Task DeleteAllObjectsAsync(FileResource resource, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var staging = StorageKey.StagingFor(resource.TenantId, resource.Id);
        string[] privateKeys =
        [
            resource.StorageKey,
            .. resource.Variants.Select(variant => variant.StorageKey),
            staging,
            StorageKey.ProcessedMarkerFor(staging),
        ];
        foreach (var key in privateKeys.Distinct(StringComparer.Ordinal))
        {
            await storage.DeleteAsync(key, cancellationToken);
        }

        await filePublication.RemovePublicCopiesAsync(resource, cancellationToken);
    }
}
