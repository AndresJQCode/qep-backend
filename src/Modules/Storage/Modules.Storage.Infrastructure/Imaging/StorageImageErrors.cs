using BuildingBlocks.Application.Imaging;
using Modules.Storage.Domain;

namespace Modules.Storage.Infrastructure.Imaging;

// Lo que el motor devuelve como estado, Storage lo traduce a sus códigos de siempre: la subida queda en cuarentena con
// storage.image.invalid o storage.image.dimensions_too_large, nunca un 500.
internal static class StorageImageErrors
{
    public static OptimizedImage ThrowIfFailed(ImageOptimizationResult result) => result.Status switch
    {
        ImageOptimizationStatus.Optimized when result.Image is { } image => image,
        ImageOptimizationStatus.TooLarge => throw new StorageDomainException(
            "storage.image.dimensions_too_large",
            "The image dimensions exceed the processing limit."),
        _ => throw new StorageDomainException(
            "storage.image.invalid",
            "The uploaded image could not be decoded."),
    };
}
