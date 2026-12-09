using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-08: las preferencias que cada persona guardó en la empresa. La cuenta no se toca aquí: la decide
/// <c>OrphanUserCleanupWorker</c> con el evento de su membresía.
/// </summary>
internal sealed class IdentityTenantDataPurger(IdentityDbContext dbContext) : ITenantDataPurger
{
    public string Source => "identity";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("identity", "user_preferences"),
        new("identity", "user_table_preferences"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM identity.user_preferences WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM identity.user_table_preferences WHERE tenant_id = {tenantId}", cancellationToken);
}
