using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08: con una eliminación abierta la consola no cambia nada de la empresa. <c>Failed</c> también bloquea: sus datos
/// ya pueden estar a medio borrar y la única salida es el reintento. Va después de autorizar y antes de cargar el agregado.
/// </summary>
public static class TenantDeletionGuard
{
    public static async Task EnsureNotDeletingAsync(
        ITenantDeletionRepository deletions, TenantId tenantId, CancellationToken cancellationToken)
    {
        if (await deletions.FindOpenAsync(tenantId, cancellationToken) is not null)
        {
            throw new TenantDomainException(TenantDeletion.InProgressCode, "The tenant is being deleted.");
        }
    }
}
