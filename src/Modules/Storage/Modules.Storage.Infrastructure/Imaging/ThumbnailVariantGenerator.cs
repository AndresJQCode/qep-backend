using System.Collections.Frozen;
using BuildingBlocks.Application.Imaging;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Modules.Storage.Infrastructure.Imaging;

// La variante thumbnail de toda imagen, con el perfil «miniatura» del motor compartido (spec 2026-12-03, R0 y R2): 320 px, WebP con
// pérdida y calidad 80, también desde un PNG. Una imagen corrupta o de más de 40 MP falla con los códigos de siempre.
// Spec 2026-12-05: un dueño puede sumar sus propias variantes (el icono de la tienda, las tres PNG del manifest y del apple-touch-icon).
// El nombre de la clase se conserva para no mover sus pruebas.
internal sealed class ThumbnailVariantGenerator(IImageOptimizer optimizer) : IImageVariantGenerator
{
    // La entrada del icono ya es cuadrada y de al menos 512 px (lo exige su perfil al procesar), así que ResizeMode.Max da exactamente
    // 192×192, 512×512 y 180×180; nunca agranda.
    private static readonly FrozenDictionary<FileOwnerType, (string Name, ImageProfile Profile)[]> OwnerVariants =
        new Dictionary<FileOwnerType, (string Name, ImageProfile Profile)[]>
        {
            [FileOwnerType.StoreIcon] =
            [
                (FilePublicUrls.StoreIcon192Variant, ImageProfiles.StoreIcon192),
                (FilePublicUrls.StoreIcon512Variant, ImageProfiles.StoreIcon512),
                (FilePublicUrls.StoreIcon180Variant, ImageProfiles.StoreIcon180),
            ],
        }.ToFrozenDictionary();

    public bool Supports(string mimeType) =>
        mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<GeneratedFileVariant>> GenerateAsync(
        FileOwnerType ownerType,
        byte[] content,
        CancellationToken cancellationToken)
    {
        List<GeneratedFileVariant> variants =
            [await GenerateOneAsync(FilePublicUrls.ThumbnailVariant, ImageProfiles.Thumbnail, content, cancellationToken)];
        if (OwnerVariants.TryGetValue(ownerType, out var extra))
        {
            foreach (var (name, profile) in extra)
            {
                variants.Add(await GenerateOneAsync(name, profile, content, cancellationToken));
            }
        }

        return variants;
    }

    private async Task<GeneratedFileVariant> GenerateOneAsync(
        string name,
        ImageProfile profile,
        byte[] content,
        CancellationToken cancellationToken)
    {
        var image = StorageImageErrors.ThrowIfFailed(
            await optimizer.OptimizeAsync(content, profile, cancellationToken));
        return new GeneratedFileVariant(
            name,
            image.Content,
            image.MimeType,
            image.Extension.TrimStart('.'),
            image.Width,
            image.Height);
    }
}
