using BuildingBlocks.Application.Imaging;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Modules.Storage.Infrastructure.Imaging;

// La variante thumbnail de toda imagen, con el perfil «miniatura» del motor compartido (spec 2026-12-03, R0 y R2): 320 px, WebP con
// pérdida y calidad 80, también desde un PNG. Una imagen corrupta o de más de 40 MP falla con los códigos de siempre.
internal sealed class ThumbnailVariantGenerator(IImageOptimizer optimizer) : IImageVariantGenerator
{
    public bool Supports(string mimeType) =>
        mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<GeneratedFileVariant>> GenerateAsync(
        byte[] content,
        CancellationToken cancellationToken)
    {
        var image = StorageImageErrors.ThrowIfFailed(
            await optimizer.OptimizeAsync(content, ImageProfiles.Thumbnail, cancellationToken));
        return
        [
            new GeneratedFileVariant(
                FilePublicUrls.ThumbnailVariant,
                image.Content,
                image.MimeType,
                image.Extension.TrimStart('.'),
                image.Width,
                image.Height),
        ];
    }
}
