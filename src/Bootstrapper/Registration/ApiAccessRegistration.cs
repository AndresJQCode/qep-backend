using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.ApiAccess.Application;
using Modules.Authorization.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo ApiAccess en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class ApiAccessRegistration
{
    /// <summary>Los permisos de ApiAccess, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddApiAccessModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-30: las claves de API exigen el módulo developer; sin él el permiso ni se ofrece en el editor de roles.
        services.AddSingleton(new PermissionDefinition(
            ApiAccessPermissions.ApiKeyManage,
            "Administrar claves de API",
            "Permite crear, ver y revocar las claves con las que tus sistemas se conectan a QEP.",
            "Developer",
            "high",
            RequiredModules: [ModuleKeys.Developer])
        {
            Shape = new("developer.api_key", "Claves de API", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de ApiAccess: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddApiAccessModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddApiAccessModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-10-30: la otra mitad del permiso de claves de API; sin ella el síntoma es 500, no 403.
            .AddPolicy(
                ApiAccessPermissions.ApiKeyManage,
                policy => AddPermissionRequirement(policy, ApiAccessPermissions.ApiKeyManage));
}
