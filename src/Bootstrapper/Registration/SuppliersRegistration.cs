using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Suppliers.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Suppliers en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SuppliersRegistration
{
    /// <summary>Los permisos de Suppliers, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddSuppliersModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-23 D-14: proveedores exige el módulo suppliers.
        services.AddSingleton(new PermissionDefinition(
            SuppliersPermissions.Read,
            "Ver proveedores",
            "Permite ver el directorio de proveedores y exportarlo.",
            "Suppliers",
            "low",
            RequiredModules: [ModuleKeys.Suppliers])
        {
            Shape = new("suppliers.supplier", "Proveedores", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            SuppliersPermissions.Manage,
            "Gestionar proveedores",
            "Permite crear, editar, activar y desactivar proveedores.",
            "Suppliers",
            "medium",
            RequiredModules: [ModuleKeys.Suppliers])
        {
            Shape = new("suppliers.supplier", "Proveedores", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Suppliers: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddSuppliersModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddSuppliersModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-10-23 D-14: la otra mitad de los permisos de proveedores; sin ella el síntoma es 500.
            .AddPolicy(
                SuppliersPermissions.Read,
                policy => AddPermissionRequirement(policy, SuppliersPermissions.Read))
            .AddPolicy(
                SuppliersPermissions.Manage,
                policy => AddPermissionRequirement(policy, SuppliersPermissions.Manage));
}
