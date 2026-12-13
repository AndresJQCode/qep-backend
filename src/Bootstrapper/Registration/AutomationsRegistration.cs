using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Automations.Application;
using Modules.Automations.Application.Engine;
using Modules.Automations.Infrastructure.Http;
using Modules.Integrations.Infrastructure.ExternalApi;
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

    /// <summary>Adaptadores de Bootstrapper de Automations: conectan el módulo con otros módulos o con el host, que Automations no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddAutomationsModuleAdapters(this IServiceCollection services)
    {
        // Spec 2026-10-21 §5.3: lo que Automations necesita de Mensajería e Integrations, por adaptadores.
        services.AddScoped<IAutomationConnections, AutomationConnections>();
        services.AddScoped<IAutomationExternalApis, AutomationExternalApis>();
        // Spec 2026-10-25 D-5: los miembros que pueden responder, los mismos que ofrece «Transferir».
        services.AddScoped<IAutomationMembers, AutomationMembers>();
        // Spec 2026-11-17 §5.2: los agentes de IA del tenant para el bloque «Agente IA», leídos de Ai.
        services.AddScoped<IAutomationsAgentDirectory, AutomationsAgentDirectory>();
        // Spec 2026-11-19 (chatbot CRM action): the tags and open stages for the «Acción de CRM» block, read from Customers and Pipeline.
        services.AddScoped<IAutomationsCrmDirectory, AutomationsCrmDirectory>();
        // Spec 2026-10-26 D-5, D-7 y D-10: la autorización de datos del cliente de la conversación, en Customers.
        services.AddScoped<IAutomationDataConsents, AutomationDataConsents>();
        // Spec 2026-11-19 (chatbot CRM action): the conversation's customer, shared with «Política de datos», and the «Acción de CRM»
        // block over Customers and Pipeline as the system.
        services.AddScoped<ConversationCustomerResolver>();
        services.AddScoped<IAutomationCrm, AutomationCrm>();
        services.AddScoped<IAutomationBusinessHours, AutomationBusinessHours>();
        // Spec 2026-10-21 D-H2, D-H5 y fallo P2-R31: el cliente del bloque HTTP va acá y no en AddAutomationsInfrastructure porque su handler
        // primario (anti-SSRF: sin redirecciones, sin proxy, ConnectCallback que rechaza rangos internos) es de Integrations.Infrastructure.
        // Sin loggers: el de HttpClient registraría la URL con la query del cliente. CompositionRootTests lo amarra.
        services.AddSingleton<IExternalApiUrlPolicy, AutomationExternalApiUrlPolicy>();
        services.AddHttpClient(HttpBlockExecutor.HttpClientName, HttpBlockExecutor.ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(() =>
            {
                // Spec 2026-11-03 D-8: el pool va acá y no en CreateHandler, que también usa el probador de la conexión, una llamada suelta.
                var handler = ExternalApiUrlPolicy.CreateHandler();
                handler.PooledConnectionIdleTimeout = HttpBlockExecutor.PooledConnectionIdleTimeout;
                handler.PooledConnectionLifetime = HttpBlockExecutor.PooledConnectionLifetime;
                return handler;
            })
            .RemoveAllLoggers();
        // Spec 2026-10-21 §5.3, D-M5 y D-M14: los puertos del motor sobre la cola, la conversación, la salida del bot y los medios de
        // Mensajería, y el nombre de la empresa por Tenancy.
        services.AddScoped<IAutomationInboundQueue, AutomationInboundQueue>();
        services.AddScoped<IAutomationConversations, AutomationConversations>();
        services.AddScoped<IAutomationMessenger, AutomationMessenger>();
        services.AddScoped<IAutomationMedia, AutomationMedia>();
        services.AddScoped<IAutomationTenantNames, AutomationTenantNames>();
        // Spec 2026-10-21 §5.2: una unidad del motor por fila del inbox, en el scope que abre AutomationInboxWorker.
        services.AddScoped<RunEffects>();
        // Spec 2026-10-25 D-E5: el parámetro es opcional en RunProcessor; sin este registro el contenedor lo arma sin registro de unidades
        // y nada se pone rojo. CompositionRootTests lo amarra.
        services.AddScoped<RunUnitWriter>();
        services.AddScoped<RunProcessor>();
        services.AddScoped<ManualRunStarter>();
        // Spec 2026-10-21 §8: el simulador usa el mismo ejecutor HTTP y el mismo puerto de horario que el motor.
        services.AddScoped<SimulationRunner>();
        // Spec 2026-11-18: el archivo de un bloque «Mensaje» de chatbot. La política es la columna WhatsApp de Mensajería, el archivo vive en
        // Storage (dueño ChatbotMedia, sin pasar por sus handlers ni sus permisos: lo autoriza automations.chatbot.manage) y Storage lo
        // revisa y comprime con el sniffer y el compresor de Mensajería.
        services.AddScoped<IChatbotMediaPolicy, ChatbotMediaPolicy>();
        services.AddScoped<IChatbotMediaStore, ChatbotMediaStore>();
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

    /// <summary>Adaptadores de Bootstrapper de Automations: conectan el módulo con otros módulos o con el host, que Automations no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddAutomationsModuleConnectionSlots(this IServiceCollection services)
    {
        // Spec 2026-10-29 §4.3: la ocupación neutral de las conexiones (messaging.connection_bots), sincronizada en la transacción del
        // chatbot. SQL entre esquemas: va acá, no en Automations.
        services.AddScoped<IChatbotConnectionSlots, ChatbotConnectionSlots>();
        return services;
    }
}
