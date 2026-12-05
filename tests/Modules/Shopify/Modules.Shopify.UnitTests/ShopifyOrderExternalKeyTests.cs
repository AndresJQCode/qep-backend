using Modules.Shopify.Application;

namespace Modules.Shopify.UnitTests;

/// <summary>Spec 2026-12-05 §3.4: la clave externa de un pedido de Shopify es <c>"{shopId}:{shopifyOrderId}"</c>, y
/// <see cref="ShopifyOrderImporter.ShopIdOf"/> es su inversa exacta, para que el formato viva en un solo lugar (el adaptador del
/// nombre de la tienda la usa para leer la tienda de cada pedido).</summary>
public sealed class ShopifyOrderExternalKeyTests
{
    [Theory]
    [InlineData("954889", 5_550_000_000_001L)]
    [InlineData("1", 1L)]
    [InlineData("98765432101234567890", long.MaxValue)]
    public void ShopIdOfIsTheInverseOfExternalKey(string shopId, long shopifyOrderId)
    {
        var connection = new ShopifyConnectionRef(Guid.CreateVersion7(), Guid.CreateVersion7(), shopId, "mi-tienda.myshopify.com", true, null);

        var key = ShopifyOrderImporter.ExternalKey(connection, shopifyOrderId);

        Assert.Equal(shopId, ShopifyOrderImporter.ShopIdOf(key));
    }

    // Una clave que ExternalKey no pudo haber armado no tiene tienda: no lanza, responde null.
    [Theory]
    [InlineData("")]
    [InlineData("954889")]
    [InlineData(":5550000000001")]
    [InlineData("954889:")]
    [InlineData("954889:abc")]
    public void AKeyExternalKeyCannotBuildHasNoShopId(string externalKey)
    {
        Assert.Null(ShopifyOrderImporter.ShopIdOf(externalKey));
    }
}
