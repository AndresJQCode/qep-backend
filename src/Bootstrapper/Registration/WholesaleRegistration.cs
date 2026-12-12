using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Wholesale.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Wholesale en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class WholesaleRegistration
{
    /// <summary>Los permisos de Wholesale, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddWholesaleModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-17 (mayorista): con [wholesale], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            WholesalePermissions.DistributorRead,
            "Ver distribuidores",
            "Permite ver los distribuidores, su lista de precios y su asesor.",
            "Mayorista",
            "low",
            RequiredModules: [ModuleKeys.Wholesale])
        {
            Shape = new("wholesale.distributor", "Distribuidores", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WholesalePermissions.DistributorManage,
            "Gestionar distribuidores",
            "Permite invitar, editar, bloquear y desbloquear distribuidores.",
            "Mayorista",
            "medium",
            RequiredModules: [ModuleKeys.Wholesale])
        {
            Shape = new("wholesale.distributor", "Distribuidores", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Wholesale: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddWholesaleModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddWholesaleModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-17 (mayorista): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                WholesalePermissions.DistributorRead,
                policy => AddPermissionRequirement(policy, WholesalePermissions.DistributorRead))
            .AddPolicy(
                WholesalePermissions.DistributorManage,
                policy => AddPermissionRequirement(policy, WholesalePermissions.DistributorManage));
}
