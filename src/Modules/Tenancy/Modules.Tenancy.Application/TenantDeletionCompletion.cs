using BuildingBlocks.Application;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08 §2.3.3: lo que Tenancy borra de la empresa, en una sola transacción (<see cref="ITenancyUnitOfWork"/>). Las
/// cuentas no se tocan aquí: cada membresía se va con su <c>MembershipRemovedDomainEvent</c> por el outbox, y
/// <c>OrphanUserCleanupWorker</c> y <c>SessionRevocationWorker</c> deciden como cuando se quita a un miembro.
/// </summary>
public sealed class TenantDeletionCompletion(
    ITenantRepository tenantRepository,
    IMembershipRepository membershipRepository,
    ITenantDeletionRepository deletions,
    IOutboxWriter outboxWriter,
    IAuditRecorder auditRecorder,
    ITenancyUnitOfWork unitOfWork,
    IClock clock,
    ITenantAccessVersion tenantAccessVersion)
{
    public async Task CompleteAsync(
        TenantDeletion deletion,
        IReadOnlyDictionary<string, int> purgedRows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deletion);
        ArgumentNullException.ThrowIfNull(purgedRows);
        var now = clock.UtcNow;
        var tenant = await tenantRepository.GetAsync(deletion.TenantId, cancellationToken);
        if (tenant is null)
        {
            deletion.Complete(now, purgedRows);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        foreach (var membership in await membershipRepository.ListByTenantAsync(tenant.Id, cancellationToken))
        {
            membership.ReleaseWithTenant(now);
            foreach (var domainEvent in membership.PullDomainEvents())
            {
                outboxWriter.Add(domainEvent, deletion.Id.ToString("N"));
            }

            membershipRepository.Remove(membership);
        }

        await deletions.RemoveSettingsChangeLogAsync(tenant.Id, cancellationToken);
        // Módulos, proveedores, historial y redondeos caen con la fila por FK en cascada.
        tenantRepository.Remove(tenant);
        deletion.Complete(now, purgedRows);
        auditRecorder.Record(
            tenant.Id.Value,
            deletion.RequestedBy,
            "tenancy.tenant.deleted",
            "tenant",
            tenant.Id.Value.ToString(),
            "success",
            [$"slug:{deletion.Slug}", .. purgedRows.Select(rows => $"rows:{rows.Key}={rows.Value}")],
            now);

        await tenantAccessVersion.BumpAsync(tenant.Id.Value, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await tenantAccessVersion.BumpAsync(tenant.Id.Value, cancellationToken);
    }
}
