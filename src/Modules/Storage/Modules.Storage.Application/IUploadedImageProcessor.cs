using Modules.Storage.Domain;

namespace Modules.Storage.Application;

/// <summary>
/// Optimiza la imagen de un dueño con perfil al completar la subida (spec 2026-12-03, R1; antes sólo el comprobante de pago, spec
/// 2026-09-16, D7 y D8). Es un puerto propio y no <see cref="IImageVariantGenerator"/> porque el resultado **reemplaza** al original
/// en staging/ en vez de sumarse como variante. Qué perfil le toca a cada dueño lo decide la implementación.
/// </summary>
public interface IUploadedImageProcessor
{
    /// <summary>Si el dueño tiene perfil y el tipo es una imagen que se procesa: JPG, PNG o WebP. Un PDF, o el archivo de un dueño
    /// sin perfil, queda tal cual.</summary>
    bool Supports(FileOwnerType ownerType, string mimeType);

    /// <summary>La imagen optimizada con el perfil del dueño. Lanza <c>StorageDomainException</c> con
    /// <c>storage.image.invalid</c> o <c>storage.image.dimensions_too_large</c> cuando no se puede
    /// procesar, y con <c>storage.image.icon_dimensions</c> cuando el icono de la tienda no es un cuadrado de al menos 512 px.</summary>
    Task<ProcessedImage> ProcessAsync(FileOwnerType ownerType, byte[] content, CancellationToken cancellationToken);
}

/// <summary>El contenido que reemplaza al original, con el tipo y la extensión que le corresponden.</summary>
public sealed record ProcessedImage(
    byte[] Content,
    string MimeType,
    string Extension,
    int Width,
    int Height);
