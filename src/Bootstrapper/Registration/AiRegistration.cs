using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Ai.Application;
using Modules.Authorization.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Ai en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class AiRegistration
{
    /// <summary>Los permisos de Ai, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddAiModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-29 §1: categoría "Ai" y núcleo (RequiredModules vacío), como Automations: con [ai] el 403 con la capacidad
        // apagada saldría authorization.denied en vez de tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            AiPermissions.AgentRead,
            "Ver agentes IA",
            "Permite ver los agentes IA, los modelos disponibles, su consumo y el estado de las claves de los proveedores.",
            "Ai",
            "low",
            RequiredModules: [])
        {
            Shape = new("ai.agent", "Agentes IA", "read"),
            OfferedWith = [ModuleKeys.Ai],
        });
        services.AddSingleton(new PermissionDefinition(
            AiPermissions.AgentManage,
            "Gestionar agentes IA",
            "Permite crear, editar, probar, publicar, pausar y borrar agentes IA.",
            "Ai",
            "high",
            RequiredModules: [])
        {
            Shape = new("ai.agent", "Agentes IA", "manage"),
            OfferedWith = [ModuleKeys.Ai],
        });
        // Spec 2026-11-17 (copiloto), D-C14: de núcleo como los de agentes; cada handler revisa la capacidad copilot.
        services.AddSingleton(new PermissionDefinition(
            AiPermissions.CopilotUse,
            "Usar el copiloto",
            "Permite preguntarle al copiloto por los datos de la empresa. Sólo ve lo que el miembro ya puede ver.",
            "Ai",
            "medium",
            RequiredModules: [])
        {
            Shape = new("ai.copilot", "Copiloto", "use"),
            OfferedWith = [ModuleKeys.Copilot],
        });
        services.AddSingleton(new PermissionDefinition(
            AiPermissions.CopilotManage,
            "Configurar el copiloto",
            "Permite elegir el proveedor y el modelo del copiloto, su contexto del negocio, el tope mensual de tokens y la retención.",
            "Ai",
            "high",
            RequiredModules: [])
        {
            Shape = new("ai.copilot", "Copiloto", "manage"),
            OfferedWith = [ModuleKeys.Copilot],
        });
        return services;
    }

    /// <summary>Las políticas de Ai: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddAiModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddAiModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-10-29: la otra mitad de los permisos de agentes IA; sin ella el síntoma es 500, no 403.
            .AddPolicy(
                AiPermissions.AgentRead,
                policy => AddPermissionRequirement(policy, AiPermissions.AgentRead))
            .AddPolicy(
                AiPermissions.AgentManage,
                policy => AddPermissionRequirement(policy, AiPermissions.AgentManage))
            // Spec 2026-11-17 (copiloto): la otra mitad de sus permisos; sin ella el síntoma es 500, no 403.
            .AddPolicy(
                AiPermissions.CopilotUse,
                policy => AddPermissionRequirement(policy, AiPermissions.CopilotUse))
            .AddPolicy(
                AiPermissions.CopilotManage,
                policy => AddPermissionRequirement(policy, AiPermissions.CopilotManage));
}
