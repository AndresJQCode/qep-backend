using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Wholesale.Application;

namespace Modules.Wholesale.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.5: los distribuidores y las listas de precios del mayorista que se elimina, con sus invitaciones. La
/// relación de OTRO mayorista con esta empresa como distribuidor (<c>distributor_tenant_id</c> y <c>reserved_tenant_id</c> de la
/// invitación) no se borra: se suelta con <see cref="DistributorTenantRelease"/> y el mayorista conserva su ficha.
/// </summary>
internal sealed class WholesaleTenantDataPurger(WholesaleDbContext dbContext, DistributorTenantRelease tenantRelease)
    : ITenantDataPurger
{
    public string Source => "wholesale";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("wholesale", "distributors"),
        new("wholesale", "distributors", "distributor_tenant_id"),
        new("wholesale", "distributor_invitations", "reserved_tenant_id"),
        new("wholesale", "price_lists"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await tenantRelease.ReleaseAsync(tenantId, cancellationToken);

        // Cascada a las invitaciones.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wholesale.distributors WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wholesale.price_lists WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
