using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Authorization.Infrastructure.Persistence;

/// <summary>Spec 2026-12-08: los roles de la empresa y las marcas de siembra. <c>authorization</c> es palabra reservada y va
/// entre comillas.</summary>
internal sealed class AuthorizationTenantDataPurger(AuthorizationDbContext dbContext) : ITenantDataPurger
{
    public string Source => "authorization";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("authorization", "roles"),
        new("authorization", "role_seeds"),
        new("authorization", "role_template_seeds"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""DELETE FROM "authorization".roles WHERE tenant_id = {tenantId}""", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"""DELETE FROM "authorization".role_seeds WHERE tenant_id = {tenantId}""", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"""DELETE FROM "authorization".role_template_seeds WHERE tenant_id = {tenantId}""", cancellationToken);
}
