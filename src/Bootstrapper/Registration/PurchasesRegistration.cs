using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Purchases.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Purchases en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PurchasesRegistration
{
    /// <summary>Los permisos de Purchases, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPurchasesModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-17 (compras): con [purchases], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            PurchasesPermissions.OrderRead,
            "Ver órdenes de compra",
            "Permite ver las órdenes de compra y descargar su PDF.",
            "Compras",
            "low",
            RequiredModules: [ModuleKeys.Purchases])
        {
            Shape = new("purchases.order", "Órdenes de compra", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            PurchasesPermissions.OrderManage,
            "Gestionar órdenes de compra",
            "Permite crear, editar, enviar, confirmar, recibir y cancelar órdenes de compra.",
            "Compras",
            "medium",
            RequiredModules: [ModuleKeys.Purchases])
        {
            Shape = new("purchases.order", "Órdenes de compra", "manage"),
        });
        // Spec 2026-12-03 (compras, confirmar al enviar): mismo criterio de módulo que los otros dos; sólo admin.
        services.AddSingleton(new PermissionDefinition(
            PurchasesPermissions.SettingsManage,
            "Gestionar ajustes de compras",
            "Permite cambiar los ajustes de Compras.",
            "Compras",
            "medium",
            RequiredModules: [ModuleKeys.Purchases])
        {
            Shape = new("purchases.settings", "Ajustes de compras", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Purchases: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPurchasesModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPurchasesModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-17 (compras): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                PurchasesPermissions.OrderRead,
                policy => AddPermissionRequirement(policy, PurchasesPermissions.OrderRead))
            .AddPolicy(
                PurchasesPermissions.OrderManage,
                policy => AddPermissionRequirement(policy, PurchasesPermissions.OrderManage))
            .AddPolicy(
                PurchasesPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, PurchasesPermissions.SettingsManage));
}
