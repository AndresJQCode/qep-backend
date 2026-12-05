using BuildingBlocks.Application.Imaging;
using Modules.Storage.Domain;

namespace Modules.Storage.Infrastructure.Imaging;

// Lo que el motor devuelve como estado, Storage lo traduce a sus códigos de siempre: la subida queda en cuarentena con
// storage.image.invalid, storage.image.dimensions_too_large o storage.image.icon_dimensions, nunca un 500.
internal static class StorageImageErrors
{
    public static OptimizedImage ThrowIfFailed(ImageOptimizationResult result) => result.Status switch
    {
        ImageOptimizationStatus.Optimized when result.Image is { } image => image,
        ImageOptimizationStatus.TooLarge => throw new StorageDomainException(
            "storage.image.dimensions_too_large",
            "The image dimensions exceed the processing limit."),
        // Spec 2026-12-05: el icono de la tienda es el único perfil con SquareMinSide, así que el código puede nombrarlo. Si mañana otro
        // perfil lo usa, se separa.
        ImageOptimizationStatus.DimensionsNotAllowed => throw new StorageDomainException(
            "storage.image.icon_dimensions",
            "The icon must be a square image of at least 512 × 512 px."),
        _ => throw new StorageDomainException(
            "storage.image.invalid",
            "The uploaded image could not be decoded."),
    };
}
