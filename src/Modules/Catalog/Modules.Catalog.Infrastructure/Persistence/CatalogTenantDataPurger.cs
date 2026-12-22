using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Catalog.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: todo el catálogo de la empresa, incluidas las listas de precios y las escalas («Pricing» no es un módulo:
/// viven en <c>catalog.*</c>). El orden sale de las FK del snapshot: las que son <c>RESTRICT</c> se comprueban fila por fila, así
/// que quien las tiene se borra antes que su padre.
/// </summary>
internal sealed class CatalogTenantDataPurger(CatalogDbContext dbContext) : ITenantDataPurger
{
    public string Source => "catalog";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("catalog", "base_price_list_seeds"),
        new("catalog", "channel_price_lists"),
        new("catalog", "option_definitions"),
        new("catalog", "option_library_provisions"),
        new("catalog", "price_list_overrides"),
        new("catalog", "price_lists"),
        new("catalog", "product_categories"),
        new("catalog", "product_price_changes"),
        new("catalog", "product_price_scales"),
        new("catalog", "product_variants"),
        new("catalog", "products"),
        new("catalog", "tax_rates"),
    ];

    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var products = await dbContext.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM catalog.products WHERE tenant_id = {tenantId}")
            .SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { Products = products };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;

        // RESTRICT hacia price_lists.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.channel_price_lists WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a variantes, galería, escalas, cambios de precio y overrides.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.products WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.price_lists WHERE tenant_id = {tenantId}", cancellationToken);

        // La FK propia de las categorías es RESTRICT: sin padre ninguna depende de otra, y el borrado va en una sentencia.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE catalog.product_categories SET parent_id = NULL WHERE tenant_id = {tenantId} AND parent_id IS NOT NULL",
            cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.product_categories WHERE tenant_id = {tenantId}", cancellationToken);

        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.tax_rates WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a option_values.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.option_definitions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.option_library_provisions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM catalog.base_price_list_seeds WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
