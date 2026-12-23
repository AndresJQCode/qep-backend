using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Calco de la autorización de los módulos de negocio: tenant de la ruta distinto del activo, o permiso faltante → 403
/// <c>authorization.denied</c>, nunca 404. Después, el módulo apagado → 403 <c>tenancy.module_not_enabled</c>. Es la segunda capa: la
/// política de la ruta ya exige el permiso, y el handler lo revalida antes de tocar el repositorio.</summary>
internal static class InvoicingAuthorization
{
    public const string DeniedCode = "authorization.denied";

    public static async Task EnsureAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, string permission, CancellationToken cancellationToken)
    {
        if (executionContext.TenantId.Value != tenantId || !executionContext.HasPermission(permission))
        {
            throw Denied();
        }

        await TenantModuleGuard.EnsureEnabledAsync(tenantModules, tenantId, TenantModuleKeys.Invoicing, cancellationToken);
    }

    /// <summary>La misma doble capa con lo que <see cref="InvoicingAccess"/> acepta: el permiso o su alias, y el módulo o su alias.</summary>
    public static async Task EnsureAsync(
        IExecutionContext executionContext,
        ITenantModules tenantModules,
        InvoicingAccess access,
        Guid tenantId,
        string permission,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (executionContext.TenantId.Value != tenantId || !access.HasPermission(executionContext, permission))
        {
            throw Denied();
        }

        await TenantModuleGuard.EnsureAnyEnabledAsync(tenantModules, tenantId, access.AcceptedModules, cancellationToken);
    }

    public static RequestForbiddenException Denied() =>
        new(DeniedCode, "The subject cannot perform this invoicing operation for this tenant.");
}
