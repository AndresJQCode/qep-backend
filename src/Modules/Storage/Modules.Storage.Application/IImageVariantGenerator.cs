using Modules.Storage.Domain;

namespace Modules.Storage.Application;

public interface IImageVariantGenerator
{
    bool Supports(string mimeType);

    /// <summary>
    /// Las variantes de una imagen: la miniatura de toda imagen y, según el dueño, las suyas (el icono de la tienda suma
    /// <c>icon-192</c>, <c>icon-512</c> e <c>icon-180</c>, spec 2026-12-05). Salen del contenido ya procesado.
    /// </summary>
    Task<IReadOnlyList<GeneratedFileVariant>> GenerateAsync(
        FileOwnerType ownerType,
        byte[] content,
        CancellationToken cancellationToken);
}

public sealed record GeneratedFileVariant(
    string Name,
    byte[] Content,
    string MimeType,
    string Extension,
    int Width,
    int Height);
