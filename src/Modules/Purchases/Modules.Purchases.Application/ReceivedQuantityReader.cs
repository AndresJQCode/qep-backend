namespace Modules.Purchases.Application;

/// <summary>
/// Lo recibido de cada proveedor por variante propia, y la fecha de la última compra (tarjetas 615 y 619). El único lugar que decide
/// de dónde sale la cantidad recibida: la ficha de proveedores del producto y la revisión de productos emparejados por código lo
/// usan, para no calcularla distinto. Una lectura de compras y una del ledger por llamada; nunca una por variante.
/// <list type="bullet">
/// <item><b>Con el módulo <c>wms</c> prendido y una variante que maneja inventario:</b> las entradas reales del ledger (el WMS recibe
/// con faltantes y sobrantes). Un producto que no maneja inventario nunca entra al ledger: con el ledger daría siempre 0.</item>
/// <item><b>Si no:</b> lo confirmado en las órdenes <c>Received</c>.</item>
/// </list>
/// </summary>
public sealed class ReceivedQuantityReader(IPurchaseOrderRepository orders, IPurchasesReceiptsReader receipts)
{
    /// <summary>
    /// Lo recibido por <c>(proveedor, variante)</c> para esas variantes. <c>TracksInventory</c> de cada una decide si cuenta el ledger.
    /// </summary>
    public async Task<ReceivedQuantities> ReadAsync(
        Guid tenantId, IReadOnlyCollection<(Guid VariantId, bool TracksInventory)> variants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variants);
        if (variants.Count == 0)
        {
            return new ReceivedQuantities(
                new Dictionary<(Guid SupplierId, Guid VariantId), PurchaseSummary>(), null, new Dictionary<Guid, bool>());
        }

        var variantIds = variants.Select(variant => variant.VariantId).Distinct().ToArray();
        var purchases = (await orders.SummarizePurchasesAsync(tenantId, variantIds, cancellationToken))
            .ToDictionary(summary => (summary.SupplierId, summary.VariantId));
        var ledger = await receipts.SumReceivedAsync(tenantId, variantIds, cancellationToken);
        var tracks = variants
            .GroupBy(variant => variant.VariantId)
            .ToDictionary(group => group.Key, group => group.First().TracksInventory);
        return new ReceivedQuantities(purchases, ledger, tracks);
    }
}

/// <summary>El resultado de <see cref="ReceivedQuantityReader"/>, consultado por pareja proveedor y variante.</summary>
public sealed class ReceivedQuantities
{
    private readonly IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), PurchaseSummary> _purchases;
    private readonly IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), decimal>? _ledger;
    private readonly IReadOnlyDictionary<Guid, bool> _tracksInventory;

    internal ReceivedQuantities(
        IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), PurchaseSummary> purchases,
        IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), decimal>? ledger,
        IReadOnlyDictionary<Guid, bool> tracksInventory)
    {
        _purchases = purchases;
        _ledger = ledger;
        _tracksInventory = tracksInventory;
    }

    /// <summary>Lo que entró de ese proveedor a esa variante: 0 si nunca entró nada.</summary>
    public decimal QuantityOf(Guid supplierId, Guid variantId) =>
        _ledger is not null && _tracksInventory.GetValueOrDefault(variantId)
            ? _ledger.GetValueOrDefault((supplierId, variantId))
            : _purchases.TryGetValue((supplierId, variantId), out var purchase) ? purchase.ConfirmedReceivedQuantity : 0m;

    /// <summary>La confirmación más reciente de una orden a ese proveedor con esa variante, o <c>null</c> si nunca se le compró.</summary>
    public DateTimeOffset? LastPurchasedAtOf(Guid supplierId, Guid variantId) =>
        _purchases.TryGetValue((supplierId, variantId), out var purchase) ? purchase.LastPurchasedAt : null;
}
