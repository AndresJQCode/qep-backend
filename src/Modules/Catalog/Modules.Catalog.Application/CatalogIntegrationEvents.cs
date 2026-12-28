namespace Modules.Catalog.Application;

/// <summary>
/// Nombres de los eventos de integración que Catalog escribe en el outbox para otros módulos.
/// </summary>
public static class CatalogIntegrationEvents
{
    /// <summary>
    /// Fotos de producto que dejaron de usarse (las quitó un PUT o las arrastró un borrado).
    /// Payload: <c>{ "tenantId": "&lt;guid&gt;", "fileIds": ["&lt;guid&gt;", …] }</c>. Lo consume Storage.
    /// </summary>
    public const string ProductImagesReleased = "catalog.product.images-released.v1";

    /// <summary>
    /// Cambió algo que fija el precio o el impuesto de una línea (spec 903). Payload:
    /// <c>{ "tenantId": "&lt;guid&gt;", "variantIds": ["&lt;guid&gt;", …] | null }</c>; <c>null</c> es cualquier línea del
    /// tenant. No lleva precios: el consumidor relee el catálogo. Lo consume Quotations.
    /// </summary>
    public const string PricingChanged = "catalog.pricing.changed.v1";
}
