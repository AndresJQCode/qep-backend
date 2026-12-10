using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Platform.Infrastructure.Persistence;

/// <summary>Spec 2026-12-08: los fallos de peticiones registrados de la empresa.</summary>
internal sealed class PlatformTenantDataPurger(PlatformDbContext dbContext) : ITenantDataPurger
{
    public string Source => "platform";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } = [new("platform", "request_failures")];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM platform.request_failures WHERE tenant_id = {tenantId}", cancellationToken);
}
