using Microsoft.EntityFrameworkCore;
using Modules.Shopify.Application;

namespace Modules.Shopify.Infrastructure.Persistence;

/// <summary>
/// Tarjeta gXTzsqKn, caso 4 (<see cref="IShopifyReconcileFailures"/>): el contador de fallas seguidas por pedido, con SQL directo que se
/// confirma en el acto y no pasa por el tracker (como <see cref="ShopifyReconcileLeases"/>): la unidad de trabajo del pedido se
/// descarta justo cuando el pedido falla. Todo filtra por <c>tenant_id</c>.
/// </summary>
internal sealed class ShopifyReconcileFailures(ShopifyDbContext dbContext) : IShopifyReconcileFailures
{
    // La cuenta sube sólo si el updated_at es el mismo de la falla anterior; si Shopify actualizó el pedido, vuelve a 1. RETURNING: sin
    // componer, EF mandaría la consulta como subconsulta y un INSERT no lo es.
    public async Task<int> RecordAsync(
        Guid tenantId, Guid connectionId, long shopifyOrderId, DateTimeOffset updatedAt, string errorType, CancellationToken cancellationToken)
    {
        var updatedAtUtc = updatedAt.ToUniversalTime();
        var type = errorType.Length > ShopifyReconcileOrderFailure.ErrorTypeMaxLength
            ? errorType[..ShopifyReconcileOrderFailure.ErrorTypeMaxLength]
            : errorType;
        var rows = await dbContext.Database.SqlQuery<int>(
            $"""
            INSERT INTO shopify.reconcile_order_failures AS f
                (tenant_id, connection_id, shopify_order_id, shopify_updated_at, failures, last_error_type, first_failed_at, last_failed_at)
            VALUES ({tenantId}, {connectionId}, {shopifyOrderId}, {updatedAtUtc}, 1, {type}, now(), now())
            ON CONFLICT (tenant_id, connection_id, shopify_order_id) DO UPDATE SET
                failures = CASE WHEN f.shopify_updated_at = EXCLUDED.shopify_updated_at THEN f.failures + 1 ELSE 1 END,
                first_failed_at = CASE WHEN f.shopify_updated_at = EXCLUDED.shopify_updated_at THEN f.first_failed_at ELSE now() END,
                shopify_updated_at = EXCLUDED.shopify_updated_at,
                last_error_type = EXCLUDED.last_error_type,
                last_failed_at = now()
            RETURNING f.failures AS "Value"
            """).ToListAsync(cancellationToken);
        return rows.Single();
    }

    public Task ClearAsync(Guid tenantId, Guid connectionId, long shopifyOrderId, CancellationToken cancellationToken) =>
        dbContext.ReconcileOrderFailures
            .Where(row => row.TenantId == tenantId && row.ConnectionId == connectionId && row.ShopifyOrderId == shopifyOrderId)
            .ExecuteDeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<ShopifyParkedOrder>> ListParkedAsync(
        Guid tenantId, Guid connectionId, int threshold, CancellationToken cancellationToken) =>
        await dbContext.ReconcileOrderFailures
            .AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.ConnectionId == connectionId && row.Failures >= threshold)
            .Select(row => new ShopifyParkedOrder(row.ShopifyOrderId, row.ShopifyUpdatedAt, row.LastErrorType))
            .ToListAsync(cancellationToken);
}
