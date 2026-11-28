using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Purchases → Wms (puerto <see cref="IWmsPurchaseOrderReader"/>), sólo lectura. Vive acá y no en ninguno de los dos módulos: el WMS
/// nunca referencia Compras (<c>WmsLayerTests</c>) y el composition root es el único lugar donde ese acoplamiento es legítimo. Lee por
/// <see cref="IPurchaseOrderRepository"/> y <see cref="IPurchasesSupplierLookup"/>, así que no conoce columnas de Compras. Una línea sin
/// cantidad confirmada ni pedida, o confirmada en 0 (rechazada), no se devuelve (spec T3a §12 I2).
/// </summary>
internal sealed class WmsPurchaseOrderReader(IPurchaseOrderRepository orders, IPurchasesSupplierLookup suppliers) : IWmsPurchaseOrderReader
{
    // Mismo tope que ListPurchaseOrdersHandler.SupplierSearchLimit (interno de Compras): el número o un proveedor que coincide.
    private const int SupplierSearchLimit = 200;

    public async Task<(IReadOnlyList<WmsReceivableOrder> Items, int Total)> ListReceivableAsync(
        Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        IReadOnlyCollection<Guid>? supplierIds = term is null
            ? null
            : await suppliers.SearchIdsAsync(tenantId, term, SupplierSearchLimit, cancellationToken);

        var (items, total) = await orders.SearchReceivableAsync(tenantId, term, supplierIds, page, pageSize, cancellationToken);
        var names = await SupplierNamesAsync(tenantId, items, cancellationToken);
        return (items.Select(order => new WmsReceivableOrder(
            order.Id.Value,
            order.Number,
            names.GetValueOrDefault(order.SupplierId, PurchaseOrderComposer.UnknownName),
            ConfirmedAtOf(order),
            ReceivableLines(order).Count)).ToList(), total);
    }

    public async Task<WmsPurchaseOrder?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var order = await orders.GetAsync(tenantId, new PurchaseOrderId(id), cancellationToken);
        if (order is null)
        {
            return null;
        }

        var names = await SupplierNamesAsync(tenantId, [order], cancellationToken);
        return new WmsPurchaseOrder(
            order.Id.Value,
            order.Number,
            Enum.Parse<WmsPurchaseOrderStatus>(order.Status.ToString()),
            names.GetValueOrDefault(order.SupplierId, PurchaseOrderComposer.UnknownName),
            ReceivableLines(order));
    }

    private async Task<Dictionary<Guid, string>> SupplierNamesAsync(
        Guid tenantId, IReadOnlyList<PurchaseOrder> found, CancellationToken cancellationToken)
    {
        var supplierIds = found.Select(order => order.SupplierId).Distinct().ToArray();
        var suppliersById = await suppliers.FindManyAsync(tenantId, supplierIds, cancellationToken);
        return suppliersById.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
    }

    private static DateTimeOffset ConfirmedAtOf(PurchaseOrder order) =>
        order.History.Where(entry => entry.Status == PurchaseOrderStatus.Confirmed).Select(entry => entry.OccurredAt).DefaultIfEmpty(order.UpdatedAt).Max();

    private static List<WmsPurchaseOrderLine> ReceivableLines(PurchaseOrder order) =>
        order.Lines
            .Select(line => new WmsPurchaseOrderLine(line.Id, line.VariantId, line.Code, line.Name, line.ConfirmedQuantity ?? line.Quantity ?? 0m))
            .Where(line => line.Quantity > 0)
            .ToList();
}
