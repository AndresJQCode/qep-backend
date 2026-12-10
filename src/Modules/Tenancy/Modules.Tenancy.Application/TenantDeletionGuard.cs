using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08: con una eliminación abierta la consola no cambia nada de la empresa. <c>Failed</c> también bloquea: sus datos
/// ya pueden estar a medio borrar y la única salida es el reintento. Va después de autorizar y **con el candado de cambios de la
/// empresa tomado** (<see cref="ITenancyUnitOfWork.BeginTenantChangeScopeAsync"/>), el mismo que toma la solicitud de eliminación: fuera
/// del candado, una eliminación pedida entre el chequeo y el cambio dejaría filas huérfanas en otros módulos.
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

    /// <summary>Datos de una tabla que ningún módulo sabe borrar todavía (spec 2026-12-08): la solicitud y cada intento de borrado lo
    /// preguntan, porque entre una y otro pudo aparecer algo.</summary>
    public static async Task EnsureNoPendingDataAsync(
        ITenantPendingData pendingData, Guid tenantId, CancellationToken cancellationToken)
    {
        var tablesWithData = await pendingData.FindTablesWithDataAsync(tenantId, cancellationToken);
        if (tablesWithData.Count > 0)
        {
            throw new TenantDomainException(
                "tenancy.tenant.deletion_unsupported_data",
                $"The tenant has data that cannot be deleted yet: {string.Join(", ", tablesWithData)}.");
        }
    }
}
