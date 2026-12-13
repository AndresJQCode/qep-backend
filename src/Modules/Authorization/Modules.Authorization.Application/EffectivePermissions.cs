using Modules.Tenancy.Domain;

namespace Modules.Authorization.Application;

/// <summary>
/// Lo que unos permisos de rol conceden de verdad en una empresa: la máscara por módulos y el filtro de <c>operator.*</c>.
/// </summary>
/// <remarks>
/// La usan <see cref="AuthorizationService"/> (los claims de quien pide) y el techo de privilegios (lo que un rol le daría a otro):
/// con la misma función, <c>admin ⊆ admin</c> se cumple en cualquier empresa. Con <paramref name="modules"/> en <c>null</c> sólo
/// sobrevive el núcleo. Pura.
/// </remarks>
public static class EffectivePermissions
{
    public static IReadOnlyCollection<string> Resolve(
        IEnumerable<string> rolePermissions,
        TenantModuleSet? modules,
        bool isOperatorTenant,
        ModuleEntitlementMask mask) =>
        OperatorPermissionFilter.Apply(mask.Apply(rolePermissions, modules ?? TenantModuleSet.Empty), isOperatorTenant);
}
