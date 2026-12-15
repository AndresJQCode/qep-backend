using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Invoicing.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Invoicing (facturación electrónica, spec 2026-12-15) en el composition root. `AddQepPlatform` llama cada método
/// en el orden que fija su propio comentario. Por ahora sólo los permisos y sus políticas; los casos de uso y los adaptadores llegan con
/// la asignación de proveedor.
/// </summary>
internal static class InvoicingRegistration
{
    /// <summary>Los permisos de Invoicing, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddInvoicingModulePermissions(this IServiceCollection services)
    {
        // Con [invoicing], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo ofrece; la API responde
        // un 403 pelado, sin tenancy.module_not_enabled. Son los equivalentes de los tres de Siigo y comparten su riesgo.
        services.AddSingleton(new PermissionDefinition(
            InvoicingPermissions.SettingsManage,
            "Configurar la facturación electrónica",
            "Permite elegir con qué proveedor de facturación y con qué conexión factura cada empresa.",
            "Facturación electrónica",
            "high",
            RequiredModules: [ModuleKeys.Invoicing])
        {
            Shape = new("invoicing.settings", "Configuración de la facturación electrónica", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            InvoicingPermissions.InvoiceIssue,
            "Emitir facturas electrónicas",
            "Permite generar y reintentar la factura electrónica de un pedido con el proveedor de facturación de su empresa.",
            "Facturación electrónica",
            "high",
            RequiredModules: [ModuleKeys.Invoicing])
        {
            Shape = new("invoicing.invoice", "Facturas electrónicas", "invoice"),
        });
        services.AddSingleton(new PermissionDefinition(
            InvoicingPermissions.CallsRead,
            "Ver las fallas del proveedor de facturación",
            "Permite ver las llamadas al proveedor de facturación que fallaron, con la petición y la respuesta: incluyen datos del cliente.",
            "Facturación electrónica",
            "high",
            RequiredModules: [ModuleKeys.Invoicing])
        {
            Shape = new("invoicing.calls", "Fallas de las llamadas al proveedor de facturación", "read"),
        });
        return services;
    }

    /// <summary>Las políticas de Invoicing: una por permiso. La otra mitad de cada permiso de `AddInvoicingModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddInvoicingModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                InvoicingPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, InvoicingPermissions.SettingsManage))
            .AddPolicy(
                InvoicingPermissions.InvoiceIssue,
                policy => AddPermissionRequirement(policy, InvoicingPermissions.InvoiceIssue))
            .AddPolicy(
                InvoicingPermissions.CallsRead,
                policy => AddPermissionRequirement(policy, InvoicingPermissions.CallsRead));
}
