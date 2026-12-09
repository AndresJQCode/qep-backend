using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Pipeline.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: el embudo de la empresa, con sus negocios, su historial y sus decisiones de triage. Los negocios van
/// antes que el embudo (<c>deals.stage_id</c> es RESTRICT hacia <c>stages</c>, que cuelgan del embudo por cascada).
/// </summary>
internal sealed class PipelineTenantDataPurger(PipelineDbContext dbContext) : ITenantDataPurger
{
    public string Source => "pipeline";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("pipeline", "deal_orders"),
        new("pipeline", "deal_quotations"),
        new("pipeline", "deal_stage_history"),
        new("pipeline", "deals"),
        new("pipeline", "pipelines"),
        new("pipeline", "reasons"),
        new("pipeline", "triage_decisions"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;

        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pipeline.deal_orders WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pipeline.deal_quotations WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pipeline.deal_stage_history WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pipeline.triage_decisions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pipeline.deals WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a las etapas.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pipeline.pipelines WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM pipeline.reasons WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
