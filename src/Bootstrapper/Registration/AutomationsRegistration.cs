using BuildingBlocks.Application;
using FluentValidation;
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
    /// <summary>Casos de uso y validadores de Automations, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddAutomationsModule(this IServiceCollection services)
    {
        // Automations (spec 2026-10-21 §4.4): lista, creación, lectura, edición, borrador, validación, publicación, pausa, reanudación,
        // duplicado, borrado, exportar e importar el chatbot. A mano, como el resto: sin registro, 500 (CompositionRootTests).
        services.AddValidatorsFromAssemblyContaining<CreateChatbotValidator>();
        services.AddScoped<IQueryHandler<ListChatbotsQuery, ChatbotListResponse>, ListChatbotsHandler>();
        services.AddScoped<IQueryHandler<GetChatbotQuery, ChatbotEditorDto>, GetChatbotHandler>();
        services.AddScoped<IQueryHandler<ListSelectableConnectionsQuery, IReadOnlyList<SelectableConnectionDto>>, ListSelectableConnectionsHandler>();
        services.AddScoped<IQueryHandler<ListExternalApisQuery, IReadOnlyList<ExternalApiRefDto>>, ListExternalApisHandler>();
        services.AddScoped<IQueryHandler<ListRunsQuery, IReadOnlyList<RunDto>>, ListRunsHandler>();
        services.AddScoped<ICommandHandler<CreateChatbotCommand, ChatbotEditorDto>, CreateChatbotHandler>();
        services.AddScoped<ICommandHandler<UpdateChatbotCommand, ChatbotEditorDto>, UpdateChatbotHandler>();
        services.AddScoped<ICommandHandler<SaveChatbotDraftCommand, DraftSavedDto>, SaveChatbotDraftHandler>();
        services.AddScoped<IQueryHandler<ValidateChatbotQuery, IReadOnlyList<FlowIssueDto>>, ValidateChatbotHandler>();
        services.AddScoped<ICommandHandler<PublishChatbotCommand, ChatbotEditorDto>, PublishChatbotHandler>();
        services.AddScoped<ICommandHandler<PauseChatbotCommand, ChatbotEditorDto>, PauseChatbotHandler>();
        services.AddScoped<ICommandHandler<ResumeChatbotCommand, ChatbotEditorDto>, ResumeChatbotHandler>();
        services.AddScoped<IQueryHandler<ListChatbotVersionsQuery, ChatbotVersionListResponse>, ListChatbotVersionsHandler>();
        services.AddScoped<ICommandHandler<RestoreChatbotVersionCommand, ChatbotEditorDto>, RestoreChatbotVersionHandler>();
        services.AddScoped<ICommandHandler<DuplicateChatbotCommand, ChatbotEditorDto>, DuplicateChatbotHandler>();
        services.AddScoped<ICommandHandler<DeleteChatbotCommand, bool>, DeleteChatbotHandler>();
        services.AddScoped<IQueryHandler<ExportChatbotQuery, ChatbotExportDto>, ExportChatbotHandler>();
        services.AddScoped<ICommandHandler<ImportChatbotCommand, ChatbotEditorDto>, ImportChatbotHandler>();
        // Automations (spec 2026-11-18): subir y completar el archivo de un bloque «Mensaje».
        services.AddScoped<ICommandHandler<CreateChatbotMediaSessionCommand, ChatbotMediaSessionDto>, CreateChatbotMediaSessionHandler>();
        services.AddScoped<ICommandHandler<CompleteChatbotMediaCommand, ChatbotMediaFileDto>, CompleteChatbotMediaHandler>();
        // Automations (spec 2026-10-21 D-C8): el catálogo de plantillas, guardar un chatbot como plantilla y borrarla.
        services.AddScoped<IQueryHandler<ListChatbotTemplatesQuery, TemplateCatalogDto>, ListChatbotTemplatesHandler>();
        services.AddScoped<ICommandHandler<SaveChatbotAsTemplateCommand, TemplateDto>, SaveChatbotAsTemplateHandler>();
        services.AddScoped<ICommandHandler<DeleteChatbotTemplateCommand, bool>, DeleteChatbotTemplateHandler>();
        // Automations (spec 2026-10-21 §8, D-S1..D-S3): el simulador del editor sobre el borrador.
        services.AddScoped<ICommandHandler<StartSimulationCommand, SimulationDto>, StartSimulationHandler>();
        services.AddScoped<ICommandHandler<SendSimulationMessageCommand, SimulationDto>, SendSimulationMessageHandler>();
        services.AddScoped<ICommandHandler<DeleteSimulationCommand, bool>, DeleteSimulationHandler>();
        return services;
    }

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
