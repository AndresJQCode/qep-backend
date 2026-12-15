using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Siigo.Application;

/// <summary>Copia de <c>ShopifyAuthorization</c>: tenant de la ruta distinto del activo, o permiso faltante → 403
/// <c>authorization.denied</c>, nunca 404. Después, el módulo apagado → 403 <c>tenancy.module_not_enabled</c>. Es la
/// segunda capa: la política de la ruta ya exige el permiso, y el handler lo revalida antes de tocar el repositorio.
/// Spec 2026-12-15 (facturación electrónica), hasta la rebanada 7: basta el permiso de Siigo o su equivalente de Invoicing
/// (<see cref="SiigoPermissions.SettingsManageEquivalent"/> y compañía), y basta el módulo <c>siigo</c> o el módulo <c>invoicing</c>.</summary>
internal static class SiigoAuthorization
{
    public const string DeniedCode = "authorization.denied";

    private static readonly TenantModuleKey[] AcceptedModules = [TenantModuleKeys.Siigo, TenantModuleKeys.Invoicing];

    public static async Task EnsureAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, string permission, CancellationToken cancellationToken)
    {
        if (executionContext.TenantId.Value != tenantId
            || !(executionContext.HasPermission(permission) || executionContext.HasPermission(EquivalentOf(permission))))
        {
            throw Denied();
        }

        await TenantModuleGuard.EnsureAnyEnabledAsync(tenantModules, tenantId, AcceptedModules, cancellationToken);
    }

    public static RequestForbiddenException Denied() =>
        new(DeniedCode, "The subject cannot perform this Siigo operation for this tenant.");

    // Un permiso que no es de Siigo no tiene equivalente: se devuelve él mismo y la comprobación queda como estaba.
    private static string EquivalentOf(string permission) => permission switch
    {
        SiigoPermissions.SettingsManage => SiigoPermissions.SettingsManageEquivalent,
        SiigoPermissions.InvoiceIssue => SiigoPermissions.InvoiceIssueEquivalent,
        SiigoPermissions.CallsRead => SiigoPermissions.CallsReadEquivalent,
        _ => permission,
    };
}
