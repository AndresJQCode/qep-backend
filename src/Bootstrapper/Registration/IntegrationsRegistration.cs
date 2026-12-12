using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Integrations.Application;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Integrations en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class IntegrationsRegistration
{
    /// <summary>Los permisos de Integrations, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddIntegrationsModulePermissions(this IServiceCollection services)
    {

        // Spec 2026-10-08 (Integraciones), «Permisos»: núcleo, para que el enmascarado por módulos no
        // las toque. Gestionar es "high": cambia las credenciales con las que la empresa le habla a sus
        // clientes.
        services.AddSingleton(new PermissionDefinition(
            IntegrationsPermissions.ConnectionRead,
            "Ver integraciones",
            "Permite ver las conexiones del tenant con plataformas externas, sin sus credenciales.",
            "Integrations",
            "medium",
            RequiredModules: [])
        {
            Shape = new("integrations.connection", "Conexiones", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            IntegrationsPermissions.ConnectionManage,
            "Gestionar integraciones",
            "Permite conectar, probar, pausar, reanudar y eliminar conexiones con plataformas externas y cambiar sus credenciales.",
            "Integrations",
            "high",
            RequiredModules: [])
        {
            Shape = new("integrations.connection", "Conexiones", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Integrations: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddIntegrationsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddIntegrationsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                IntegrationsPermissions.ConnectionRead,
                policy => AddPermissionRequirement(policy, IntegrationsPermissions.ConnectionRead))
            .AddPolicy(
                IntegrationsPermissions.ConnectionManage,
                policy => AddPermissionRequirement(policy, IntegrationsPermissions.ConnectionManage));
}
