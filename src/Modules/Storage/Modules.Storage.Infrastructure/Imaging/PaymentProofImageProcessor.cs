using BuildingBlocks.Application.Imaging;
using Modules.Storage.Application;

namespace Modules.Storage.Infrastructure.Imaging;

// Spec 2026-09-16, D7: a 2000 px de lado mayor y calidad 80 el texto de un comprobante sigue legible, y el archivo pesa una fracción
// del original. Es el perfil «comprobante» del motor compartido (spec 2026-12-03, R0), con el mismo tope de píxeles y los mismos
// códigos de error que la miniatura: una imagen corrupta falla igual al subirla, sea comprobante o no.
internal sealed class PaymentProofImageProcessor(IImageOptimizer optimizer) : IPaymentProofImageProcessor
{
    private static readonly string[] SupportedMimeTypes = ["image/jpeg", "image/png", "image/webp"];

    public bool Supports(string mimeType) =>
        SupportedMimeTypes.Contains(mimeType, StringComparer.OrdinalIgnoreCase);

    public async Task<ProcessedPaymentProofImage> ProcessAsync(
        byte[] content,
        CancellationToken cancellationToken)
    {
        var image = StorageImageErrors.ThrowIfFailed(
            await optimizer.OptimizeAsync(content, ImageProfiles.PaymentProof, cancellationToken));
        return new ProcessedPaymentProofImage(image.Content, image.MimeType, image.Extension, image.Width, image.Height);
    }
}
