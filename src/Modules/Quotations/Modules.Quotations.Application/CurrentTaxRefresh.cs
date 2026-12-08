using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Al editar un documento editable, toda línea y el envío toman el impuesto vigente, no sólo lo que la edición tocó (spec
/// 2026-12-08, owner): así no queda un documento con dos porcentajes de IVA. Lo comparten el guardado y la vista previa,
/// como <see cref="TaxUnitRefresh"/>, y tampoco escribe historial ni auditoría: es parte del recálculo.
///
/// Del catálogo sólo se usa la tasa, que es del producto y no depende de la lista de precios; por eso se lee con el canal
/// por defecto. La tasa del envío se lee sólo si el documento la lleva.
/// </summary>
internal static class CurrentTaxRefresh
{
    /// <summary>Devuelve si cambió la tasa de alguna línea o la del envío.</summary>
    public static async Task<bool> RefreshAsync(
        Quotation quotation,
        IQuotationProductPricingLookup pricingLookup,
        ShippingResolver shippingResolver,
        Guid tenantId,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        var productTax = await ProductTaxAsync(
            pricingLookup, tenantId, quotation.Items.Select(item => item.VariantId), cancellationToken);
        var freightTax = quotation.FreightCarriesVat
            ? await shippingResolver.CurrentFreightTaxPercentageAsync(tenantId, cancellationToken)
            : null;
        return quotation.RefreshTaxPercentages(productTax, freightTax, occurredAt);
    }

    /// <inheritdoc cref="RefreshAsync(Quotation, IQuotationProductPricingLookup, ShippingResolver, Guid, DateTimeOffset, CancellationToken)"/>
    public static async Task<bool> RefreshAsync(
        Order order,
        IQuotationProductPricingLookup pricingLookup,
        ShippingResolver shippingResolver,
        Guid tenantId,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        // La línea de un proyecto está bloqueada y su pedido no lleva envío: mismo corte que OrderPricingRecalculation.
        if (order.Kind == QuotationKind.Project)
        {
            return false;
        }

        var productTax = await ProductTaxAsync(
            pricingLookup, tenantId, order.Items.Select(item => item.VariantId), cancellationToken);
        var freightTax = order.FreightCarriesVat
            ? await shippingResolver.CurrentFreightTaxPercentageAsync(tenantId, cancellationToken)
            : null;
        return order.RefreshTaxPercentages(productTax, freightTax, occurredAt);
    }

    // Una sola lectura para todas las líneas. Una variante que no vuelve (o de otro tenant) no entra: su línea conserva
    // la tasa que tenía. Un producto sin tasa asignada va al 0 %, como al agregar la línea.
    private static async Task<IReadOnlyDictionary<Guid, int>> ProductTaxAsync(
        IQuotationProductPricingLookup pricingLookup,
        Guid tenantId,
        IEnumerable<Guid> variantIds,
        CancellationToken cancellationToken)
    {
        var products = await QuotationProductPricingResolver.FindVariantsAsync(
            pricingLookup, tenantId, variantIds, cancellationToken);
        return products
            .Where(entry => entry.Value.TenantId == tenantId)
            .ToDictionary(entry => entry.Key, entry => entry.Value.TaxPercentage ?? 0);
    }
}
