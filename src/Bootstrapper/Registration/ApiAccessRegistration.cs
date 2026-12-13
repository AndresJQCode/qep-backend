using Bootstrapper.ApiKeys;
using BuildingBlocks.Application;
using FluentValidation;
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
    /// <summary>Casos de uso y validadores de ApiAccess, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddApiAccessModule(this IServiceCollection services)
    {
        // ApiAccess, spec 2026-10-30: administración de claves de API. A mano, como los demás: un handler olvidado
        // compila y responde 500 en runtime.
        services.AddScoped<
            IQueryHandler<ListApiKeysQuery, IReadOnlyList<ApiKeyDto>>,
            ListApiKeysHandler>();
        services.AddScoped<
            IQueryHandler<ListApiKeyRequestsQuery, ApiKeyRequestPage>,
            ListApiKeyRequestsHandler>();
        services.AddScoped<
            IQueryHandler<ListApiScopesQuery, ApiScopeCatalogDto>,
            ListApiScopesHandler>();
        services.AddScoped<
            ICommandHandler<CreateApiKeyCommand, CreatedApiKeyDto>,
            CreateApiKeyHandler>();
        services.AddScoped<
            ICommandHandler<RevokeApiKeyCommand, ApiKeyDto>,
            RevokeApiKeyHandler>();
        // ApiAccess no ve a los módulos: cada uno registra aquí los scopes que ofrece, y el catálogo los filtra por
        // los módulos que el tenant tiene prendidos. Las conexiones entran por un puerto con adaptador en Bootstrapper.
        services.AddScoped<ApiScopeCatalog>();
        services.AddScoped<IApiKeyConnectionDirectory, ApiKeyConnectionDirectory>();
        services.AddScoped<IApiMessageStates, ApiMessageStates>();
        services.AddScoped<IApiKeyVerifier, ApiKeyVerifier>();
        services.AddValidatorsFromAssemblyContaining<CreateApiKeyValidator>();
        return services;
    }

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
