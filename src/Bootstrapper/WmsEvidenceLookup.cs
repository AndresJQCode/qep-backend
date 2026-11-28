using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Storage → Wms (novedades, spec 2026-11-26 §8.4, DA-49): qué ids son evidencia del tenant. Copia de
/// <c>QuotationFileLookup.FindManyAsync</c> sin mirar el estado: una foto tomada sin conexión llega a la novedad antes de terminar de
/// subir, así que <c>PendingUpload</c> también vale. <c>ListByIdsAsync</c> no filtra por tenant: el filtro va acá, sobre lo que llegó
/// en el mismo viaje, y otro tenant o otro tipo de dueño no viene, como un archivo que no existe.
/// </summary>
internal sealed class WmsEvidenceLookup(IFileResourceRepository repository, IObjectStorage objectStorage) : IWmsEvidenceLookup
{
    public async Task<IReadOnlySet<Guid>> FindEvidenceAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileIds);
        if (fileIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var resources = await repository.ListByIdsAsync(
            [.. fileIds.Distinct().Select(fileId => new FileResourceId(fileId))], cancellationToken);
        return resources
            .Where(resource => resource.TenantId == tenantId && resource.OwnerType == FileOwnerType.WmsEvidence)
            .Select(resource => resource.Id.Value)
            .ToHashSet();
    }

    // Una sola lectura (id = ANY) y una firma por foto disponible. Sin nombre de descarga: la foto se pinta en la ficha, no se baja, así
    // que no lleva Content-Disposition. La vida es la por defecto de Storage (PresignedUrlMinutes, 5 minutos), la misma que usa el
    // enlace de descarga de la consola (IssueDownloadUrl). `AbsoluteUri`, nunca `ToString()`: este último desescapa el query string y
    // rompe la firma.
    public async Task<IReadOnlyDictionary<Guid, string>> ReadUrlsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileIds);
        if (fileIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var resources = await repository.ListByIdsAsync(
            [.. fileIds.Distinct().Select(fileId => new FileResourceId(fileId))], cancellationToken);
        var urls = new Dictionary<Guid, string>();
        foreach (var resource in resources.Where(resource => resource.TenantId == tenantId
                     && resource.OwnerType == FileOwnerType.WmsEvidence
                     && resource.Status == FileResourceStatus.Available))
        {
            var url = await objectStorage.CreatePresignedDownloadUrlAsync(resource.StorageKey, null, cancellationToken);
            urls[resource.Id.Value] = url.AbsoluteUri;
        }

        return urls;
    }
}
