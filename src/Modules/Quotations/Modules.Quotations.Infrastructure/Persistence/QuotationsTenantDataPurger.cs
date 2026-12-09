using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-08: sólo lo que el alta siembra solo (<c>QuotationsNewTenantProvisioning</c>). El resto de Quotations sigue
/// declarado como pendiente y bloquea la eliminación.
/// </summary>
internal sealed class QuotationsTenantDataPurger(QuotationsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "quotations";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("quotations", "tenant_quotation_settings"),
        new("quotations", "tenant_minimum_totals"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.tenant_minimum_totals WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.tenant_quotation_settings WHERE tenant_id = {tenantId}", cancellationToken);
}
