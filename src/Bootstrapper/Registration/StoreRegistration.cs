using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using StorePermissions = Modules.Store.Application.StorePermissions;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Store en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class StoreRegistration
{
    /// <summary>Los permisos de Store, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddStoreModulePermissions(this IServiceCollection services)
    {
        // Spec de la tienda en línea (2026-11-03): con [store], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece. La bandeja no declara permiso nuevo: usa quotations.order.manage.
        services.AddSingleton(new PermissionDefinition(
            StorePermissions.SettingsManage,
            "Configurar la tienda en línea",
            "Permite publicar la tienda, cambiar su marca, contacto, monedas con sus cuentas y modo de precios.",
            "Tienda",
            "medium",
            RequiredModules: [ModuleKeys.Store])
        {
            Shape = new("store.settings", "Configuración de la tienda", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Store: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddStoreModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddStoreModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec de la tienda en línea: sin esta política, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                StorePermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, StorePermissions.SettingsManage));
}
