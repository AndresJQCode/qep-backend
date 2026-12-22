using Microsoft.Extensions.Logging;

namespace Modules.Purchases.Application;

/// <summary>
/// Copia la foto de los productos que Compras acaba de crear a partir de un producto del mayorista (spec 2026-11-21). Corre
/// <b>después</b> del commit, nunca dentro de la transacción: la foto es un archivo de Storage y no se deshace con ella. Nunca lanza
/// (lo ya confirmado no se deshace por una foto) y una falla no impide las demás; cada una se registra. La usan el aplicador de la
/// aprobación del mayorista y el handler de vincular una línea (tarjeta 613).
/// <para>Sólo copia la foto que el comprador puede ver en ese momento (tarjeta 628): la misma lectura que filtra el detalle de la
/// orden (<see cref="IWholesaleCatalog.FindVisibleImagesAsync"/>). Si el mayorista bloqueó la relación u ocultó el producto, o la
/// lectura falla, el producto queda sin imagen y ni el vínculo ni la confirmación se frenan.</para>
/// </summary>
public sealed partial class CreatedProductImageCopier(
    IPurchasesProductImages productImages,
    IWholesaleCatalog wholesaleCatalog,
    ILogger<CreatedProductImageCopier> logger)
{
    public async Task CopyAsync(IReadOnlyCollection<PendingProductImage> images, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(images);
        foreach (var image in images)
        {
            try
            {
                var visible = await wholesaleCatalog.FindVisibleImagesAsync(
                    image.BuyerTenantId, image.SupplierTenantId, [image.SupplierVariantId], cancellationToken);
                if (!visible.ContainsKey(image.SupplierVariantId))
                {
                    LogImageNotVisible(logger, image.BuyerTenantId, image.ProductId);
                    continue;
                }

                await productImages.CopyAsync(image, now, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogImageCopyFailed(logger, exception, image.BuyerTenantId, image.ProductId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not copy the wholesaler image of tenant {TenantId} to catalog product {ProductId}; the product stays without an image.")]
    private static partial void LogImageCopyFailed(ILogger logger, Exception exception, Guid tenantId, Guid productId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The wholesaler image of tenant {TenantId} for catalog product {ProductId} is no longer visible to the buyer; it was not copied.")]
    private static partial void LogImageNotVisible(ILogger logger, Guid tenantId, Guid productId);
}
