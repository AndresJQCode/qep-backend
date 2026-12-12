using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Messaging.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Messaging en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class MessagingRegistration
{
    /// <summary>Los permisos de Messaging, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddMessagingModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-09 §6.3: categoría "Messaging" y núcleo (RequiredModules vacío), para que el
        // enmascarado por módulos no las toque y el 403 con módulo apagado salga con su código.
        // Spec 2026-12-08: de aquí a los del copiloto (Messaging, Pipeline, Automations y Ai) siguen de núcleo por el 403 con su
        // código, y cada uno declara en OfferedWith la capacidad que revisa su handler para que el catálogo de roles sólo lo
        // ofrezca con ella prendida.
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.ConversationRead,
            "Ver la bandeja de WhatsApp",
            "Permite ver las conversaciones de WhatsApp del tenant, su hilo y sus archivos.",
            "Messaging",
            "medium",
            RequiredModules: [])
        {
            Shape = new("messaging.conversation", "Conversaciones", "read"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.ConversationManage,
            "Responder en la bandeja de WhatsApp",
            "Permite responder mensajes, marcarlos como leídos y resolver o reabrir conversaciones.",
            "Messaging",
            "medium",
            RequiredModules: [])
        {
            Shape = new("messaging.conversation", "Conversaciones", "manage"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        // Spec 2026-10-11 §6.4: núcleo como las otras dos de Messaging; el módulo lo revisa cada handler.
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.CampaignManage,
            "Gestionar campañas de WhatsApp",
            "Permite crear, programar, lanzar y cancelar campañas de plantillas de WhatsApp a etiquetas o clientes; cada mensaje tiene costo.",
            "Messaging",
            "high",
            RequiredModules: [])
        {
            Shape = new("messaging.campaign", "Campañas", "manage"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        // Spec 2026-10-12 §3.5: núcleo como las demás de Messaging; el módulo lo revisa cada handler.
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.QuickReplyManage,
            "Gestionar respuestas rápidas de WhatsApp",
            "Permite crear, editar y borrar los textos guardados que los asesores insertan en la bandeja de WhatsApp.",
            "Messaging",
            "medium",
            RequiredModules: [])
        {
            Shape = new("messaging.quick_reply", "Respuestas rápidas", "manage"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        // Spec 2026-10-15 §3.7: núcleo como las demás de Messaging; el módulo lo revisa cada handler.
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.ResolutionReasonManage,
            "Gestionar motivos de resolución",
            "Permite renombrar y archivar los motivos con los que se resuelven las conversaciones de la bandeja.",
            "Messaging",
            "low",
            RequiredModules: [])
        {
            Shape = new("messaging.resolution_reason", "Motivos de resolución", "manage"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        // Spec 2026-10-21 D-H8: núcleo como las demás de Messaging; el módulo lo revisa cada handler.
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.BusinessHoursManage,
            "Administrar horarios de atención",
            "Permite crear, editar, duplicar y asignar los horarios de atención de los números de la bandeja.",
            "Messaging",
            "low",
            RequiredModules: [])
        {
            Shape = new("messaging.business_hours", "Horarios de atención", "manage"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        // Spec 2026-12-06 D3: núcleo como las demás de Messaging; el módulo lo revisa cada handler.
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.TeamManage,
            "Administrar equipos",
            "Permite crear, editar y borrar los equipos de la bandeja y elegir quién pertenece a cada uno.",
            "Messaging",
            "low",
            RequiredModules: [])
        {
            Shape = new("messaging.team", "Equipos", "manage"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        // Spec 2026-10-14 §4.6: núcleo como las demás de Messaging; el módulo lo revisa cada handler.
        services.AddSingleton(new PermissionDefinition(
            MessagingPermissions.TemplateManage,
            "Gestionar plantillas de WhatsApp",
            "Permite crear, sincronizar y borrar las plantillas de WhatsApp de una conexión y aprovisionar la plantilla de cotización; cada plantilla pasa por la revisión de Meta.",
            "Messaging",
            "high",
            RequiredModules: [])
        {
            Shape = new("messaging.template", "Plantillas", "manage"),
            OfferedWith = [ModuleKeys.Messaging],
        });
        return services;
    }

    /// <summary>Las políticas de Messaging: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddMessagingModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddMessagingModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                MessagingPermissions.ConversationRead,
                policy => AddPermissionRequirement(policy, MessagingPermissions.ConversationRead))
            .AddPolicy(
                MessagingPermissions.ConversationManage,
                policy => AddPermissionRequirement(policy, MessagingPermissions.ConversationManage))
            .AddPolicy(
                MessagingPermissions.CampaignManage,
                policy => AddPermissionRequirement(policy, MessagingPermissions.CampaignManage))
            // Sin esta política, RequireAuthorization(QuickReplyManage) no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                MessagingPermissions.QuickReplyManage,
                policy => AddPermissionRequirement(policy, MessagingPermissions.QuickReplyManage))
            // Spec 2026-10-15: sin esta política, RequireAuthorization(ResolutionReasonManage) no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                MessagingPermissions.ResolutionReasonManage,
                policy => AddPermissionRequirement(policy, MessagingPermissions.ResolutionReasonManage))
            // Spec 2026-10-21: sin esta política, RequireAuthorization(BusinessHoursManage) no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                MessagingPermissions.BusinessHoursManage,
                policy => AddPermissionRequirement(policy, MessagingPermissions.BusinessHoursManage))
            // Spec 2026-12-06: sin esta política, RequireAuthorization(TeamManage) no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                MessagingPermissions.TeamManage,
                policy => AddPermissionRequirement(policy, MessagingPermissions.TeamManage))
            // Spec 2026-10-14: sin esta política, RequireAuthorization(TemplateManage) no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                MessagingPermissions.TemplateManage,
                policy => AddPermissionRequirement(policy, MessagingPermissions.TemplateManage));
}
