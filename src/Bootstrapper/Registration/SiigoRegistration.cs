using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Siigo.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Siigo en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SiigoRegistration
{
    /// <summary>Los permisos de Siigo, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddSiigoModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-18 (integración Siigo) §5.7: con [siigo], ModuleEntitlementMask quita el permiso al apagar el módulo y el
        // editor de roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            SiigoPermissions.SettingsManage,
            "Configurar Siigo",
            "Permite configurar las conexiones de Siigo: empresa, comprobante, impuestos, formas de pago y productos.",
            "Siigo",
            "high",
            RequiredModules: [ModuleKeys.Siigo])
        {
            Shape = new("siigo.settings", "Configuración de Siigo", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            SiigoPermissions.InvoiceIssue,
            "Facturar en Siigo",
            "Permite generar y reintentar la factura electrónica de un pedido en Siigo.",
            "Siigo",
            "high",
            RequiredModules: [ModuleKeys.Siigo])
        {
            Shape = new("siigo.invoice", "Facturas en Siigo", "invoice"),
        });
        // Spec 2026-11-21: con [siigo], ModuleEntitlementMask la quita al apagar el módulo y el editor de roles no la ofrece.
        services.AddSingleton(new PermissionDefinition(
            SiigoPermissions.CallsRead,
            "Ver las fallas de Siigo",
            "Permite ver las llamadas a Siigo que fallaron, con la petición y la respuesta: incluyen datos del cliente.",
            "Siigo",
            "high",
            RequiredModules: [ModuleKeys.Siigo])
        {
            Shape = new("siigo.calls", "Fallas de las llamadas a Siigo", "read"),
        });
        return services;
    }

    /// <summary>Las políticas de Siigo: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddSiigoModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddSiigoModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-18 (integración Siigo): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                SiigoPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, SiigoPermissions.SettingsManage))
            .AddPolicy(
                SiigoPermissions.InvoiceIssue,
                policy => AddPermissionRequirement(policy, SiigoPermissions.InvoiceIssue))
            .AddPolicy(
                SiigoPermissions.CallsRead,
                policy => AddPermissionRequirement(policy, SiigoPermissions.CallsRead));
}
