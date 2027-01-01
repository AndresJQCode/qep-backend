using FluentValidation;
using FluentValidation.Results;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Una cantidad escrita a mano, ya validada de forma.</summary>
public sealed record RfidCountQuantity(Guid VariantId, decimal Quantity);

/// <summary>Un producto ya evaluado con <see cref="RfidCountRules"/>, con sus saldos bajo la estantería y si va por lote.</summary>
public sealed record RfidCountProduct(
    WmsVariantSnapshot Variant, RfidCountResult Result, IReadOnlyList<StockOnHand> Balances, bool IsLotTracked);

/// <summary>Los productos en el orden en que se muestran y los EPC distintos que no dicen ningún producto.</summary>
public sealed record RfidCountReading(IReadOnlyList<RfidCountProduct> Products, int UnknownTags);

/// <summary>Las variantes que ya se le pidieron a Catalog en esta petición. El envío lee dos veces, y la segunda, con el candado puesto,
/// sólo puede pedir otra conexión si apareció una variante nueva.</summary>
public sealed class RfidCountVariants
{
    private readonly HashSet<Guid> _asked = [];

    /// <summary>Las que Catalog conoce, de las pedidas.</summary>
    public Dictionary<Guid, WmsVariantSnapshot> Known { get; } = [];

    public async Task LoadAsync(
        IWmsCatalogReader catalog, Guid tenantId, IEnumerable<Guid> variantIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(variantIds);

        Guid[] missing = [.. variantIds.Where(_asked.Add)];
        if (missing.Length == 0)
        {
            return;
        }

        foreach (var variant in await catalog.GetVariantsAsync(tenantId, missing, cancellationToken))
        {
            Known[variant.VariantId] = variant;
        }
    }
}

/// <summary>
/// Lo que comparten el preview y el envío: junta las etiquetas RFID leídas, los saldos de la estantería y las cantidades escritas, y
/// evalúa cada producto. Hace a lo sumo cinco consultas, sin importar cuántos productos haya, y no crea perfiles: sin perfil, la
/// variante no se controla por serie y la precisión es la de su unidad de venta.
/// </summary>
public sealed class RfidCountReader(
    IRfidTagRepository tags,
    IStockReadQueries stock,
    IVariantProfileRepository profiles,
    IWmsCatalogReader catalog)
{
    public async Task<RfidCountReading> ReadAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> locationIds,
        IReadOnlyList<string> epcs,
        IReadOnlyList<RfidCountQuantity> quantities,
        IReadOnlyList<Guid> placedVariantIds,
        RfidCountVariants variants,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(epcs);
        ArgumentNullException.ThrowIfNull(quantities);
        ArgumentNullException.ThrowIfNull(placedVariantIds);
        ArgumentNullException.ThrowIfNull(variants);

        var distinct = RfidEpc.Distinct(epcs);
        var read = distinct.Count == 0 ? [] : await tags.ListAsync(tenantId, distinct, cancellationToken);
        var balances = (await stock.ListByLocationsAsync(tenantId, locationIds, cancellationToken))
            .ToLookup(balance => balance.Key.VariantId);
        Guid[] universe =
        [
            .. read.Select(tag => tag.VariantId)
                .Concat(balances.Select(group => group.Key))
                .Concat(quantities.Select(quantity => quantity.VariantId))
                .Distinct(),
        ];

        // Las variantes de «placements» sólo se validan: no agregan productos al conteo.
        await variants.LoadAsync(catalog, tenantId, universe.Concat(placedVariantIds), cancellationToken);
        var tagged = universe.Length == 0
            ? new HashSet<Guid>()
            : await tags.FindTaggedVariantsAsync(tenantId, universe, cancellationToken);
        var profile = universe.Length == 0
            ? []
            : (await profiles.ListAsync(tenantId, universe, cancellationToken)).ToDictionary(found => found.VariantId);

        EnsureInputsFit(quantities, placedVariantIds, variants.Known, profile);

        var tagsRead = read.CountBy(tag => tag.VariantId).ToDictionary();
        var manual = quantities.ToDictionary(quantity => quantity.VariantId, quantity => quantity.Quantity);
        var products = universe
            .Where(variants.Known.ContainsKey)
            .Select(id =>
            {
                StockOnHand[] rows = [.. balances[id]];
                var tracking = profile.GetValueOrDefault(id)?.Tracking;
                return new RfidCountProduct(
                    variants.Known[id],
                    RfidCountRules.Evaluate(new RfidCountFacts(
                        id,
                        tagsRead.GetValueOrDefault(id),
                        tagged.Contains(id),
                        tracking == TrackingPolicy.Serial,
                        manual.TryGetValue(id, out var quantity) ? quantity : null,
                        rows)),
                    rows,
                    tracking == TrackingPolicy.Lot);
            })
            .OrderBy(product => product.Variant.ProductName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(product => product.Variant.VariantName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(product => product.Variant.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(product => product.Variant.VariantId)
            .ToList();

        // Sin registrar, o de una variante que Catalog ya no conoce: no hay nombre ni código que mostrar.
        var unknown = distinct.Count - read.Count(tag => variants.Known.ContainsKey(tag.VariantId));
        return new RfidCountReading(products, unknown);
    }

    // Lo que sólo se sabe con Catalog y el perfil: que la variante exista y los decimales que admite su unidad.
    private static void EnsureInputsFit(
        IReadOnlyList<RfidCountQuantity> quantities,
        IReadOnlyList<Guid> placedVariantIds,
        Dictionary<Guid, WmsVariantSnapshot> known,
        Dictionary<Guid, VariantLogisticsProfile> profiles)
    {
        var failures = new List<ValidationFailure>();
        for (var index = 0; index < quantities.Count; index++)
        {
            var (variantId, quantity) = quantities[index];
            if (!known.TryGetValue(variantId, out var variant))
            {
                failures.Add(new($"quantities[{index}].variantId", "The variant does not exist in the catalog."));
                continue;
            }

            var precision = profiles.TryGetValue(variantId, out var profile)
                ? profile.BaseUomPrecision
                : VariantLogisticsProfile.DefaultPrecisionFor(variant.SalesUnit);
            if (decimal.Round(quantity, precision) != quantity)
            {
                failures.Add(new($"quantities[{index}].quantity", $"The variant allows at most {precision} decimals."));
            }
        }

        for (var index = 0; index < placedVariantIds.Count; index++)
        {
            if (!known.ContainsKey(placedVariantIds[index]))
            {
                failures.Add(new($"placements[{index}].variantId", "The variant does not exist in the catalog."));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }
}
