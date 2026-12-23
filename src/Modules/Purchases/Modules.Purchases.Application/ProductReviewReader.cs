namespace Modules.Purchases.Application;

/// <summary>
/// Un origen pendiente de un producto en revisión (tarjeta 619): el producto de un mayorista que llegó en líneas de órdenes a ese
/// producto propio. <c>Code</c>, <c>Name</c>, <c>Currency</c> y <c>UnitCost</c> son los de su compra más reciente.
/// </summary>
public sealed record ProductReviewSource(
    Guid SupplierId,
    Guid SupplierVariantId,
    bool CreatedInCatalog,
    DateTimeOffset FirstOrderedAt,
    string Code,
    string Name,
    string Currency,
    decimal? UnitCost);

/// <summary>Un producto propio por revisar y todos sus orígenes pendientes, el que lo creó primero.</summary>
public sealed record ProductReview(PurchasesVariantRef Product, IReadOnlyList<ProductReviewSource> Sources);

/// <summary>
/// El <b>único</b> lugar que decide qué producto propio hay que revisar (tarjeta 619, CA-1): lo usan la lista, <c>confirm</c> y
/// <c>split</c>, así que lo que la pantalla muestra es lo que se resuelve.
/// <list type="bullet">
/// <item><b>Origen pendiente</b> de un producto: alguna línea comprada de ese origen llegó a él (cantidad confirmada mayor que 0, orden
/// <c>Confirmed</c> o <c>Received</c>) y no tiene vínculo. Un vínculo <b>huérfano</b> (su variante propia ya no existe) cuenta como sin
/// vínculo, igual que en la tarjeta 611; uno pendiente de crear cuenta como vínculo: una persona ya decidió.</item>
/// <item><b>Emparejado por código</b>: ninguna línea de ese origen con ese producto, de una orden de cualquier estado, lo creó.</item>
/// <item><b>El producto entra</b> si existe en el catálogo y alguno de sus orígenes pendientes se emparejó por código. Así entran un
/// producto que recibió líneas de dos mayoristas (a lo sumo uno lo creó) y uno que ya existía y se emparejó con uno solo. Los
/// <c>Sources</c> traen todos los pendientes, también el que lo creó.</item>
/// </list>
/// </summary>
public sealed class ProductReviewReader(IPurchaseOrderRepository orders, IPurchasesCatalogLookup catalog)
{
    /// <summary>Todos los productos por revisar del tenant, por nombre, código e id.</summary>
    public async Task<IReadOnlyList<ProductReview>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await ReadAsync(tenantId, variantId: null, cancellationToken);

    /// <summary>La revisión de ese producto, o <c>null</c> si no está pendiente (no existe, no tiene origen emparejado por código o ya está resuelto).</summary>
    public async Task<ProductReview?> FindAsync(Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        var reviews = await ReadAsync(tenantId, variantId, cancellationToken);
        return reviews.Count > 0 ? reviews[0] : null;
    }

    private async Task<IReadOnlyList<ProductReview>> ReadAsync(Guid tenantId, Guid? variantId, CancellationToken cancellationToken)
    {
        var sources = await orders.ListUnlinkedSourcesAsync(tenantId, variantId, cancellationToken);
        if (sources.Count == 0)
        {
            return [];
        }

        // Una sola lectura del catálogo: los productos y las variantes a las que apuntan los vínculos que ya existen.
        var variantIds = sources
            .Select(source => source.VariantId)
            .Concat(sources.Where(source => source.LinkVariantId is not null).Select(source => source.LinkVariantId!.Value))
            .Distinct()
            .ToArray();
        var variants = await catalog.FindVariantsAsync(tenantId, variantIds, cancellationToken);

        return
        [
            .. sources
                .Where(source => source.LinkVariantId is not { } linked || !variants.ContainsKey(linked))
                .Where(source => variants.ContainsKey(source.VariantId))
                .GroupBy(source => source.VariantId)
                .Where(group => group.Any(source => !source.CreatedInCatalog))
                .Select(group => new ProductReview(
                    variants[group.Key],
                    [
                        .. group
                            .OrderByDescending(source => source.CreatedInCatalog)
                            .ThenBy(source => source.FirstOrderedAt)
                            .ThenBy(source => source.SupplierId)
                            .ThenBy(source => source.SupplierVariantId)
                            .Select(source => new ProductReviewSource(
                                source.SupplierId,
                                source.SupplierVariantId,
                                source.CreatedInCatalog,
                                source.FirstOrderedAt,
                                source.Code,
                                source.Name,
                                source.Currency,
                                source.UnitCost)),
                    ]))
                .OrderBy(review => review.Product.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(review => review.Product.Code, StringComparer.Ordinal)
                .ThenBy(review => review.Product.VariantId),
        ];
    }
}
