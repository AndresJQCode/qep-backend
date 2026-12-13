using BuildingBlocks.Application;
using FluentValidation;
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
    /// <summary>Casos de uso y validadores de Messaging, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddMessagingModule(this IServiceCollection services)
    {
        // Messaging (spec 2026-10-09): el webhook de Meta, anónimo y firmado.
        services.AddScoped<IQueryHandler<VerifyWebhookQuery, string?>, VerifyWebhookHandler>();
        services.AddScoped<ICommandHandler<ReceiveWebhookCommand, bool>, ReceiveWebhookHandler>();
        // Messaging (spec 2026-10-09 §8.7): lista, detalle e hilo. Cada handler a mano: sin registro, 500.
        services.AddValidatorsFromAssemblyContaining<ListConversationsValidator>();
        services.AddScoped<IQueryHandler<ListConversationsQuery, ConversationPageDto>, ListConversationsHandler>();
        services.AddScoped<IQueryHandler<GetConversationQuery, ConversationSummary>, GetConversationHandler>();
        services.AddScoped<IQueryHandler<GetConversationAutomationQuery, ConversationAutomationDetailsDto>, GetConversationAutomationHandler>();
        services.AddScoped<IQueryHandler<ListMessagesQuery, MessagePageDto>, ListMessagesHandler>();
        // API externa de Messaging (spec 2026-10-30 §5.2): las dos lecturas y el envío de la clave de API.
        services.AddScoped<IQueryHandler<ListExternalConnectionsQuery, IReadOnlyList<ExternalConnectionDto>>, ListExternalConnectionsHandler>();
        services.AddScoped<IQueryHandler<ListExternalTemplatesQuery, IReadOnlyList<ExternalTemplateDto>>, ListExternalTemplatesHandler>();
        services.AddScoped<IQueryHandler<GetExternalMessageQuery, ExternalMessageDto>, GetExternalMessageHandler>();
        services.AddScoped<ICommandHandler<SendExternalTemplateCommand, ExternalMessageResult>, SendExternalTemplateHandler>();
        // Messaging (spec 2026-10-09 §8.8): búsqueda en el historial.
        services.AddScoped<IQueryHandler<SearchMessagesQuery, SearchPageDto>, SearchMessagesHandler>();
        // Messaging (spec 2026-10-09 §8.3): envío de texto idempotente por clientId.
        services.AddScoped<ICommandHandler<SendMessageCommand, MessageDto>, SendMessageHandler>();
        // Messaging (spec 2026-10-11 §6): la nota de voz, con las mismas guardas que el texto.
        services.AddScoped<ICommandHandler<SendAudioMessageCommand, MessageDto>, SendAudioMessageHandler>();
        // Messaging-media-reply R1: la sesión de subida del adjunto del asesor (imagen o documento).
        services.AddScoped<ICommandHandler<CreateMediaUploadSessionCommand, MediaUploadSessionDto>, CreateMediaUploadSessionHandler>();
        // Messaging-media-reply R3: la confirmación del adjunto. El validador entra con AddValidatorsFromAssemblyContaining de arriba.
        services.AddScoped<ICommandHandler<SendMediaMessageCommand, MessageDto>, SendMediaMessageHandler>();
        // Messaging (spec 2026-10-11 §5): plantillas. Conexiones y catálogo para leer; enviar una plantilla y abrir una conversación con ella.
        services.AddScoped<IQueryHandler<ListMessagingConnectionsQuery, IReadOnlyList<MessagingConnectionDto>>, ListMessagingConnectionsHandler>();
        services.AddScoped<IQueryHandler<ListTemplatesQuery, IReadOnlyList<MessageTemplateDto>>, ListTemplatesHandler>();
        services.AddScoped<ICommandHandler<SendTemplateMessageCommand, MessageDto>, SendTemplateMessageHandler>();
        services.AddScoped<ICommandHandler<StartConversationCommand, StartConversationResult>, StartConversationHandler>();
        // Spec 2026-11-17: abrir la conversación del cliente sin enviar. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<ICommandHandler<OpenCustomerConversationCommand, OpenCustomerConversationResult>, OpenCustomerConversationHandler>();
        // Messaging (spec 2026-10-11 §6.2): campañas. Cada handler a mano: sin registro, 500.
        services.AddScoped<IQueryHandler<ListCampaignsQuery, CampaignPageDto<CampaignSummaryDto>>, ListCampaignsHandler>();
        services.AddScoped<IQueryHandler<GetCampaignQuery, CampaignDetailDto>, GetCampaignHandler>();
        services.AddScoped<IQueryHandler<ListCampaignRecipientsQuery, CampaignPageDto<CampaignRecipientDto>>, ListCampaignRecipientsHandler>();
        services.AddScoped<IQueryHandler<PreviewAudienceQuery, AudiencePreviewDto>, PreviewAudienceHandler>();
        services.AddScoped<ICommandHandler<CreateCampaignCommand, CampaignDetailDto>, CreateCampaignHandler>();
        services.AddScoped<ICommandHandler<UpdateCampaignCommand, CampaignDetailDto>, UpdateCampaignHandler>();
        services.AddScoped<ICommandHandler<DeleteCampaignCommand, bool>, DeleteCampaignHandler>();
        services.AddScoped<ICommandHandler<LaunchCampaignCommand, CampaignDetailDto>, LaunchCampaignHandler>();
        services.AddScoped<ICommandHandler<CancelCampaignCommand, CampaignDetailDto>, CancelCampaignHandler>();
        services.AddScoped<ICommandHandler<RetryCampaignCommand, CampaignDetailDto>, RetryCampaignHandler>();
        // Messaging (spec 2026-11-09): el mensaje programado de una conversación. Cada handler a mano: sin registro, 500 (lo cubre
        // ScheduledMessageApiTests.EveryRouteIsRegisteredAndAnswersItsStatus). Los validadores entran con AddValidatorsFromAssemblyContaining
        // de arriba. Los cinco de gestión arman a mano su ScheduledMessageManager (es internal de Application): no se registra.
        services.AddScoped<ScheduledMessageMapper>();
        services.AddScoped<IQueryHandler<GetScheduledMessageQuery, ScheduledMessageEnvelopeDto>, GetScheduledMessageHandler>();
        services.AddScoped<IQueryHandler<GetScheduledMessageMediaQuery, MediaStreamDto?>, GetScheduledMessageMediaHandler>();
        services.AddScoped<ICommandHandler<CreateScheduledMessageCommand, ScheduleMessageResult>, CreateScheduledMessageHandler>();
        services.AddScoped<ICommandHandler<CreateScheduledVoiceNoteCommand, ScheduleMessageResult>, CreateScheduledVoiceNoteHandler>();
        services.AddScoped<ICommandHandler<UpdateScheduledMessageCommand, ScheduledMessageDto>, UpdateScheduledMessageHandler>();
        services.AddScoped<ICommandHandler<CancelScheduledMessageCommand, bool>, CancelScheduledMessageHandler>();
        services.AddScoped<ICommandHandler<SendScheduledMessageNowCommand, ScheduledMessageDto>, SendScheduledMessageNowHandler>();
        services.AddScoped<ICommandHandler<RetryScheduledMessageCommand, ScheduledMessageDto>, RetryScheduledMessageHandler>();
        services.AddScoped<ICommandHandler<DiscardScheduledMessageCommand, bool>, DiscardScheduledMessageHandler>();
        // Messaging (spec 2026-10-12 §3.3): respuestas rápidas. Cada handler a mano: sin registro, 500.
        services.AddScoped<IQueryHandler<ListQuickRepliesQuery, QuickReplyListDto>, ListQuickRepliesHandler>();
        services.AddScoped<ICommandHandler<CreateQuickReplyCommand, QuickReplyDto>, CreateQuickReplyHandler>();
        services.AddScoped<ICommandHandler<UpdateQuickReplyCommand, QuickReplyDto>, UpdateQuickReplyHandler>();
        services.AddScoped<ICommandHandler<DeleteQuickReplyCommand, bool>, DeleteQuickReplyHandler>();
        // Spec 2026-10-29: el orden personal; el validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<ICommandHandler<SaveQuickReplyOrderCommand, QuickReplyListDto>, SaveQuickReplyOrderHandler>();
        // Spec 2026-10-15 §3.4: el catálogo de motivos de resolución. Sin estos registros, 500.
        services.AddScoped<IQueryHandler<ListResolutionReasonsQuery, IReadOnlyList<ResolutionReasonDto>>, ListResolutionReasonsHandler>();
        services.AddScoped<ICommandHandler<RenameResolutionReasonCommand, ResolutionReasonDto>, RenameResolutionReasonHandler>();
        services.AddScoped<ICommandHandler<ArchiveResolutionReasonCommand, bool>, ArchiveResolutionReasonHandler>();
        // Spec 2026-10-21: el catálogo de horarios de atención. Sin registrar el handler, la ruta responde 500.
        services.AddScoped<IQueryHandler<ListBusinessHoursQuery, BusinessHoursListDto>, ListBusinessHoursHandler>();
        // Spec 2026-10-28: reporte de mensajería; el validador entra con AddValidatorsFromAssemblyContaining de arriba.
        services.AddScoped<IQueryHandler<GetMessagingReportSummaryQuery, MessagingReportSummaryDto>, GetMessagingReportSummaryHandler>();
        services.AddScoped<IQueryHandler<GetMessagingWaitsReportQuery, MessagingWaitsReportDto>, GetMessagingWaitsReportHandler>();
        services.AddScoped<ICommandHandler<CreateBusinessHoursCommand, BusinessHoursDto>, CreateBusinessHoursHandler>();
        services.AddScoped<ICommandHandler<UpdateBusinessHoursCommand, BusinessHoursDto>, UpdateBusinessHoursHandler>();
        services.AddScoped<ICommandHandler<DeleteBusinessHoursCommand, bool>, DeleteBusinessHoursHandler>();
        services.AddScoped<ICommandHandler<DuplicateBusinessHoursCommand, BusinessHoursDto>, DuplicateBusinessHoursHandler>();
        services.AddScoped<ICommandHandler<SetDefaultBusinessHoursCommand, BusinessHoursDto>, SetDefaultBusinessHoursHandler>();
        // Spec 2026-12-06: los equipos de la bandeja. Sin registrar el handler, la ruta responde 500.
        services.AddScoped<IQueryHandler<ListTeamsQuery, TeamListDto>, ListTeamsHandler>();
        services.AddScoped<ICommandHandler<CreateTeamCommand, TeamDto>, CreateTeamHandler>();
        services.AddScoped<ICommandHandler<UpdateTeamCommand, TeamDto>, UpdateTeamHandler>();
        services.AddScoped<ICommandHandler<DeleteTeamCommand, bool>, DeleteTeamHandler>();
        // Spec 2026-10-29 §5: estado y reintento de la importación del historial por coexistencia. Sin estos registros, 500.
        services.AddScoped<IQueryHandler<GetHistorySyncQuery, HistorySyncDto>, GetHistorySyncHandler>();
        services.AddScoped<ICommandHandler<RetryHistorySyncCommand, HistorySyncDto>, RetryHistorySyncHandler>();
        // Messaging (spec 2026-10-14 §4.3): la pantalla de plantillas de una conexión y su refresco contra Meta.
        services.AddScoped<IQueryHandler<GetTemplateManagementQuery, TemplateManagementDto>, GetTemplateManagementHandler>();
        services.AddScoped<ICommandHandler<SyncTemplatesCommand, TemplateManagementDto>, SyncTemplatesHandler>();
        // Messaging (spec 2026-10-14 §4.3): crear una plantilla libre y mandarla a aprobación.
        services.AddScoped<ICommandHandler<CreateTemplateCommand, ManagedTemplateDto>, CreateTemplateHandler>();
        // Spec 2026-11-17: la sesión de subida de la imagen del encabezado; el validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<ICommandHandler<CreateTemplateHeaderImageSessionCommand, TemplateHeaderImageSessionDto>, CreateTemplateHeaderImageSessionHandler>();
        // Messaging (spec 2026-10-14 §4.3): aprovisionar, adoptar o reintentar la plantilla de cotización de una conexión.
        services.AddScoped<ICommandHandler<ProvisionQuotationTemplateCommand, ManagedTemplateDto>, ProvisionQuotationTemplateHandler>();
        services.AddScoped<ICommandHandler<ProvisionBillingTemplatesCommand, IReadOnlyList<ManagedTemplateDto>>, ProvisionBillingTemplatesHandler>();
        services.AddScoped<IQueryHandler<GetQuotationTemplateDraftQuery, SystemTemplateDraftDto>, GetQuotationTemplateDraftHandler>();
        services.AddScoped<IQueryHandler<GetBillingTemplatesDraftQuery, BillingTemplatesDraftDto>, GetBillingTemplatesDraftHandler>();
        // Messaging (spec 2026-11-09 D3): la plantilla de pedido, calcada de la de cotización; el validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<ICommandHandler<ProvisionOrderTemplateCommand, ManagedTemplateDto>, ProvisionOrderTemplateHandler>();
        services.AddScoped<IQueryHandler<GetOrderTemplateDraftQuery, SystemTemplateDraftDto>, GetOrderTemplateDraftHandler>();
        services.AddScoped<ICommandHandler<ProvisionInvoiceTemplateCommand, ManagedTemplateDto>, ProvisionInvoiceTemplateHandler>();
        services.AddScoped<IQueryHandler<GetInvoiceTemplateDraftQuery, SystemTemplateDraftDto>, GetInvoiceTemplateDraftHandler>();
        // Soporte fase 2: la plantilla «Aviso de respuesta», calcada de la de pedido sin encabezado.
        services.AddScoped<ICommandHandler<ProvisionSupportReplyTemplateCommand, ManagedTemplateDto>, ProvisionSupportReplyTemplateHandler>();
        services.AddScoped<IQueryHandler<GetSupportReplyTemplateDraftQuery, SystemTemplateDraftDto>, GetSupportReplyTemplateDraftHandler>();
        // Soporte fase 4b: la plantilla «Respuesta formal», calcada de la de pedido con el PDF de encabezado.
        services.AddScoped<ICommandHandler<ProvisionSupportFormalReplyTemplateCommand, ManagedTemplateDto>, ProvisionSupportFormalReplyTemplateHandler>();
        services.AddScoped<IQueryHandler<GetSupportFormalReplyTemplateDraftQuery, SystemTemplateDraftDto>, GetSupportFormalReplyTemplateDraftHandler>();
        // Soporte fase 4b: la plantilla de la encuesta, con los tres botones fijos.
        services.AddScoped<ICommandHandler<ProvisionSupportSurveyTemplateCommand, ManagedTemplateDto>, ProvisionSupportSurveyTemplateHandler>();
        services.AddScoped<IQueryHandler<GetSupportSurveyTemplateDraftQuery, SystemTemplateDraftDto>, GetSupportSurveyTemplateDraftHandler>();
        // Mayorista: la plantilla del aviso de invitación de distribuidor, calcada de la «Aviso de respuesta».
        services.AddScoped<ICommandHandler<ProvisionWholesaleInvitationNoticeTemplateCommand, ManagedTemplateDto>, ProvisionWholesaleInvitationNoticeTemplateHandler>();
        services.AddScoped<IQueryHandler<GetWholesaleInvitationNoticeTemplateDraftQuery, SystemTemplateDraftDto>, GetWholesaleInvitationNoticeTemplateDraftHandler>();
        // Support task notices: the assignment notice template, sibling of the wholesale invitation notice.
        services.AddScoped<ICommandHandler<ProvisionTaskNoticeTemplateCommand, ManagedTemplateDto>, ProvisionTaskNoticeTemplateHandler>();
        services.AddScoped<IQueryHandler<GetTaskNoticeTemplateDraftQuery, SystemTemplateDraftDto>, GetTaskNoticeTemplateDraftHandler>();
        services.AddScoped<ICommandHandler<ProvisionHrBirthdayNoticeTemplateCommand, ManagedTemplateDto>, ProvisionHrBirthdayNoticeTemplateHandler>();
        services.AddScoped<IQueryHandler<GetHrBirthdayNoticeTemplateDraftQuery, SystemTemplateDraftDto>, GetHrBirthdayNoticeTemplateDraftHandler>();
        // Agenda: la plantilla del recordatorio de cita, calcada de la del aviso de Mayorista.
        services.AddScoped<ICommandHandler<ProvisionAppointmentReminderTemplateCommand, ManagedTemplateDto>, ProvisionAppointmentReminderTemplateHandler>();
        services.AddScoped<IQueryHandler<GetAppointmentReminderTemplateDraftQuery, SystemTemplateDraftDto>, GetAppointmentReminderTemplateDraftHandler>();
        // Messaging (spec 2026-10-14 §4.3): borrar una plantilla en Meta y en el espejo.
        services.AddScoped<ICommandHandler<DeleteTemplateCommand, bool>, DeleteTemplateHandler>();
        // Spec 2026-11-20: cambiar la imagen del encabezado sin pasar por Meta. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<ICommandHandler<ReplaceTemplateHeaderImageCommand, ManagedTemplateDto>, ReplaceTemplateHeaderImageHandler>();
        // Messaging (spec 2026-10-09 §8.4–§8.5): marcar leído, resolver y reabrir.
        services.AddScoped<ReadReceipts>();
        services.AddScoped<ConversationChangeNotice>();
        services.AddScoped<ICommandHandler<MarkConversationReadCommand, bool>, MarkConversationReadHandler>();
        // El indicador «escribiendo» del asesor hacia WhatsApp e Instagram.
        services.AddScoped<ICommandHandler<SendTypingIndicatorCommand, bool>, SendTypingIndicatorHandler>();
        // Spec 2026-10-14: marcar no leída, espejo del read.
        services.AddScoped<ICommandHandler<MarkConversationUnreadCommand, bool>, MarkConversationUnreadHandler>();
        services.AddScoped<ICommandHandler<MarkUnreadFromMessageCommand, bool>, MarkUnreadFromMessageHandler>();
        services.AddScoped<ICommandHandler<ResolveConversationCommand, ConversationSummary>, ResolveConversationHandler>();
        services.AddScoped<ICommandHandler<ReopenConversationCommand, ConversationSummary>, ReopenConversationHandler>();
        // Messaging (spec 2026-10-10 §8.4): tomar, transferir y liberar. Cada handler a mano: sin registro, 500.
        services.AddScoped<ConversationAssignmentSteps>();
        services.AddScoped<ICommandHandler<TakeConversationCommand, ConversationSummary>, TakeConversationHandler>();
        services.AddScoped<ICommandHandler<TransferConversationCommand, ConversationSummary>, TransferConversationHandler>();
        services.AddScoped<ICommandHandler<ReleaseConversationCommand, ConversationSummary>, ReleaseConversationHandler>();
        // Spec 2026-10-24 §4.2: cambiar el cliente principal de la conversación.
        services.AddScoped<ICommandHandler<ChangeConversationCustomerCommand, ConversationSummary>, ChangeConversationCustomerHandler>();
        // Spec 2026-10-21: pausar y devolver el asistente. Sin registro, 500.
        services.AddScoped<ICommandHandler<PauseAutomationCommand, ConversationSummary>, PauseAutomationHandler>();
        services.AddScoped<ICommandHandler<ResumeAutomationCommand, ConversationSummary>, ResumeAutomationHandler>();
        // Spec 2026-10-31: iniciar el asistente desde el hilo. Sin registro, 500.
        services.AddScoped<ICommandHandler<StartAutomationCommand, ConversationSummary>, StartAutomationHandler>();
        services.AddScoped<ICommandHandler<ContinueAutomationCommand, ConversationSummary>, ContinueAutomationHandler>();
        // Spec 2026-10-26 §3.2: bloquear y desbloquear el contacto en Meta. Sin registro, 500.
        services.AddScoped<ICommandHandler<BlockContactCommand, ConversationSummary>, BlockContactHandler>();
        services.AddScoped<ICommandHandler<UnblockContactCommand, ConversationSummary>, UnblockContactHandler>();
        // Messaging (spec 2026-10-09 §8.6): servir el medio ya copiado con la sesión de QEP.
        services.AddScoped<IQueryHandler<GetMediaQuery, MediaStreamDto?>, GetMediaHandler>();
        // Messaging (spec 2026-10-10 §5.1, D-A1): el selector de transferir.
        services.AddScoped<IQueryHandler<ListAssigneesQuery, AssigneesDto>, ListAssigneesHandler>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Messaging: conectan el módulo con otros módulos o con el host, que Messaging no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddMessagingModuleAdapters(this IServiceCollection services)
    {
        // Messaging (spec 2026-10-09 §6.4): conexiones de WhatsApp por Integrations. El único punto donde
        // los dos módulos se tocan.
        services.AddScoped<IMessagingConnectionDirectory, MessagingConnectionDirectory>();
        // Messaging (spec 2026-10-09 §6.4): clientes por teléfono y nombres de miembros, por adaptadores.
        services.AddScoped<IMessagingCustomerDirectory, MessagingCustomerDirectory>();
        services.AddSingleton<IDialablePhoneNumbers, DialablePhoneNumbers>();
        services.AddScoped<IMessagingMemberNames, MessagingMemberNames>();
        // Spec 2026-10-21 D-I3: el nombre de los chatbots que firman mensajes, leído de Automations.
        services.AddScoped<IAutomationsChatbotNames, AutomationsChatbotNames>();
        // Soporte fase 2: el número de los tickets que nombran los eventos del hilo, leído de Soporte.
        services.AddScoped<IMessagingTicketNames, MessagingTicketNames>();
        // Spec 2026-10-31: iniciar el asistente desde el hilo; la decisión es de Automations (ManualRunStarter).
        services.AddScoped<IAutomationManualStart, AutomationManualStart>();
        // Spec 2026-10-21 §5.5: «Datos capturados» del asesor, leído de la corrida más reciente de Automations.
        services.AddScoped<IConversationAutomationDetails, AutomationConversationDetails>();
        // Spec 2026-10-12 §3.3 (D-Q5): el nombre del tenant para las variables de las respuestas rápidas, por Tenancy.
        services.AddScoped<IMessagingTenantNames, MessagingTenantNames>();
        // Spec 2026-10-10 §6.1.3: quién puede responder, por Tenancy, Identity y Authorization.
        services.AddScoped<IMessagingAssignees, MessagingAssignees>();
        // Messaging (spec 2026-10-09 §6.4 y §8.6): la copia de los medios entrantes, en el bucket privado de Storage.
        services.AddScoped<IMessagingMediaStore, MessagingMediaStore>();
        // Messaging-media-reply: el staging de los adjuntos del asesor (R1, R13) en el mismo bucket privado y el compresor de
        // imágenes (R12); el compresor no guarda estado y es singleton.
        services.AddScoped<IMessagingUploadStaging, MessagingUploadStaging>();
        services.AddSingleton<IMessagingImageCompressor, MessagingImageCompressor>();

        // Spec 2026-11-17: la imagen del encabezado de plantilla sobre Storage, con el mismo criterio que el logo: sin pasar por los
        // handlers de Storage ni por sus permisos (la autoriza messaging.template.manage).
        services.AddScoped<IMessagingTemplateImageStore, MessagingTemplateImageStore>();
        // Spec 2026-11-22 §9.2: the same for Messaging's topic; its authorizer is registered by AddMessagingRealtime (Bootstrapper does not
        // reference Messaging.Api).
        services.AddScoped<Modules.Messaging.Application.IMessagingMemberPermissions, MessagingMemberPermissions>();
        return services;
    }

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

    /// <summary>Casos de uso y validadores de Messaging, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddMessagingModuleApiScopes(this IServiceCollection services)
    {
        services.AddSingleton(new ApiScopeDefinition(
            MessagingScopes.TemplatesSend,
            "Enviar plantillas",
            "Incluye consultar las plantillas aprobadas.",
            "WhatsApp",
            ModuleKeys.Messaging.Value,
            RestrictableByConnection: true,
            // Spec 2026-12-13: en la consola, listar números y plantillas pide ConversationRead, y enviar una plantilla o abrir una
            // conversación pide ConversationManage. TemplateManage no: la clave no crea ni aprovisiona plantillas.
            ConsolePermissions: [MessagingPermissions.ConversationRead, MessagingPermissions.ConversationManage]));
        return services;
    }
}
