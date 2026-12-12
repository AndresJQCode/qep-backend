using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Automations.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Automations en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class AutomationsRegistration
{
    /// <summary>Los permisos de Automations, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddAutomationsModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-21 D-C10: categoría "Automations" y núcleo (RequiredModules vacío), como Pipeline: con [automations] el 403
        // con la capacidad apagada saldría authorization.denied en vez de tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            AutomationsPermissions.ChatbotRead,
            "Ver chatbots",
            "Permite ver los chatbots, sus plantillas y las conexiones que atienden.",
            "Automations",
            "low",
            RequiredModules: [])
        {
            Shape = new("automations.chatbot", "Chatbots", "read"),
            OfferedWith = [ModuleKeys.Automations],
        });
        services.AddSingleton(new PermissionDefinition(
            AutomationsPermissions.ChatbotManage,
            "Gestionar chatbots",
            "Permite crear, editar, publicar, pausar y borrar chatbots y sus plantillas.",
            "Automations",
            "medium",
            RequiredModules: [])
        {
            Shape = new("automations.chatbot", "Chatbots", "manage"),
            OfferedWith = [ModuleKeys.Automations],
        });
        return services;
    }

    /// <summary>Las políticas de Automations: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddAutomationsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddAutomationsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-10-21 D-C10: sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                AutomationsPermissions.ChatbotRead,
                policy => AddPermissionRequirement(policy, AutomationsPermissions.ChatbotRead))
            .AddPolicy(
                AutomationsPermissions.ChatbotManage,
                policy => AddPermissionRequirement(policy, AutomationsPermissions.ChatbotManage));
}
