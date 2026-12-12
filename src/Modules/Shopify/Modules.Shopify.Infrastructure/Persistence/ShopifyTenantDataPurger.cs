using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Shopify.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 (mensajería) §2.3 y D3: todo lo que Shopify guarda de la empresa. Las imágenes importadas son archivos de Storage
/// (<c>product_links.image_file_id</c>) y las borra su purgador. <c>webhook_deliveries</c> no tiene <c>tenant_id</c>, pero su
/// <c>payload</c> guarda pedidos con datos del comprador y no tiene retención: se borran las de los dominios de las tiendas de la
/// empresa que ninguna tienda de otra empresa tenga conectados, antes de las tiendas, que son las que dicen qué dominio es suyo.
/// </summary>
internal sealed class ShopifyTenantDataPurger(ShopifyDbContext dbContext) : ITenantDataPurger
{
    public string Source => "shopify";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("shopify", "city_correction_jobs"),
        new("shopify", "city_corrections"),
        new("shopify", "custom_line_mappings"),
        new("shopify", "order_edits"),
        new("shopify", "order_pushes"),
        new("shopify", "orders"),
        new("shopify", "product_imports"),
        new("shopify", "product_links"),
        new("shopify", "reconcile_order_failures"),
        new("shopify", "stores"),
    ];

    /// <summary>Los pedidos de Shopify ya los cuenta Quotations (el pedido de QEP que nació de cada uno).</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM shopify.webhook_deliveries delivery
            WHERE EXISTS (SELECT 1 FROM shopify.stores own WHERE own.tenant_id = {tenantId} AND own.shop_domain = delivery.shop_domain)
              AND NOT EXISTS (
                  SELECT 1 FROM shopify.stores other WHERE other.tenant_id <> {tenantId} AND other.shop_domain = delivery.shop_domain)
            """,
            cancellationToken);

        // Cascada a order_edits y order_pushes.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.orders WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a product_import_issues, que no tiene tenant_id.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.product_imports WHERE tenant_id = {tenantId}", cancellationToken);

        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.city_correction_jobs WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.city_corrections WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.custom_line_mappings WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.product_links WHERE tenant_id = {tenantId}", cancellationToken);

        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.reconcile_order_failures WHERE tenant_id = {tenantId}", cancellationToken);

        // Último: dice qué dominios de webhook_deliveries son de la empresa.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM shopify.stores WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
