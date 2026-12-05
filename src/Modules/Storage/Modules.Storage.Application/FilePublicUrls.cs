using Modules.Storage.Domain;

namespace Modules.Storage.Application;

/// <summary>
/// La URL pública de una variante de un archivo publicado (spec 2026-12-03 miniaturas-producto, D-3).
/// El esquema de claves públicas es de Storage (<c>StorageKey</c> es interno), así que quien necesita la
/// URL de la miniatura —Catalog y Quotations, a través del composition root— la pide acá y no la arma.
/// </summary>
public static class FilePublicUrls
{
    /// <summary>
    /// Nombre de la variante que el generador crea para toda imagen (hasta 320 px por lado, WebP).
    /// Lo usan el generador y quien lee la miniatura: una sola constante, no dos literales.
    /// </summary>
    public const string ThumbnailVariant = "thumbnail";

    /// <summary>
    /// Variantes PNG del icono de la tienda (spec 2026-12-05): 192 y 512 px para el manifest, 180 px para el <c>apple-touch-icon</c>.
    /// Las crea el generador sólo para <c>StoreIcon</c> y las lee el adaptador de Store: una sola constante por variante.
    /// </summary>
    public const string StoreIcon192Variant = "icon-192";

    /// <inheritdoc cref="StoreIcon192Variant"/>
    public const string StoreIcon512Variant = "icon-512";

    /// <inheritdoc cref="StoreIcon192Variant"/>
    public const string StoreIcon180Variant = "icon-180";

    /// <summary>
    /// La URL pública de la variante <paramref name="variantName"/>, o <c>null</c> si el archivo no está
    /// publicado, si el almacenamiento público no está configurado o si el archivo no tiene esa
    /// variante. No inventa una URL: una publicación anterior a las miniaturas no la tiene.
    /// </summary>
    public static string? VariantUrlOf(
        FileResource resource,
        string variantName,
        IPublicObjectStorage? publicStorage)
    {
        if (resource.PublicStorageKey is not { } key || publicStorage?.IsConfigured != true)
        {
            return null;
        }

        var variant = resource.Variants.FirstOrDefault(
            candidate => string.Equals(candidate.Name, variantName, StringComparison.Ordinal));
        return variant is null ? null : publicStorage.GetUrl(StorageKey.PublicVariantFor(key, variant));
    }
}
