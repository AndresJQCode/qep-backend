using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Espejo de <see cref="QuotationPricingRecalculation"/> sobre el pedido (plan 2026-10-15, P4): los
/// descuentos de grupo por escala, el piso global y el mínimo de compra se resuelven con las mismas
/// reglas que en el cotizador. Si una de las dos cambia, cambia la otra; las pruebas unitarias de
/// cada una son el candado.
/// </summary>
internal static class OrderPricingRecalculation
{
    public static async Task ApplyAsync(
        IQuotationProductPricingLookup lookup,
        IQuotationSettingsStore settingsStore,
        ITenantPriceRounding priceRounding,
        Guid tenantId,
        Order order,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        await RecalculateAsync(lookup, settingsStore, priceRounding, tenantId, order, occurredAt, cancellationToken);

        // Con el resultado ya completo y para todas las salidas del recálculo (tarjeta 753): es lo que comparten el
        // guardado y su vista previa.
        order.EnsureAmountsFit();
    }

    private static async Task RecalculateAsync(
        IQuotationProductPricingLookup lookup,
        IQuotationSettingsStore settingsStore,
        ITenantPriceRounding priceRounding,
        Guid tenantId,
        Order order,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        // Antes que la regla de redondeo (spec 2026-11-26 §5, P4): un pedido de proyecto no cambia de precio, tampoco si el
        // tenant cambió la regla después de convertirlo.
        if (order.Kind == QuotationKind.Project)
        {
            return;
        }

        // Primer paso de un pedido estándar, antes de cualquier otra salida temprana (spec 2026-10-27 §4). Un pedido de
        // una integración (Shopify y las que vengan) se precia siempre con el valor por defecto de su moneda, aun editado:
        // decisión del owner. El manual, el que nació de una cotización y el de la tienda pública (decisión del owner,
        // 2026-11-03) toman la regla vigente del tenant.
        // El pedido mayorista también (D-6): es la regla con que Wholesale redondea el precio de lista, así que el pedido y la
        // orden de compra no divergen.
        var rounding = order.Source is OrderSource.Quotation or OrderSource.Manual or OrderSource.Store or OrderSource.Wholesale
            ? await priceRounding.GetAsync(tenantId, order.Currency, cancellationToken)
            : PriceRoundingDefaults.For(order.Currency);
        order.UsePriceRounding(rounding, occurredAt);

        if (order.Items.Count == 0)
        {
            return;
        }

        // D-5: el pedido mayorista no tiene escalas, piso ni mínimo de compra; el precio de lista ya trae el descuento del
        // distribuidor. Como el detal: toda línea queda en 0 %.
        if (order.IsRetail || order.Source == OrderSource.Wholesale)
        {
            order.ApplyGroupDiscounts(
                order.Items.ToDictionary(
                    item => item.Id,
                    _ => new QuotationItemDiscount(0m, QuotationDiscountOrigin.Own)),
                occurredAt);
            return;
        }

        // El regalo no cuenta para las escalas ni para el mínimo de compra (spec 2026-11-21): ni su variante ni su cantidad.
        var paidItems = order.Items.Where(item => !item.IsGift).ToArray();
        var products = await lookup.FindManyAsync(
            tenantId,
            paidItems.Select(item => item.VariantId).Distinct().ToArray(),
            cancellationToken);
        // Por variante, igual que el cotizador (spec 2026-10-20 §4).
        // A diferencia del cotizador, una línea cuya variante el catálogo ya no devuelve queda fuera
        // de la pasada: el pedido ya está vendido y, sin escalas contra las que recalcular, conserva el
        // descuento con el que se vendió. Darle escalas vacías lo bajaría a 0 % al editar otra línea.
        var scalesByVariant = products.ToDictionary(entry => entry.Key, entry => entry.Value.Scales);
        var lines = paidItems
            .Where(item => scalesByVariant.ContainsKey(item.VariantId))
            .Select(item => new QuotationPricingLine(item.Id.Value, item.VariantId, item.Quantity))
            .ToArray();

        var discounts = Apply(order, lines, scalesByVariant, order.GlobalScaleFloor, occurredAt);
        var settings = await settingsStore.GetAsync(tenantId, cancellationToken);
        if (QuotationMinimumPurchase.IsMet(paidItems.Sum(item => item.Quantity), order.ProductsTotal, order.Currency, settings))
        {
            return;
        }

        if (order.GlobalScaleFloor is not null)
        {
            discounts = Apply(order, lines, scalesByVariant, globalFloor: null, occurredAt);
            if (QuotationMinimumPurchase.IsMet(paidItems.Sum(item => item.Quantity), order.ProductsTotal, order.Currency, settings))
            {
                return;
            }
        }

        order.ApplyGroupDiscounts(
            discounts.ToDictionary(
                discount => discount.Key,
                _ => new QuotationItemDiscount(0m, QuotationDiscountOrigin.Own)),
            occurredAt);
    }

    private static Dictionary<OrderItemId, QuotationItemDiscount> Apply(
        Order order,
        IReadOnlyCollection<QuotationPricingLine> lines,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<QuotationPriceScaleRef>> scalesByVariant,
        int? globalFloor,
        DateTimeOffset occurredAt)
    {
        var discounts = QuotationScaleGroupPricing
            .Resolve(lines, scalesByVariant, globalFloor)
            .ToDictionary(
                line => new OrderItemId(line.ItemId),
                line => new QuotationItemDiscount(line.DiscountPercentage, line.Origin));
        order.ApplyGroupDiscounts(discounts, occurredAt);
        return discounts;
    }
}
