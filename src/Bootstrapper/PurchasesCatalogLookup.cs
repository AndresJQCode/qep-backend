using BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Catalog.Infrastructure.Persistence;
using Modules.Purchases.Application;

namespace Bootstrapper;

/// <summary>
/// Catalog → Purchases, por variante: código, nombre visible (<see cref="CatalogVariantReads.DisplayNameOf(Product, ProductVariant, IReadOnlyDictionary{Guid, string})"/>)
/// y tasa de IVA actual, como <see cref="PosProductLookup"/>. No filtra por activo (D-6): comprar para un producto aún no publicado
/// es legítimo. Sin tasa, o con una que ya no existe, la línea va con 0 %. La foto se lee aparte (<see cref="FindImagesAsync"/>):
/// sólo la pide el detalle, no el alta, la edición ni la vista previa.
/// <para>Tarjeta 611: los códigos en uso se leen por SQL sobre <c>catalog.product_variants (tenant_id, code)</c>, por nombre de
/// columna (ver <c>.claude/rules/sql-entre-modulos.md</c>), con la igualdad exacta del índice único de Catalog.</para>
/// </summary>
internal sealed class PurchasesCatalogLookup(
    IProductRepository products,
    IOptionDefinitionRepository options,
    ITaxRateRepository taxRates,
    IProductImageLookup imageLookup,
    CatalogDbContext catalog)
    : IPurchasesCatalogLookup
{
    private const int PurchasesNameMaxLength = 300;

    public async Task<IReadOnlyDictionary<Guid, PurchasesVariantRef>> FindVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return new Dictionary<Guid, PurchasesVariantRef>();
        }

        var wanted = variantIds.ToHashSet();
        var found = await products.FindVariantsByIdsAsync(
            tenantId, wanted.Select(id => new VariantId(id)).ToArray(), cancellationToken);
        return await RefsOfAsync(tenantId, found, CatalogVariantReads.Select(found, wanted), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> FindImagesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return new Dictionary<Guid, PurchasesLineImage>();
        }

        var wanted = variantIds.ToHashSet();
        var found = await products.FindVariantsByIdsAsync(
            tenantId, wanted.Select(id => new VariantId(id)).ToArray(), cancellationToken);
        var selected = CatalogVariantReads.Select(found, wanted);
        var images = await CatalogVariantReads.LoadImagesAsync(
            imageLookup,
            selected.Select(pair => CatalogVariantReads.ImageFileIdOf(pair.Product, pair.Variant)),
            cancellationToken);

        return selected.ToDictionary(
            pair => pair.Variant.Id.Value,
            pair =>
            {
                var fileId = CatalogVariantReads.ImageFileIdOf(pair.Product, pair.Variant);
                return new PurchasesLineImage(
                    CatalogVariantReads.ImageUrlOf(fileId, images, tenantId),
                    CatalogVariantReads.ThumbnailUrlOf(fileId, images, tenantId));
            });
    }

    public async Task<IReadOnlySet<string>> FindExistingCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        if (codes.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var wanted = codes.Distinct(StringComparer.Ordinal).ToArray();
        var existing = await catalog.Database.SqlQuery<string>($"""
            SELECT v.code AS "Value"
            FROM catalog.product_variants v
            WHERE v.tenant_id = {tenantId} AND v.code = ANY({wanted})
            """).ToListAsync(cancellationToken);
        return existing.ToHashSet(StringComparer.Ordinal);
    }

    // La búsqueda del selector de variantes del WMS (CatalogVariantSearch), en cualquier estado (D-6) y sin total: los candidatos
    // sólo muestran las primeras. Los ids ya vienen por nombre; las referencias se reordenan como ellos.
    public async Task<IReadOnlyList<PurchasesVariantRef>> SearchVariantsAsync(
        Guid tenantId, string? search, int take, CancellationToken cancellationToken)
    {
        var ids = await CatalogVariantSearch.PageIdsAsync(
            catalog, new CatalogVariantSearch.Criteria(tenantId, search, ActiveOnly: false, OnlyVariantIds: null), 1, take, cancellationToken);
        if (ids.Count == 0)
        {
            return [];
        }

        var refs = await FindVariantsAsync(tenantId, ids, cancellationToken);
        return [.. ids.Where(refs.ContainsKey).Select(id => refs[id])];
    }

    public async Task<PurchasesVariantRef?> FindVariantByCodeAsync(
        Guid tenantId, string code, CancellationToken cancellationToken)
    {
        var product = await products.FindVariantByCodeAsync(tenantId, code, cancellationToken);
        var variant = product?.Variants.FirstOrDefault(candidate => string.Equals(candidate.Code, code, StringComparison.Ordinal));
        if (product is null || variant is null)
        {
            return null;
        }

        var refs = await RefsOfAsync(tenantId, [product], [(product, variant)], cancellationToken);
        return refs.GetValueOrDefault(variant.Id.Value);
    }

    // Tarjeta 615: las variantes del producto por posición (Product.Variants ya viene ordenado), con los valores de opción unidos
    // con « / » como nombre. Sin opciones el nombre es nulo: la pantalla sólo agrupa por variante cuando hay más de una.
    public async Task<IReadOnlyList<PurchasesProductVariant>?> FindProductVariantsAsync(
        Guid tenantId, Guid productId, CancellationToken cancellationToken)
    {
        var product = await products.FindAsync(tenantId, new ProductId(productId), cancellationToken);
        if (product is null)
        {
            return null;
        }

        var valueNames = await CatalogVariantReads.LoadValueNamesAsync(options, tenantId, [product], cancellationToken);
        return
        [
            .. product.Variants.Select(variant =>
            {
                var values = variant.OptionValueIds.Where(valueNames.ContainsKey).Select(id => valueNames[id]).ToArray();
                return new PurchasesProductVariant(
                    variant.Id.Value, values.Length == 0 ? null : string.Join(" / ", values), product.TracksInventory);
            }),
        ];
    }

    private async Task<IReadOnlyDictionary<Guid, PurchasesVariantRef>> RefsOfAsync(
        Guid tenantId,
        IReadOnlyList<Product> found,
        IReadOnlyList<(Product Product, ProductVariant Variant)> selected,
        CancellationToken cancellationToken)
    {
        var valueNames = await CatalogVariantReads.LoadValueNamesAsync(options, tenantId, found, cancellationToken);
        var percentages = await CatalogVariantReads.LoadTaxPercentagesAsync(taxRates, tenantId, found, cancellationToken);

        return selected.ToDictionary(
            pair => pair.Variant.Id.Value,
            pair => new PurchasesVariantRef(
                pair.Variant.Id.Value,
                pair.Variant.Code,
                // La columna es varchar(300) y el nombre visible llega a 389: se recorta aquí, el camino común de la vista previa, el alta y la edición.
                SnapshotText.Fit(CatalogVariantReads.DisplayNameOf(pair.Product, pair.Variant, valueNames), PurchasesNameMaxLength),
                pair.Product.TaxRateId is { } id && percentages.TryGetValue(id, out var percentage) ? percentage : 0m,
                pair.Product.TracksInventory,
                pair.Product.Id.Value));
    }
}
