using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Pos.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: las ventas de caja de la empresa, sus cajas y el consecutivo. Las ventas van antes que las cajas
/// (<c>sales.cash_session_id</c> es RESTRICT). Las cajas referencian <c>companies.companies</c>, por eso el purgador de Companies
/// corre en una etapa posterior (<see cref="TenantDataPurgeStage.AfterReferrers"/>). El restaurante (spec 905) suma las
/// cuentas, sus platos y comandas (907), el salón, con las hijas antes que la fila raíz, y los borradores con IA (980).
/// </summary>
internal sealed class PosTenantDataPurger(PosDbContext dbContext) : ITenantDataPurger
{
    public string Source => "pos";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("pos", "cash_sessions"),
        new("pos", "sale_number_counters"),
        new("pos", "sales"),
        new("pos", "check_items"),
        new("pos", "kitchen_rounds"),
        new("pos", "table_checks"),
        new("pos", "floor_elements"),
        new("pos", "dining_tables"),
        new("pos", "dining_zones"),
        new("pos", "restaurant_floors"),
        new("pos", "restaurant_settings"),
        new("pos", "round_draft_requests"),
    ];

    /// <summary>Los pagos de las ventas de caja. La vista previa los suma a los comprobantes de pago de los pedidos.</summary>
    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var payments = await dbContext.Database
            .SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pos.sale_payments p
                JOIN pos.sales s ON s.id = p.sale_id WHERE s.tenant_id = {tenantId}
                """)
            .SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { Payments = payments };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;

        // Cascada a las líneas y los pagos.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.sales WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.cash_sessions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.sale_number_counters WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.check_items WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.kitchen_rounds WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.table_checks WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.floor_elements WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.dining_tables WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.dining_zones WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.restaurant_floors WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.restaurant_settings WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pos.round_draft_requests WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
