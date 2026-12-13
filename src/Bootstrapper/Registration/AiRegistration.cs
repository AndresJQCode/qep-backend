using Bootstrapper.Copilot;
using BuildingBlocks.Application;
using FluentValidation;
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
    /// <summary>Casos de uso y validadores de Ai, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddAiModule(this IServiceCollection services)
    {
        services.AddScoped<IQueryHandler<ListAiModelsQuery, AiModelCatalogDto>, ListAiModelsHandler>();
        services.AddScoped<IQueryHandler<GetAiSettingsQuery, AiSettingsDto>, GetAiSettingsHandler>();
        // Spec 2026-10-29 §5: los agentes. Los validadores entran con AddValidatorsFromAssemblyContaining.
        services.AddScoped<IQueryHandler<ListAgentsQuery, AgentListResponse>, ListAgentsHandler>();
        services.AddScoped<IQueryHandler<ListAgentTemplatesQuery, IReadOnlyList<AgentTemplateDto>>, ListAgentTemplatesHandler>();
        services.AddScoped<IQueryHandler<GetAgentQuery, AgentEditorDto>, GetAgentHandler>();
        services.AddScoped<IQueryHandler<ExportAgentQuery, AgentExportDto>, ExportAgentHandler>();
        services.AddScoped<IQueryHandler<ListAiConnectionsQuery, IReadOnlyList<AiConnectionDto>>, ListAiConnectionsHandler>();
        services.AddScoped<ICommandHandler<CreateAgentCommand, AgentEditorDto>, CreateAgentHandler>();
        services.AddScoped<ICommandHandler<ImportAgentCommand, AgentEditorDto>, ImportAgentHandler>();
        services.AddScoped<ICommandHandler<CreateAgentFromTemplateCommand, AgentEditorDto>, CreateAgentFromTemplateHandler>();
        services.AddScoped<ICommandHandler<UpdateAgentCommand, AgentEditorDto>, UpdateAgentHandler>();
        services.AddScoped<ICommandHandler<SaveAgentDraftCommand, AgentDraftSavedDto>, SaveAgentDraftHandler>();
        services.AddScoped<ICommandHandler<PublishAgentCommand, AgentEditorDto>, PublishAgentHandler>();
        services.AddScoped<ICommandHandler<PauseAgentCommand, AgentEditorDto>, PauseAgentHandler>();
        services.AddScoped<ICommandHandler<ResumeAgentCommand, AgentEditorDto>, ResumeAgentHandler>();
        services.AddScoped<ICommandHandler<DeleteAgentCommand, bool>, DeleteAgentHandler>();
        // Plan 2026-11-12 Tarea 9: el historial de sesiones y la actividad del agente en una conversación.
        services.AddScoped<IQueryHandler<ListAgentSessionsQuery, AgentSessionListResponse>, ListAgentSessionsHandler>();
        services.AddScoped<IQueryHandler<GetConversationAgentActivityQuery, AgentActivityDto>, GetConversationAgentActivityHandler>();
        // Spec 2026-10-29 §7: el playground.
        services.AddScoped<ICommandHandler<CreateAgentTestCommand, AgentTestDto>, CreateAgentTestHandler>();
        services.AddScoped<ICommandHandler<SendAgentTestMessageCommand, AgentTestDto>, SendAgentTestMessageHandler>();
        services.AddScoped<IQueryHandler<GetAgentTestQuery, AgentTestDto>, GetAgentTestHandler>();
        services.AddScoped<ICommandHandler<DeleteAgentTestCommand, bool>, DeleteAgentTestHandler>();
        // Spec 2026-11-17 (copiloto) §8: configuración y estado.
        services.AddScoped<IQueryHandler<GetCopilotSettingsQuery, CopilotSettingsDto>, GetCopilotSettingsHandler>();
        services.AddScoped<ICommandHandler<UpdateCopilotSettingsCommand, CopilotSettingsDto>, UpdateCopilotSettingsHandler>();
        services.AddScoped<IQueryHandler<GetCopilotStatusQuery, CopilotStatusDto>, GetCopilotStatusHandler>();
        // Spec 2026-11-17 (copiloto) §8: los hilos privados del miembro.
        services.AddScoped<IQueryHandler<ListCopilotThreadsQuery, CopilotThreadPage>, ListCopilotThreadsHandler>();
        services.AddScoped<IQueryHandler<GetCopilotThreadQuery, CopilotThreadDto>, GetCopilotThreadHandler>();
        services.AddScoped<ICommandHandler<CreateCopilotThreadCommand, CopilotThreadDto>, CreateCopilotThreadHandler>();
        services.AddScoped<ICommandHandler<SendCopilotMessageCommand, CopilotThreadDto>, SendCopilotMessageHandler>();
        services.AddScoped<ICommandHandler<RetryCopilotMessageCommand, CopilotThreadDto>, RetryCopilotMessageHandler>();
        services.AddScoped<ICommandHandler<RenameCopilotThreadCommand, CopilotThreadDto>, RenameCopilotThreadHandler>();
        services.AddScoped<ICommandHandler<DeleteCopilotThreadCommand, bool>, DeleteCopilotThreadHandler>();
        services.AddValidatorsFromAssemblyContaining<CreateAgentValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Ai: conectan el módulo con otros módulos o con el host, que Ai no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddAiModuleAdapters(this IServiceCollection services)
    {
        // Plan 2026-11-12, C-1: la clave de cada proveedor es su conexión en Integrations; Ai no la ve, así que el adaptador va acá.
        services.AddScoped<IAiProviderCredentials, AiProviderCredentials>();
        // Spec 2026-10-29 §8.3: las fuentes de las herramientas de lectura y las respuestas rápidas, por adaptadores sobre Catalog,
        // Quotations y Mensajería (Ai no ve ninguno de los tres).
        services.AddScoped<IAiCatalogSearch, AiCatalogSearch>();
        // Spec 2026-11-17 (copiloto) D-C3: las herramientas del copiloto corren como el miembro, sobre las consultas de otros módulos.
        services.AddCopilotTools();
        services.AddScoped<IAiOrderStatusReader, AiOrderStatusReader>();
        services.AddScoped<IAiQuickReplies, AiQuickReplies>();
        // Spec 2026-10-29 §8.3 y P-4: create_quotation_draft escribe en Quotations y valida la asesora del agente, por adaptadores.
        services.AddScoped<IAiQuotationDrafts, AiQuotationDrafts>();
        // Spec 2026-11-23 §7.2: la Agenda del agente; Ai no referencia Scheduling, Mensajería ni Clientes.
        services.AddScoped<IAiScheduling, AiScheduling>();
        services.AddScoped<IAiQuotationAdvisors, AiQuotationAdvisors>();
        // Plan 2026-11-17 A3: las cuentas de cobro del editor del agente, con la regla de la tienda (ActiveBillingAccountOptions).
        services.AddScoped<IAiQuotationBillingAccounts, AiQuotationBillingAccounts>();
        // Spec 2026-10-29 D-A3 y §4.3: conexiones, miembros y la ocupación neutral, por adaptadores (Ai no ve Mensajería).
        services.AddScoped<IAiConnections, AiConnections>();
        services.AddScoped<IAiMembers, AiMembers>();
        // Spec 2026-11-17 (copiloto) D-C12, plan C3.4: nombres por id de usuario para el consumo por miembro y el contexto volátil.
        services.AddScoped<ICopilotMemberNames, CopilotMemberNames>();
        services.AddScoped<IAgentConnectionSlots, AgentConnectionSlots>();
        // Spec 2026-11-17 D-B18: qué chatbots publicados usan cada agente (SQL sobre automations; Ai no ve Automations).
        services.AddScoped<IAiChatbotUsage, AiChatbotUsage>();
        services.AddScoped<IAiChatbotNames, AiChatbotNames>();
        // Spec 2026-11-17 §6.5: el barrido de delegaciones huérfanas de Mensajería, que corre el worker de Ai.
        services.AddScoped<IAiDelegationSweep, AiDelegationSweep>();
        // Spec 2026-10-29 §6.1–§6.6 (plan 2026-11-12, Tarea 7): la cola, la conversación, el envío y el horario de los agentes en canales
        // reales, por adaptadores sobre Mensajería.
        services.AddScoped<IAiInbox, AiInbox>();
        services.AddScoped<IAiConversations, AiConversations>();
        services.AddScoped<IAiBotOutbound, AiBotOutbound>();
        services.AddScoped<IAiBusinessHours, AiBusinessHours>();
        return services;
    }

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
