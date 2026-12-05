using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Store.Application;

namespace Bootstrapper;

/// <summary>
/// Storage → Store: el banner (de escritorio y de celular) y el icono de la app. A diferencia de <see cref="ProductImageLookup"/>, que devuelve el dato crudo y deja
/// la regla a su resolver, acá la regla vive en el adaptador (como en <see cref="TenantLogoStorage"/>): «qué archivo puede ser el banner
/// (o el icono) de una tienda» es una pregunta de Storage que Store sólo necesita responder con una URL o con nada.
/// </summary>
internal sealed class StoreFileLookup(IFileResourceRepository repository, IPublicObjectStorage publicStorage) : IStoreFileLookup
{
    // Los mismos tipos que admite el logo del tenant: sin SVG, que serviría script desde el bucket público.
    private static readonly HashSet<string> ImageMimeTypes =
        new(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/webp" };

    // Spec 2026-12-05: cada versión del banner exige su dueño. Escritorio es Store (el banner de siempre) y celular StoreMobileBanner:
    // Storage elige el perfil de optimización por el dueño, así que una versión puesta en el campo de la otra no sirve.
    public Task<string?> FindDesktopBannerAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
        FindBannerAsync(tenantId, fileId, FileOwnerType.Store, cancellationToken);

    public Task<string?> FindMobileBannerAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
        FindBannerAsync(tenantId, fileId, FileOwnerType.StoreMobileBanner, cancellationToken);

    private async Task<string?> FindBannerAsync(
        Guid tenantId, Guid fileId, FileOwnerType ownerType, CancellationToken cancellationToken)
    {
        var (resource, key) = await FindPublishedAsync(tenantId, fileId, ownerType, cancellationToken);
        return resource is null ? null : publicStorage.GetUrl(key!);
    }

    // Spec 2026-12-05: las mismas condiciones que el banner salvo el dueño (StoreIcon), más las tres variantes. Si falta cualquiera, null:
    // el storefront no puede armar el manifest a medias.
    public async Task<StoreIconUrls?> FindPublicIconAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken)
    {
        var (resource, key) = await FindPublishedAsync(tenantId, fileId, FileOwnerType.StoreIcon, cancellationToken);
        if (resource is null
            || FilePublicUrls.VariantUrlOf(resource, FilePublicUrls.StoreIcon192Variant, publicStorage) is not { } url192
            || FilePublicUrls.VariantUrlOf(resource, FilePublicUrls.StoreIcon512Variant, publicStorage) is not { } url512
            || FilePublicUrls.VariantUrlOf(resource, FilePublicUrls.StoreIcon180Variant, publicStorage) is not { } url180)
        {
            return null;
        }

        return new StoreIconUrls(publicStorage.GetUrl(key!), url192, url512, url180);
    }

    private async Task<(FileResource? Resource, string? PublicKey)> FindPublishedAsync(
        Guid tenantId, Guid fileId, FileOwnerType ownerType, CancellationToken cancellationToken)
    {
        var resource = await repository.GetAsync(new FileResourceId(fileId), cancellationToken);

        // Un solo null para «no existe», «es de otro tenant» y «no sirve»: distinguirlos confirmaría que el id existe en otro tenant.
        if (resource is null
            || resource.TenantId != tenantId
            || resource.OwnerType != ownerType
            || resource.OwnerId != tenantId
            || resource.Status is not FileResourceStatus.Available
            || !ImageMimeTypes.Contains(resource.MimeType)
            || resource.PublicStorageKey is not { } key
            || !publicStorage.IsConfigured)
        {
            return (null, null);
        }

        return (resource, key);
    }
}
