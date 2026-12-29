using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Pone un borrador al día con el catálogo (spec 903 §3.3): precio, tasa, escalas, compra mínima y redondeo vigentes, como en un
/// guardado. Relee el catálogo, así que un evento repetido o fuera de orden termina en lo de ahora. Si el borrador cambia, sube su
/// versión sin miembro y deja historial y auditoría; si no, no deja nada. No guarda: guarda el procesador.
/// <para>Necesita la transacción del llamador: antes de leer toma el candado de la fila de la cotización, y lo sostiene hasta el
/// commit, como <see cref="CustomerTaxDataApplier"/>.</para>
/// </summary>
public sealed class CatalogPricingApplier(
    IQuotationRepository repository,
    IQuotationProductPricingLookup pricingLookup,
    IQuotationSettingsStore settingsStore,
    ITenantPriceRounding priceRounding,
    ITenantDirectory tenantDirectory,
    IQuotationAuditPublisher auditPublisher,
    IClock clock)
{
    public const string AuditAction = "quotation.quotation.catalog_pricing_synced";

    /// <summary><c>true</c> si el borrador cambió y hay que guardarlo.</summary>
    public async Task<bool> ApplyAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var id = new QuotationId(quotationId);
        await repository.LockAsync(tenantId, id, cancellationToken);
        var quotation = await repository.FindAsync(tenantId, id, cancellationToken);
        if (quotation is null || !quotation.FollowsLiveData)
        {
            return false;
        }

        var now = clock.UtcNow;
        var before = Photo.Of(quotation);

        // La regla vigente antes de fijar precios: después sería redondear dos veces.
        quotation.UsePriceRounding(await priceRounding.GetAsync(tenantId, quotation.Currency, cancellationToken), now);

        // No QuotationProductPricingResolver: lanza con un producto inactivo o sin precio, y aquí la línea conserva lo que tenía.
        var products = await pricingLookup.FindManyAsync(
            tenantId, quotation.Items.Select(item => item.VariantId).Distinct().ToArray(), cancellationToken);
        var prices = new Dictionary<Guid, CatalogLinePrice>();
        foreach (var (variantId, product) in products)
        {
            if (product.TenantId == tenantId && product.IsActive
                && product.Prices.TryGetValue(quotation.Currency, out var price))
            {
                prices[variantId] = new CatalogLinePrice(price, product.TaxPercentage ?? 0);
            }
        }

        quotation.RepriceFromCatalog(prices, now);
        await QuotationPricingRecalculation.RecalculateAsync(
            pricingLookup, settingsStore, priceRounding, tenantId, quotation, now, cancellationToken);

        var after = Photo.Of(quotation);
        if (before.SameAs(after))
        {
            return false;
        }

        quotation.EnsureAmountsFit();
        quotation.RecordCatalogSync(now);

        var sync = new CatalogPricingSync(
            before.Total, after.Total,
            [
                .. quotation.Items.OrderBy(item => item.Position).Select(item =>
                {
                    var old = before.Lines[item.Id];
                    var current = after.Lines[item.Id];
                    var name = products.TryGetValue(item.VariantId, out var product)
                        ? product.Name
                        : item.ProductName ?? "Producto";
                    return new CatalogLineChange(
                        name, old.Price, current.Price, old.Tax, current.Tax, old.Discount, current.Discount);
                }),
            ]);
        var format = await HistoryFormat.ReadAsync(tenantDirectory, tenantId, cancellationToken);
        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Edited,
            memberId: null,
            CatalogPricingHistory.Describe(sync, format),
            now));
        auditPublisher.PublishBySystem(tenantId, AuditAction, quotation.Id.ToString(), "success", now);
        return true;
    }

    private readonly record struct LinePhoto(decimal Price, int ProductTax, int Tax, decimal Discount);

    private sealed record Photo(
        IReadOnlyDictionary<QuotationItemId, LinePhoto> Lines,
        (decimal Subtotal, decimal Discount, decimal Tax, decimal Total, decimal Retention, decimal Net) Totals)
    {
        public decimal Total => Totals.Total;

        public static Photo Of(Quotation quotation) => new(
            quotation.Items.ToDictionary(
                item => item.Id,
                item => new LinePhoto(item.UnitPrice, item.ProductTaxRate, item.TaxPercentage, item.DiscountPercentage)),
            (quotation.Subtotal, quotation.DiscountAmount, quotation.TaxAmount, quotation.Total, quotation.RetentionAmount,
                quotation.NetTotal));

        // Sin UpdatedAt: el recálculo lo mueve siempre.
        public bool SameAs(Photo other) =>
            Totals == other.Totals && Lines.All(line => other.Lines[line.Key] == line.Value);
    }
}
