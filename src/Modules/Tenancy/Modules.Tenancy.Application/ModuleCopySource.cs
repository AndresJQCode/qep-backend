using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Spec 2026-12-07: la lectura del tenant origen, la misma para la vista previa y para la copia.</summary>
internal static class ModuleCopySource
{
    public static async Task<OperatorTenantSnapshot> LoadAsync(
        IOperatorTenantReader reader, TenantId sourceTenantId, CancellationToken cancellationToken) =>
        await reader.FindAsync(sourceTenantId, cancellationToken)
            ?? throw new TenantDomainException(TenantModuleCopy.SourceNotFoundCode, "The source tenant was not found.");

    public static IEnumerable<TenantModuleKey> ActiveKeys(OperatorTenantSnapshot snapshot) =>
        snapshot.Modules.Where(module => module.Status == TenantModuleStatus.Active).Select(module => module.Key);
}
