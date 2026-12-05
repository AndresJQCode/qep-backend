using System.Collections.Frozen;
using BuildingBlocks.Application.Imaging;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Modules.Storage.Infrastructure.Imaging;

// Spec 2026-12-03, R1: cada dueño con perfil en la tabla de R0 pide el suyo al motor compartido, con el mismo tope de píxeles y los
// mismos códigos de error que la miniatura. El comprobante conserva sus 2000 px y calidad 80 (spec 2026-09-16, D7). ChatbotMedia
// también tiene perfil (WhatsApp), pero lo comprime Mensajería por IChatbotMediaProcessing, con el tope de 5 MB de Meta: no pasa por acá.
internal sealed class UploadedImageProcessor(IImageOptimizer optimizer) : IUploadedImageProcessor
{
    private static readonly string[] SupportedMimeTypes = ["image/jpeg", "image/png", "image/webp"];

    private static readonly FrozenDictionary<FileOwnerType, ImageProfile> Profiles =
        new Dictionary<FileOwnerType, ImageProfile>
        {
            [FileOwnerType.PaymentProof] = ImageProfiles.PaymentProof,
            [FileOwnerType.Product] = ImageProfiles.CatalogPhoto,
            [FileOwnerType.Store] = ImageProfiles.Banner,
            [FileOwnerType.StoreIcon] = ImageProfiles.StoreIcon,
            // Spec 2026-12-05: el banner de celular usa todavía el perfil del banner; la rebanada 2 le da el suyo.
            [FileOwnerType.StoreMobileBanner] = ImageProfiles.Banner,
            [FileOwnerType.Tenant] = ImageProfiles.Logo,
            [FileOwnerType.MessageTemplate] = ImageProfiles.MessageTemplateHeader,
        }.ToFrozenDictionary();

    public bool Supports(FileOwnerType ownerType, string mimeType) =>
        Profiles.ContainsKey(ownerType) && SupportedMimeTypes.Contains(mimeType, StringComparer.OrdinalIgnoreCase);

    public async Task<ProcessedImage> ProcessAsync(
        FileOwnerType ownerType,
        byte[] content,
        CancellationToken cancellationToken)
    {
        if (!Profiles.TryGetValue(ownerType, out var profile))
        {
            throw new InvalidOperationException($"The owner type {ownerType} has no image profile.");
        }

        var image = StorageImageErrors.ThrowIfFailed(
            await optimizer.OptimizeAsync(content, profile, cancellationToken));
        return new ProcessedImage(image.Content, image.MimeType, image.Extension, image.Width, image.Height);
    }
}
