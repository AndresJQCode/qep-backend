using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.ApiAccess.Infrastructure.Persistence;

namespace Modules.ApiAccess.Infrastructure;

/// <summary>Spec 2026-12-08: las claves de API de la empresa y su bitácora de peticiones.</summary>
internal sealed class ApiAccessTenantDataPurger(ApiAccessDbContext dbContext) : ITenantDataPurger
{
    public string Source => "api_access";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("api_access", "api_keys"),
        new("api_access", "api_key_requests"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM api_access.api_keys WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM api_access.api_key_requests WHERE tenant_id = {tenantId}", cancellationToken);
}
