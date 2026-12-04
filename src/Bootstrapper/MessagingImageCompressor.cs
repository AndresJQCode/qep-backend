using BuildingBlocks.Application.Imaging;
using Modules.Messaging.Application;

namespace Bootstrapper;

/// <summary>
/// Messaging-media-reply R12: recomprime la imagen que el asesor va a enviar con el perfil «WhatsApp» del motor compartido (spec
/// 2026-12-03, R0): JPEG, que es lo que Meta acepta, con el lado mayor a lo sumo en 1600 px y sin metadatos. El perfil sólo acepta
/// JPEG y PNG: un WebP no se comprime porque en Mensajería sale como sticker, no como foto (no por los avisos de ImageSharp, que no
/// tocan WebP). Lo que no decodifica, o pasa del tope de megapíxeles, es <c>null</c>, como antes.
/// </summary>
internal sealed class MessagingImageCompressor(IImageOptimizer optimizer) : IMessagingImageCompressor
{
    public async Task<CompressedImage?> CompressAsync(Stream source, CancellationToken cancellationToken)
    {
        // El handler pasa el staging de R2 detrás de un stream que no se recorre: se copia a un búfer propio. Son a lo sumo 25 MB, el
        // tope de una imagen. El stream es de quien llama.
        using var copy = new MemoryStream();
        await source.CopyToAsync(copy, cancellationToken);

        var result = await optimizer.OptimizeAsync(copy.ToArray(), ImageProfiles.WhatsApp, cancellationToken);
        return result.Succeeded
            ? new CompressedImage(result.Image.Content, result.Image.Width, result.Image.Height)
            : null;
    }
}
