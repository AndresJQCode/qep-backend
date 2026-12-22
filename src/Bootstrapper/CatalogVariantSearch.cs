using Microsoft.EntityFrameworkCore;
using Modules.Catalog.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// La búsqueda de variantes por texto, compartida por el selector del WMS (<see cref="WmsCatalogReader"/>) y los candidatos de
/// Compras (<see cref="PurchasesCatalogLookup"/>, tarjeta 611): una sola consulta, para que las dos no se desalineen. Como
/// <c>WholesaleCatalogReader.SearchSellableAsync</c>, pero paginada por variante y no por producto. Devuelve ids ordenados por
/// <c>p.name, v.position, v.id</c>; quien llama los convierte en lo que necesita. Lee <c>catalog.product_variants</c> y
/// <c>catalog.products</c> por nombre de columna (ver <c>.claude/rules/sql-entre-modulos.md</c>), acotado por tenant.
/// </summary>
internal static class CatalogVariantSearch
{
    /// <summary>
    /// Los filtros de una búsqueda ya preparados. <paramref name="OnlyVariantIds"/> limita la búsqueda a esas variantes (el plano de
    /// una bodega); sin límite viaja un arreglo vacío que no se evalúa.
    /// </summary>
    internal sealed record Criteria(
        Guid TenantId, string? Search, bool ActiveOnly, IReadOnlyCollection<Guid>? OnlyVariantIds)
    {
        internal bool Restrict => OnlyVariantIds is not null;

        internal Guid[] Allowed => OnlyVariantIds?.ToArray() ?? [];

        internal bool HasSearch => !string.IsNullOrEmpty(Search);

        internal string Exact => Search ?? string.Empty;

        // Un término con % o _ busca esos caracteres, no un comodín; ILIKE usa la barra invertida como escape.
        internal string Pattern => HasSearch
            ? "%" + Exact.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal) + "%"
            : string.Empty;
    }

    public static async Task<int> CountAsync(CatalogDbContext catalog, Criteria criteria, CancellationToken cancellationToken)
    {
        var tenantId = criteria.TenantId;
        var activeOnly = criteria.ActiveOnly;
        var hasSearch = criteria.HasSearch;
        var pattern = criteria.Pattern;
        var exact = criteria.Exact;
        var restrict = criteria.Restrict;
        var allowed = criteria.Allowed;

        return (await catalog.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM catalog.product_variants v
            JOIN catalog.products p ON p.id = v.product_id
            WHERE p.tenant_id = {tenantId} AND v.tenant_id = {tenantId}
              AND (NOT {activeOnly} OR (p.is_active AND v.is_active))
              AND (NOT {hasSearch} OR p.name ILIKE {pattern} OR v.code ILIKE {pattern} OR v.barcode = {exact})
              AND (NOT {restrict} OR v.id = ANY({allowed}))
            """).ToListAsync(cancellationToken)).Single();
    }

    public static async Task<IReadOnlyList<Guid>> PageIdsAsync(
        CatalogDbContext catalog, Criteria criteria, int page, int pageSize, CancellationToken cancellationToken)
    {
        var tenantId = criteria.TenantId;
        var activeOnly = criteria.ActiveOnly;
        var hasSearch = criteria.HasSearch;
        var pattern = criteria.Pattern;
        var exact = criteria.Exact;
        var restrict = criteria.Restrict;
        var allowed = criteria.Allowed;
        var offset = (Math.Max(page, 1) - 1) * pageSize;

        return await catalog.Database.SqlQuery<Guid>($"""
            SELECT v.id AS "Value"
            FROM catalog.product_variants v
            JOIN catalog.products p ON p.id = v.product_id
            WHERE p.tenant_id = {tenantId} AND v.tenant_id = {tenantId}
              AND (NOT {activeOnly} OR (p.is_active AND v.is_active))
              AND (NOT {hasSearch} OR p.name ILIKE {pattern} OR v.code ILIKE {pattern} OR v.barcode = {exact})
              AND (NOT {restrict} OR v.id = ANY({allowed}))
            ORDER BY p.name, v.position, v.id
            OFFSET {offset} LIMIT {pageSize}
            """).ToListAsync(cancellationToken);
    }
}
