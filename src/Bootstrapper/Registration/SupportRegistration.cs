using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using SupportPermissions = Modules.Support.Application.SupportPermissions;
using SupportPolicies = Modules.Support.Application.SupportPolicies;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Support en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SupportRegistration
{
    /// <summary>Casos de uso y validadores de Support, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddSupportModule(this IServiceCollection services)
    {
        // Support, spec 2026-11-14. A mano y con ruta completa, como Loans: un handler olvidado compila, mapea su endpoint y
        // responde 500.
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListTicketTypesQuery, IReadOnlyList<Modules.Support.Application.SupportTicketTypeDto>>,
            Modules.Support.Application.ListTicketTypesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.CreateTicketTypeCommand, Modules.Support.Application.SupportTicketTypeDto>,
            Modules.Support.Application.CreateTicketTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.UpdateTicketTypeCommand, Modules.Support.Application.SupportTicketTypeDto>,
            Modules.Support.Application.UpdateTicketTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.DeleteTicketTypeCommand, Modules.Support.Application.DeleteTicketTypeResult>,
            Modules.Support.Application.DeleteTicketTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ReorderTicketTypesCommand, IReadOnlyList<Modules.Support.Application.SupportTicketTypeDto>>,
            Modules.Support.Application.ReorderTicketTypesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetSupportSettingsQuery, Modules.Support.Application.SupportSettingsDto>,
            Modules.Support.Application.GetSupportSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.UpdateSupportSettingsCommand, Modules.Support.Application.SupportSettingsDto>,
            Modules.Support.Application.UpdateSupportSettingsHandler>();
        // Fase 3: el formulario público, versionado (plan F14); los documentos legales del portal, versionados por tipo (spec
        // 2026-11-15 §7).
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetFormSettingsQuery, Modules.Support.Application.SupportFormSettingsDto>,
            Modules.Support.Application.GetFormSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.UpdateFormSettingsCommand, Modules.Support.Application.SupportFormSettingsDto>,
            Modules.Support.Application.UpdateFormSettingsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetLegalDocumentsQuery, Modules.Support.Application.SupportLegalDocumentsDto>,
            Modules.Support.Application.GetLegalDocumentsHandler>();
        services.AddScoped<
            IQueryHandler<
                Modules.Support.Application.GetLegalDocumentHistoryQuery, Modules.Support.Application.SupportLegalDocumentHistoryDto>,
            Modules.Support.Application.GetLegalDocumentHistoryHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetLegalDocumentVersionQuery, Modules.Support.Application.SupportLegalDocumentDto>,
            Modules.Support.Application.GetLegalDocumentVersionHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.PublishLegalDocumentCommand, Modules.Support.Application.SupportLegalDocumentDto>,
            Modules.Support.Application.PublishLegalDocumentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.CreateTicketCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.CreateTicketHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetTicketQuery, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.GetTicketHandler>();
        services.AddScoped<
            IQueryHandler<
                Modules.Support.Application.GetLegalAcceptanceSnapshotQuery,
                Modules.Support.Application.SupportLegalAcceptanceSnapshotDto>,
            Modules.Support.Application.GetLegalAcceptanceSnapshotHandler>();
        services.AddScoped<
            ICommandHandler<
                Modules.Support.Application.GetTicketAttachmentDownloadCommand, Modules.Support.Application.SupportAttachmentDownloadDto>,
            Modules.Support.Application.GetTicketAttachmentDownloadHandler>();
        // Fase 4b (H13): el PDF de una respuesta formal desde la consola.
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.GetReplyDocumentDownloadCommand, Modules.Support.Application.SupportDocumentLinkDto>,
            Modules.Support.Application.GetReplyDocumentDownloadHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListSupportAssigneesQuery, Modules.Support.Application.SupportAssigneesDto>,
            Modules.Support.Application.ListSupportAssigneesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ChangeTicketStatusCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.ChangeTicketStatusHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.AssignTicketCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.AssignTicketHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.TakeTicketCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.TakeTicketHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ExtendTicketCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.ExtendTicketHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ReissueTicketPinCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.ReissueTicketPinHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ChangeTicketTypeCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.ChangeTicketTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.LinkTicketCustomerCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.LinkTicketCustomerHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ChangeTicketPriorityCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.ChangeTicketPriorityHandler>();
        // Spec 2026-11-22: la fecha límite de una tarea. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ChangeTicketDueDateCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.ChangeTicketDueDateHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListTicketsQuery, Modules.Support.Application.SupportTicketPageDto>,
            Modules.Support.Application.ListTicketsHandler>();
        // Fase 4b (H24): el reporte de Soporte.
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetSupportReportQuery, Modules.Support.Application.SupportReportDto>,
            Modules.Support.Application.GetSupportReportHandler>();
        // Fase 2 (Mensajería).
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.CreateTicketFromConversationCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.CreateTicketFromConversationHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListConversationTicketsQuery, Modules.Support.Application.SupportConversationTicketsDto>,
            Modules.Support.Application.ListConversationTicketsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListTicketMessagesQuery, Modules.Support.Application.SupportTicketMessagesDto>,
            Modules.Support.Application.ListTicketMessagesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.PinTicketMessageCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.PinTicketMessageHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ReleaseTicketMessageCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.ReleaseTicketMessageHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.SetTicketFollowThreadCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.SetTicketFollowThreadHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListUnclassifiedQuery, Modules.Support.Application.SupportUnclassifiedDto>,
            Modules.Support.Application.ListUnclassifiedHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.AssignUnclassifiedCommand, Modules.Support.Application.SupportUnclassifiedDto>,
            Modules.Support.Application.AssignUnclassifiedHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.DismissUnclassifiedCommand, Modules.Support.Application.SupportUnclassifiedDto>,
            Modules.Support.Application.DismissUnclassifiedHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetReplyOptionsQuery, Modules.Support.Application.SupportReplyOptionsDto>,
            Modules.Support.Application.GetReplyOptionsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.SendTicketReplyCommand, Modules.Support.Application.SupportReplyResultDto>,
            Modules.Support.Application.SendTicketReplyHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.AddTicketNoteCommand, Modules.Support.Application.SupportTicketNoteDto>,
            Modules.Support.Application.AddTicketNoteHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListTicketNotesQuery, Modules.Support.Application.SupportTicketNotesDto>,
            Modules.Support.Application.ListTicketNotesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.OpenNoteAttachmentCommand, Modules.Support.Application.SupportNoteAttachmentSessionDto>,
            Modules.Support.Application.OpenNoteAttachmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.CompleteNoteAttachmentCommand, Modules.Support.Application.SupportNoteAttachmentStatusDto>,
            Modules.Support.Application.CompleteNoteAttachmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.GetNoteFileDownloadCommand, Modules.Support.Application.SupportAttachmentDownloadDto>,
            Modules.Support.Application.GetNoteFileDownloadHandler>();
        // Spec 2026-11-22 (tareas internas) §5.2: el alta y los candidatos a responsable. El validador entra con
        // AddValidatorsFromAssemblyContaining<UpdateSupportSettingsValidator>.
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.CreateTaskCommand, Modules.Support.Application.SupportTicketDetailDto>,
            Modules.Support.Application.CreateTaskHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListTaskAssigneesQuery, Modules.Support.Application.SupportAssigneesDto>,
            Modules.Support.Application.ListTaskAssigneesHandler>();
        services.AddScoped<Modules.Support.Application.SupportTicketDtoComposer>();
        // Spec 2026-11-22 (tareas internas) §5.6: la puerta única de todo ticket; una instancia por request memoiza el acceso.
        services.AddScoped<Modules.Support.Application.SupportTicketScope>();
        // Spec 2026-11-22 §8.6: the settings DTO with the unassigned-alert block (names, options and the schedule that rules).
        services.AddScoped<Modules.Support.Application.SupportSettingsComposer>();
        services.AddValidatorsFromAssemblyContaining<Modules.Support.Application.UpdateSupportSettingsValidator>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.FilePublicTicketCommand, Modules.Support.Application.SupportPublicFiledDto>,
            Modules.Support.Application.FilePublicTicketHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.LookupPublicTicketCommand, Modules.Support.Application.SupportPublicTicketDto>,
            Modules.Support.Application.LookupPublicTicketHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.RatePublicTicketCommand, Modules.Support.Application.SupportPublicTicketDto>,
            Modules.Support.Application.RatePublicTicketHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.LookupPublicSurveyQuery, Modules.Support.Application.SupportPublicSurveyDto>,
            Modules.Support.Application.LookupPublicSurveyHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.AnswerPublicSurveyCommand, Modules.Support.Application.SupportPublicSurveyDto>,
            Modules.Support.Application.AnswerPublicSurveyHandler>();
        services.AddScoped<
            ICommandHandler<
                Modules.Support.Application.OpenPublicAttachmentCommand, Modules.Support.Application.SupportPublicAttachmentSessionDto>,
            Modules.Support.Application.OpenPublicAttachmentHandler>();
        services.AddScoped<
            ICommandHandler<
                Modules.Support.Application.CompletePublicAttachmentCommand, Modules.Support.Application.SupportPublicAttachmentStatusDto>,
            Modules.Support.Application.CompletePublicAttachmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Support.Application.ResendPublicPinCommand, bool>,
            Modules.Support.Application.ResendPublicPinHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetPublicFormQuery, Modules.Support.Application.SupportPublicFormDto>,
            Modules.Support.Application.GetPublicFormHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.GetPublicConsultQuery, Modules.Support.Application.SupportPublicConsultDto>,
            Modules.Support.Application.GetPublicConsultHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListPublicSupportDepartmentsQuery, Modules.Support.Application.SupportPublicGeoListDto>,
            Modules.Support.Application.ListPublicSupportDepartmentsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Support.Application.ListPublicSupportCitiesQuery, Modules.Support.Application.SupportPublicGeoListDto>,
            Modules.Support.Application.ListPublicSupportCitiesHandler>();
        return services;
    }

    /// <summary>Los permisos de Support, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddSupportModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-14 (soporte, C1): con [support], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.Read,
            "Ver tickets de soporte",
            "Permite ver todos los tickets de soporte del tenant, su detalle y su trazabilidad.",
            "Soporte",
            "low",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.ticket", "Tickets", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.Manage,
            "Gestionar tickets de soporte",
            "Permite crear tickets y cambiar su estado, su responsable, su tipo y su cliente.",
            "Soporte",
            "medium",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.ticket", "Tickets", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.SettingsManage,
            "Configurar soporte",
            "Permite crear, editar y ordenar los tipos de ticket y fijar cuántos días hábiles antes un ticket está por vencer.",
            "Soporte",
            "medium",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.settings", "Configuración de soporte", "manage"),
        });
        // Spec 2026-11-22 (tareas internas, §5.6): riesgo bajo, porque no abre ningún ticket de cliente; con [support],
        // ModuleEntitlementMask lo quita al apagar el módulo.
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.TaskUse,
            "Usar tareas internas",
            "Permite crear tareas internas y trabajar las propias, las que creaste o te asignaron. No da acceso a los tickets de clientes.",
            "Soporte",
            "low",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.task", "Tareas internas", "use"),
        });
        return services;
    }

    /// <summary>Las políticas de Support: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddSupportModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddSupportModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-14 (soporte): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                SupportPermissions.Read,
                policy => AddPermissionRequirement(policy, SupportPermissions.Read))
            .AddPolicy(
                SupportPermissions.Manage,
                policy => AddPermissionRequirement(policy, SupportPermissions.Manage))
            .AddPolicy(
                SupportPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, SupportPermissions.SettingsManage))
            // Plan D5: ver tickets acepta leer o gestionar, y D15: leer los ajustes acepta además configurar. Un solo claim con
            // varios valores permitidos; no son permisos, así que no se asignan a roles.
            .AddPolicy(
                SupportPolicies.TicketView,
                policy => AddAnyPermissionRequirement(policy, SupportPermissions.Read, SupportPermissions.Manage))
            .AddPolicy(
                SupportPolicies.SettingsView,
                policy => AddAnyPermissionRequirement(
                    policy, SupportPermissions.Read, SupportPermissions.Manage, SupportPermissions.SettingsManage))
            // Spec 2026-11-22 (tareas internas) §5.6 y plan D10: actuar sobre un ticket y verlo por la puerta; la decisión fina por
            // ticket es de SupportTicketScope. No son permisos, así que no se asignan a roles.
            .AddPolicy(
                SupportPolicies.TicketAct,
                policy => AddAnyPermissionRequirement(policy, SupportPermissions.Manage, SupportPermissions.TaskUse))
            .AddPolicy(
                SupportPolicies.TicketScopedView,
                policy => AddAnyPermissionRequirement(
                    policy, SupportPermissions.Read, SupportPermissions.Manage, SupportPermissions.TaskUse));
}
