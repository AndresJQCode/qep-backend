using Modules.Catalog.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// Adapta el almacén de archivos de `Storage` al puerto que `catalog` declara.
///
/// **Vive acá y no en ninguno de los dos módulos, y eso es la decisión 1 del spec de `CAT-05`.**
/// `Modules.Catalog.Application` no referencia `Modules.Storage.Application`: el acoplamiento
/// entre dos módulos de negocio queda en el composition root, que ya referencia a los dos y cuyo
/// trabajo es exactamente cablearlos. `CatalogLayerTests` verifica que siga siendo así.
///
/// **No decide nada.** Traduce el agregado de `Storage` al vocabulario de `catalog` y devuelve el
/// dato crudo, incluido el `TenantId`: las reglas —tenant, disponibilidad y tipo— son de
/// `ProductImageResolver`. Filtrar por tenant acá sería más cómodo y escondería la garantía
/// justamente donde no se puede probar contra el mecanismo ausente.
/// </summary>
internal sealed class ProductImageLookup(
    IFileResourceRepository repository,
    IPublicObjectStorage publicStorage) : IProductImageLookup
{
    public async Task<ProductImageRef?> FindAsync(
        Guid fileId,
        CancellationToken cancellationToken)
    {
        var resource = await repository.GetAsync(new FileResourceId(fileId), cancellationToken);
        // Un archivo de dueño de sistema (adjunto de Soporte) o que pide un permiso extra (export de WMS) no existe para Catalog: no
        // puede ser foto de un producto (FileOwnerModules.IsReferenceableByOtherModules). Es filtrar por tipo, no por tenant: la regla
        // de tenant sigue en ProductImageResolver.
        return resource is null || !FileOwnerModules.IsReferenceableByOtherModules(resource.OwnerType) ? null : ToRef(resource);
    }

    public async Task<IReadOnlyDictionary<Guid, ProductImageRef>> FindManyAsync(
        IReadOnlyCollection<Guid> fileIds,
        CancellationToken cancellationToken)
    {
        if (fileIds.Count == 0)
        {
            return new Dictionary<Guid, ProductImageRef>();
        }

        // Una sola consulta para todas las portadas, con la misma semántica de GetAsync: sin
        // filtro de tenant, que sigue siendo de ProductImageResolver. Un id que no existe
        // simplemente no aparece.
        var ids = fileIds.Distinct().Select(fileId => new FileResourceId(fileId)).ToArray();
        var resources = await repository.ListByIdsAsync(ids, cancellationToken);
        return resources
            .Where(resource => FileOwnerModules.IsReferenceableByOtherModules(resource.OwnerType))
            .ToDictionary(resource => resource.Id.Value, ToRef);
    }

    private ProductImageRef ToRef(FileResource resource) =>
        new(
            resource.Id.Value,
            resource.TenantId,
            resource.MimeType,
            resource.Status == FileResourceStatus.Available,
            PublicUrlOf(resource),
            // La miniatura la calcula Storage, dueño del esquema de claves públicas; sin variante o sin publicar, null.
            FilePublicUrls.VariantUrlOf(resource, FilePublicUrls.ThumbnailVariant, publicStorage));

    // Misma condición que `StorageDtos`: hay URL pública sólo si el archivo fue publicado —tiene
    // PublicStorageKey— y el almacenamiento público está configurado. Sin las dos, `null`, y el
    // producto simplemente no trae URL.
    private string? PublicUrlOf(FileResource resource) =>
        resource.PublicStorageKey is { } key && publicStorage.IsConfigured
            ? publicStorage.GetUrl(key)
            : null;
}
