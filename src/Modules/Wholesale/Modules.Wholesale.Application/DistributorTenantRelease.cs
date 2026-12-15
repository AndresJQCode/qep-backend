using BuildingBlocks.Application;

namespace Modules.Wholesale.Application;

/// <summary>
/// Spec 2026-12-09 §2.5: el tenant del distribuidor se eliminó, y la relación que tenía con el mayorista se conserva sin vínculo: sigue
/// <c>Active</c> o <c>Blocked</c>, con su cliente en el tenant del mayorista, y la pantalla la pinta sin tenant
/// (<c>DistributorComposer.TenantOf</c> da <c>null</c>). Escritura del sistema sobre el agregado, como
/// <c>SupplierLinking.UnlinkAsync</c>: sube la <c>version</c> y audita en el tenant del mayorista con actor
/// <see cref="Guid.Empty"/>. Rota además el id que la invitación reservó (D5 del spec).
/// </summary>
public sealed class DistributorTenantRelease(
    IDistributorRepository repository,
    IWholesaleUnitOfWork unitOfWork,
    IWholesaleAuditPublisher auditPublisher,
    IClock clock)
{
    /// <summary>Suelta la relación de cada mayorista con <paramref name="tenantId"/> y devuelve cuántas tocó.</summary>
    public async Task<int> ReleaseAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var distributors = await repository.ListByLinkedTenantAsync(tenantId, cancellationToken);
        var now = clock.UtcNow;
        var released = 0;
        foreach (var distributor in distributors)
        {
            if (!distributor.ReleaseDistributorTenant(tenantId, now))
            {
                continue;
            }

            auditPublisher.Publish(
                distributor.TenantId,
                Guid.Empty,
                WholesaleAuditActions.DistributorTenantReleased,
                WholesaleAuditActions.Resources.Distributor,
                distributor.Id.ToString(),
                "success",
                [],
                now);
            released++;
        }

        if (released > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return released;
    }
}
