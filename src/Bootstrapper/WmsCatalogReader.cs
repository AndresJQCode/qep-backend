using Microsoft.EntityFrameworkCore;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Catalog.Infrastructure.Persistence;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Catalog → Wms, por variante (puerto <see cref="IWmsCatalogReader"/>). Vive acá y no en ninguno de los dos módulos: Wms nunca
/// referencia Catalog (<c>WmsLayerTests</c>) y el composition root es el único lugar donde ese acoplamiento es legítimo. Nombra la
/// variante con <see cref="CatalogVariantReads"/>, el mismo código de las líneas de cotización y del POS, para que el perfil
/// logístico no la llame distinto.
/// </summary>
internal sealed class WmsCatalogReader(IProductRepository products, IOptionDefinitionRepository options, CatalogDbContext catalog)
    : IWmsCatalogReader
{
    public async Task<IReadOnlyList<WmsVariantSnapshot>> GetVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct)
    {
        if (variantIds.Count == 0)
        {
            return [];
        }

        var wanted = variantIds.ToHashSet();
        var found = await products.FindVariantsByIdsAsync(tenantId, wanted.Select(id => new VariantId(id)).ToArray(), ct);
        var selected = CatalogVariantReads.Select(found, wanted);
        var valueNames = await CatalogVariantReads.LoadValueNamesAsync(options, tenantId, found, ct);

        return selected
            .Select(pair => new WmsVariantSnapshot(
                pair.Variant.Id.Value,
                pair.Product.Id.Value,
                pair.Product.Name,
                CatalogVariantReads.DisplayNameOf(pair.Product, pair.Variant, valueNames),
                pair.Variant.Code,
                pair.Variant.Barcode,
                pair.Variant.PackagingUnits,
                CatalogVariantReads.IsSellable(pair.Product, pair.Variant),
                pair.Product.Kind,
                pair.Product.SalesUnit,
                TracksInventory: pair.Product.TracksInventory))
            .ToArray();
    }

    // Como WholesaleCatalogReader.SearchSellableAsync, pero paginado por variante y no por producto: el selector del WMS elige variantes.
    // Los ids (y el total) salen de SQL acotado por tenant y los snapshots de GetVariantsAsync, que se reordenan como los ids.
    // `catalog.product_variants` y `catalog.products` se leen por nombre de columna (ver .claude/rules/sql-entre-modulos.md).
    public async Task<WmsVariantPage> SearchVariantsAsync(
        Guid tenantId, string? search, bool activeOnly, IReadOnlyCollection<Guid>? onlyVariantIds, int page, int pageSize,
        CancellationToken ct)
    {
        // La lista de productos del plano llega ya limitada a lo que hay en la bodega; la restricción va en la misma consulta para que el
        // total y la página salgan de la misma búsqueda que GET /wms/variants. Sin restricción viaja un arreglo vacío que no se evalúa.
        var restrict = onlyVariantIds is not null;
        var allowed = onlyVariantIds?.ToArray() ?? [];
        var hasSearch = !string.IsNullOrEmpty(search);
        var exact = search ?? string.Empty;
        // Un término con % o _ busca esos caracteres, no un comodín; ILIKE usa la barra invertida como escape.
        var pattern = hasSearch
            ? "%" + exact.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal) + "%"
            : string.Empty;
        var offset = (Math.Max(page, 1) - 1) * pageSize;

        var total = (await catalog.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM catalog.product_variants v
            JOIN catalog.products p ON p.id = v.product_id
            WHERE p.tenant_id = {tenantId} AND v.tenant_id = {tenantId}
              AND (NOT {activeOnly} OR (p.is_active AND v.is_active))
              AND (NOT {hasSearch} OR p.name ILIKE {pattern} OR v.code ILIKE {pattern} OR v.barcode = {exact})
              AND (NOT {restrict} OR v.id = ANY({allowed}))
            """).ToListAsync(ct)).Single();
        if (total == 0)
        {
            return new WmsVariantPage([], 0);
        }

        var ids = await catalog.Database.SqlQuery<Guid>($"""
            SELECT v.id AS "Value"
            FROM catalog.product_variants v
            JOIN catalog.products p ON p.id = v.product_id
            WHERE p.tenant_id = {tenantId} AND v.tenant_id = {tenantId}
              AND (NOT {activeOnly} OR (p.is_active AND v.is_active))
              AND (NOT {hasSearch} OR p.name ILIKE {pattern} OR v.code ILIKE {pattern} OR v.barcode = {exact})
              AND (NOT {restrict} OR v.id = ANY({allowed}))
            ORDER BY p.name, v.position, v.id
            OFFSET {offset} LIMIT {pageSize}
            """).ToListAsync(ct);

        var byId = (await GetVariantsAsync(tenantId, ids, ct)).ToDictionary(snapshot => snapshot.VariantId);
        return new WmsVariantPage([.. ids.Where(byId.ContainsKey).Select(id => byId[id])], total);
    }

    // Los ids salen de SQL y los snapshots de GetVariantsAsync: IProductRepository.FindVariantByCodeAsync es igualdad exacta y no sirve
    // para ver que «abc» y «ABC» son dos variantes distintas con el mismo código escrito. Sirve la carga inicial por Excel, que rechaza
    // la ambigüedad en vez de elegir una.
    public async Task<IReadOnlyList<WmsVariantSnapshot>> FindVariantsByCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken ct)
    {
        if (codes.Count == 0)
        {
            return [];
        }

        var upperCodes = codes.Select(code => code.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        var ids = await catalog.Database.SqlQuery<Guid>($"""
            SELECT v.id AS "Value"
            FROM catalog.product_variants v
            JOIN catalog.products p ON p.id = v.product_id
            WHERE p.tenant_id = {tenantId} AND upper(v.code) = ANY({upperCodes})
            """).ToListAsync(ct);

        return await GetVariantsAsync(tenantId, ids, ct);
    }
}
