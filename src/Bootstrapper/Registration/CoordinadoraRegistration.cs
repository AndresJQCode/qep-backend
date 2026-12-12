using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Coordinadora.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Coordinadora en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class CoordinadoraRegistration
{
    /// <summary>Los permisos de Coordinadora, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddCoordinadoraModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-21 (integración Coordinadora) §5.6: con [coordinadora], ModuleEntitlementMask quita el permiso al apagar el módulo y
        // el editor de roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            CoordinadoraPermissions.SettingsManage,
            "Configurar Coordinadora",
            "Permite configurar la conexión de Coordinadora: remitente, cuenta, producto y paquete por defecto.",
            "Coordinadora",
            "high",
            RequiredModules: [ModuleKeys.Coordinadora])
        {
            Shape = new("coordinadora.settings", "Configuración de Coordinadora", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CoordinadoraPermissions.ShipmentManage,
            "Generar guías de Coordinadora",
            "Permite cotizar, generar, imprimir, seguir y anular la guía de Coordinadora de un pedido.",
            "Coordinadora",
            "medium",
            RequiredModules: [ModuleKeys.Coordinadora])
        {
            Shape = new("coordinadora.shipment", "Guías de Coordinadora", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Coordinadora: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddCoordinadoraModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddCoordinadoraModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-21 (integración Coordinadora): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                CoordinadoraPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, CoordinadoraPermissions.SettingsManage))
            .AddPolicy(
                CoordinadoraPermissions.ShipmentManage,
                policy => AddPermissionRequirement(policy, CoordinadoraPermissions.ShipmentManage));
}
