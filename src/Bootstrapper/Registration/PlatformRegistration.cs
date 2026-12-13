using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Platform.Application;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Platform en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PlatformRegistration
{
    /// <summary>Casos de uso y validadores de Platform, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddPlatformModule(this IServiceCollection services)
    {
        // El log de la aplicacion. Registrados a mano igual que el resto: un caso de uso que se
        // olvide compila, mapea su endpoint y falla recien en runtime con 500.
        services.AddScoped<
            IQueryHandler<ListRequestFailuresQuery, RequestFailurePage>,
            ListRequestFailuresHandler>();
        services.AddScoped<
            ICommandHandler<PurgeRequestFailuresCommand, PurgeRequestFailuresResult>,
            PurgeRequestFailuresHandler>();
        return services;
    }

    /// <summary>Los permisos de Platform, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPlatformModulePermissions(this IServiceCollection services)
    {
        // "high" las dos: el log arrastra la traza y el mensaje crudo de cualquier modulo --lo
        // que un 500 lleve adentro-- y el purgado borra en lote y no se deshace.
        services.AddSingleton(new PermissionDefinition(
            PlatformPermissions.RequestLogRead,
            "Leer el log de la aplicacion",
            "Permite consultar los POST, PUT, PATCH y DELETE que fallaron, con su error completo.",
            "Platform",
            "high",
            RequiredModules: [])
        {
            Shape = new("platform.request_log", "Log de la aplicación", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            PlatformPermissions.RequestLogPurge,
            "Purgar el log de la aplicacion",
            "Permite borrar del log lo anterior a la ultima semana.",
            "Platform",
            "high",
            RequiredModules: [])
        {
            Shape = new("platform.request_log", "Log de la aplicación", "purge"),
        });
        return services;
    }

    /// <summary>Las políticas de Platform: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPlatformModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPlatformModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                PlatformPermissions.RequestLogRead,
                policy => AddPermissionRequirement(policy, PlatformPermissions.RequestLogRead))
            .AddPolicy(
                PlatformPermissions.RequestLogPurge,
                policy => AddPermissionRequirement(policy, PlatformPermissions.RequestLogPurge));
}
