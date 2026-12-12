using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Pipeline.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Pipeline en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PipelineRegistration
{
    /// <summary>Los permisos de Pipeline, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPipelineModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-13 D23 y P1 del plan: categoría "Pipeline" y núcleo (RequiredModules vacío), para que el enmascarado por
        // módulos no las toque y el 403 con la capacidad apagada salga con su código.
        services.AddSingleton(new PermissionDefinition(
            PipelinePermissions.DealRead,
            "Ver el embudo de ventas",
            "Permite ver el tablero, los negocios del tenant, el triage de conversaciones y los ajustes del embudo.",
            "Pipeline",
            "low",
            RequiredModules: [])
        {
            Shape = new("pipeline.deal", "Negocios", "read"),
            OfferedWith = [ModuleKeys.Pipeline],
        });
        services.AddSingleton(new PermissionDefinition(
            PipelinePermissions.DealManage,
            "Gestionar negocios",
            "Permite crear, editar, mover, ganar, perder y reabrir negocios, enlazar cotizaciones y decidir el triage.",
            "Pipeline",
            "medium",
            RequiredModules: [])
        {
            Shape = new("pipeline.deal", "Negocios", "manage"),
            OfferedWith = [ModuleKeys.Pipeline],
        });
        services.AddSingleton(new PermissionDefinition(
            PipelinePermissions.SettingsManage,
            "Configurar el embudo",
            "Permite cambiar las etapas del embudo y los motivos de pérdida y de descarte.",
            "Pipeline",
            "medium",
            RequiredModules: [])
        {
            Shape = new("pipeline.settings", "Configuración del embudo", "manage"),
            OfferedWith = [ModuleKeys.Pipeline],
        });
        return services;
    }

    /// <summary>Las políticas de Pipeline: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPipelineModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPipelineModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-10-13: sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                PipelinePermissions.DealRead,
                policy => AddPermissionRequirement(policy, PipelinePermissions.DealRead))
            .AddPolicy(
                PipelinePermissions.DealManage,
                policy => AddPermissionRequirement(policy, PipelinePermissions.DealManage))
            .AddPolicy(
                PipelinePermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, PipelinePermissions.SettingsManage));
}
