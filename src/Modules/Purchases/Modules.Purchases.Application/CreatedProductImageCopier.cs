using Microsoft.Extensions.Logging;

namespace Modules.Purchases.Application;

/// <summary>
/// Copia la foto de los productos que Compras acaba de crear a partir de un producto del mayorista (spec 2026-11-21). Corre
/// <b>después</b> del commit, nunca dentro de la transacción: la foto es un archivo de Storage y no se deshace con ella. Nunca lanza
/// (lo ya confirmado no se deshace por una foto) y una falla no impide las demás; cada una se registra. La usan el aplicador de la
/// aprobación del mayorista y el handler de vincular una línea (tarjeta 613).
/// </summary>
public sealed partial class CreatedProductImageCopier(IPurchasesProductImages productImages, ILogger<CreatedProductImageCopier> logger)
{
    public async Task CopyAsync(IReadOnlyCollection<PendingProductImage> images, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(images);
        foreach (var image in images)
        {
            try
            {
                await productImages.CopyAsync(image, now, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogImageCopyFailed(logger, exception, image.BuyerTenantId, image.ProductId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not copy the wholesaler image of tenant {TenantId} to catalog product {ProductId}; the product stays without an image.")]
    private static partial void LogImageCopyFailed(ILogger logger, Exception exception, Guid tenantId, Guid productId);
}
