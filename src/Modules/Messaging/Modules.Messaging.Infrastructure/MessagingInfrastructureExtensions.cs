using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Modules.Messaging.Application;
using Modules.Messaging.Infrastructure.Campaigns;
using Modules.Messaging.Infrastructure.Media;
using Modules.Messaging.Infrastructure.Meta;
using Modules.Messaging.Infrastructure.Options;
using Modules.Messaging.Infrastructure.Persistence;
using Modules.Messaging.Infrastructure.Realtime;
using Modules.Messaging.Infrastructure.ScheduledMessages;
using Modules.Messaging.Infrastructure.Webhook;

namespace Modules.Messaging.Infrastructure;

public static class MessagingInfrastructureExtensions
{
    public static IServiceCollection AddMessagingInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException("Connection string 'QepDatabase' is required.");

        services.AddDbContext<MessagingDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", MessagingDbContext.Schema)));

        services.AddScoped<IConversationRepository, ConversationRepository>();
        services.AddScoped<IBotOutbound, BotOutbound>();
        // Spec 2026-10-21 D16: la plantilla de cotización al hilo del número, sin las guardas de la bandeja.
        services.AddScoped<IQuotationTemplateOutbound, QuotationTemplateOutbound>();
        services.AddScoped<TemplateSenderValues>();
        services.AddScoped<IBillingTemplateOutbound, BillingTemplateOutbound>();
        services.AddScoped<IOrderTemplateOutbound, OrderTemplateOutbound>();
        // Spec 2026-11-21: la factura de Siigo, por el mismo núcleo que el pedido.
        services.AddScoped<IInvoiceTemplateOutbound, InvoiceTemplateOutbound>();
        // Mayorista: el aviso por WhatsApp de una invitación de distribuidor, por el mismo núcleo que la plantilla de cobro.
        services.AddScoped<IWholesaleInvitationNoticeOutbound, WholesaleInvitationNoticeOutbound>();
        // Support task notices: the assignment notice, through the same core as the wholesale invitation notice.
        services.AddScoped<ITaskNoticeOutbound, TaskNoticeOutbound>();
        // HR birthday notices: the birthday digest, through the same core.
        services.AddScoped<IHrBirthdayNoticeOutbound, HrBirthdayNoticeOutbound>();
        // Agenda: el recordatorio de una cita por WhatsApp, por el mismo núcleo.
        services.AddScoped<IAppointmentReminderOutbound, AppointmentReminderOutbound>();
        // Soporte fase 2 (plan E12): la respuesta de un ticket por el hilo o por la plantilla, sin las guardas de la bandeja.
        services.AddScoped<ISupportReplyOutbound, SupportReplyOutbound>();
        // Spec 2026-10-11 decisión 9: abrir la conversación de un cliente desde la plataforma (SQL, como la ingesta).
        services.AddScoped<IConversationOpener, ConversationOpener>();
        services.AddScoped<IMessagingUnitOfWork, MessagingUnitOfWork>();
        // Plan 2026-11-17 Task 8: el aviso de liberación de la imagen del encabezado, en el SaveChanges de quien elimina la plantilla.
        services.AddScoped<ITemplateHeaderImageReleases, TemplateHeaderImageReleasePublisher>();
        // Spec 2026-11-18, regla 2 del owner: qué archivos de chatbot muestra todavía un mensaje de bot (para el barrido de Storage).
        services.AddScoped<IBotMediaReferences, BotMediaReferences>();
        // Borrar clientes (A-12 y P4): el candado compartido del cliente al colgarle una conversación, sobre la conexión de Mensajería.
        services.AddScoped<IMessagingCustomerReferenceLock, MessagingCustomerReferenceLock>();
        // §8.5: auditoría atómica propia, en la misma transacción que el agregado (nunca el IAuditRecorder de Tenancy).
        services.AddScoped<IMessagingAuditRecorder, MessagingAuditRecorder>();
        // Spec 2026-10-10 §8.7: los eventos que escriben los handlers, en el mismo SaveChanges que el agregado.
        services.AddScoped<IConversationEvents, ConversationEvents>();
        // Soporte fase 2 (plan E11): los eventos de ticket del hilo, en la transacción de quien llama.
        services.AddScoped<IConversationEventAppender, ConversationEventAppender>();
        services.AddScoped<IAutomationInbox, AutomationInbox>();
        // §7.6 y §8.7: las lecturas de la bandeja y el armado de ConversationSummary por página.
        services.AddScoped<IConversationQueries, ConversationQueries>();
        // Spec 2026-11-22 §8.5: the contact name of a conversation, for the bell entries that point at it.
        services.AddScoped<IMessagingConversationLabels, MessagingConversationLabels>();
        services.AddScoped<IMessageQueries, MessageQueries>();
        services.AddScoped<IExternalMessageQueries, ExternalMessageQueries>();
        services.AddScoped<ConversationSummaryBuilder>();
        // Spec 2026-10-10 P20: la membresía de quien llama, una vez por request.
        services.AddScoped<CallerMembership>();
        // §7.3 y §8.8: la búsqueda full-text con statement_timeout acotado.
        services.AddScoped<IMessageSearch, MessageSearch>();
        // Spec 2026-10-14 (tiempo real), decisión 6: los avisos salen por pg_notify y cada pod los escucha y los
        // reparte a los IMessagingEventSink registrados (el del hub lo registra Modules.Messaging.Api).
        services.AddScoped<IMessagingNotifier, PgMessagingNotifier>();
        services.AddHostedService<MessagingEventsListener>();
        // Spec 2026-10-09 §8.2: la firma del webhook y la cola deduplicada de entregas.
        services.AddSingleton<IWebhookSignatureVerifier, HmacWebhookSignatureVerifier>();
        services.AddScoped<IWebhookDeliveries, WebhookDeliveries>();
        // §8.2: rutas con caché por pod, procesador por entrega y el worker que reclama.
        services.AddMemoryCache();
        services.AddSingleton<MessagingMetrics>();
        services.AddScoped<WebhookRouting>();
        services.AddScoped<WebhookDeliveryProcessor>();
        services.AddHostedService<WebhookDeliveryWorker>();
        // §8.2: purga diaria de las entregas procesadas.
        services.AddHostedService<WebhookPurgeWorker>();
        // Decisión 3: el cliente de Graph de Messaging, mismo patrón que el de Integrations (sin redirecciones,
        // 10 s, sin los logs de HttpClient, que escribirían la URL). §8.3: el reclamo idempotente del envío.
        services.AddHttpClient(WhatsAppCloudClient.HttpClientName, WhatsAppCloudClient.ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(() => WhatsAppCloudClient.CreatePrimaryHandler())
            .RemoveAllLoggers();
        // Spec 2026-10-11 §6.4: la subida de la nota de voz, igual que el anterior pero con 30 s.
        services.AddHttpClient(WhatsAppCloudClient.UploadHttpClientName, WhatsAppCloudClient.ConfigureUploadClient)
            .ConfigurePrimaryHttpMessageHandler(() => WhatsAppCloudClient.CreatePrimaryHandler())
            .RemoveAllLoggers();
        // Messaging-media-reply: la subida de imágenes y documentos (hasta 100 MB), con 5 minutos.
        services.AddHttpClient(WhatsAppCloudClient.MediaHttpClientName, WhatsAppCloudClient.ConfigureMediaClient)
            .ConfigurePrimaryHttpMessageHandler(() => WhatsAppCloudClient.CreatePrimaryHandler())
            .RemoveAllLoggers();
        services.AddSingleton<IWhatsAppCloudClient, WhatsAppCloudClient>();
        // Spec 2026-10-14 §6.2: la Messaging API de Instagram (graph.instagram.com, 10 s) y la descarga de adjuntos entrantes desde el
        // CDN de Meta (con redirecciones, 5 min). Decisión 16: el transcodificador de notas de voz.
        services.AddHttpClient(InstagramClient.HttpClientName, InstagramClient.ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(() => InstagramClient.CreatePrimaryHandler())
            .RemoveAllLoggers();
        services.AddHttpClient(InstagramClient.DownloadHttpClientName, InstagramClient.ConfigureDownloadClient)
            .ConfigurePrimaryHttpMessageHandler(() => InstagramClient.CreateDownloadHandler())
            .RemoveAllLoggers();
        services.AddSingleton<IInstagramClient, InstagramClient>();
        services.AddSingleton<IOpusTranscoder, ConcentusOpusTranscoder>();
        services.AddScoped<IOutboundMessages, OutboundMessages>();
        // Spec 2026-10-14 D-T8: el catálogo lee del espejo; el refresco es el mismo servicio que usa la pantalla de administración.
        services.AddScoped<TemplateMirrorSync>();
        services.AddScoped<TemplateManagementReader>();
        services.AddScoped<IMessageTemplates, MirroredTemplateCatalog>();
        // Spec 2026-10-11 §6: las campañas. El agregado con tracking, las lecturas con sus contadores y el armado de los DTO.
        services.AddScoped<ICampaignRepository, CampaignRepository>();
        // Spec 2026-11-09: los mensajes programados, con tracking.
        services.AddScoped<IScheduledMessageRepository, ScheduledMessageRepository>();
        services.AddScoped<ICampaignQueries, CampaignQueries>();
        services.AddScoped<CampaignMapper>();
        // Spec 2026-10-12 §3.1: las respuestas rápidas, con tracking; el atajo repetido lo traduce MessagingUnitOfWork.
        services.AddScoped<IQuickReplyRepository, QuickReplyRepository>();
        services.AddScoped<IResolutionReasonRepository, ResolutionReasonRepository>();
        services.AddScoped<IResolutionReasonNames, ResolutionReasonRepository>();
        // Spec 2026-10-29 §5: la importación del historial de una conexión, con tracking.
        services.AddScoped<IHistorySyncRepository, HistorySyncRepository>();
        // Spec 2026-11-17 §5.3: las delegaciones de un chatbot a un agente, con tracking.
        services.AddScoped<IBotDelegationRepository, BotDelegationRepository>();
        // Spec 2026-10-21 §5: los horarios de atención; el repositorio es también el puerto IBusinessHours (misma instancia por scope).
        services.AddScoped<IBusinessHoursRepository, BusinessHoursRepository>();
        // Spec 2026-12-06 §2: los equipos de la bandeja y sus personas; el nombre repetido lo traduce MessagingSaveChanges.
        services.AddScoped<ITeamRepository, TeamRepository>();
        // Spec 2026-10-28: la extracción SQL del reporte de mensajería.
        services.AddScoped<IMessagingReportSource, MessagingReportSource>();
        // El cast es a propósito: las dos interfaces tienen que compartir la instancia scoped (un solo repositorio por solicitud).
        services.AddScoped<IBusinessHours>(provider => (BusinessHoursRepository)provider.GetRequiredService<IBusinessHoursRepository>());
        // Spec 2026-11-22 D-14: the schedules as a capability shared with other modules (the contract lives in BuildingBlocks, like
        // IUserReferenceProbe); Support counts its unassigned-ticket hours through it without referencing Messaging.
        services.AddScoped<BuildingBlocks.Application.BusinessHours.IBusinessHoursProvider, BusinessHoursProvider>();
        // Spec 2026-10-14 §4.3: el espejo de plantillas.
        services.AddScoped<IMessageTemplateRepository, MessageTemplateRepository>();
        // Spec 2026-10-14 §5: la señal que el consumidor Quotations leerá por un adaptador en Bootstrapper.
        services.AddScoped<IQuotationTemplateReadiness, QuotationTemplateReadiness>();
        services.AddScoped<IBillingTemplateReadiness, BillingTemplateReadiness>();
        // Spec 2026-11-09 D5: la del pedido, para el directorio de canales y el sender de Meta en Bootstrapper.
        services.AddScoped<IOrderTemplateReadiness, OrderTemplateReadiness>();
        // Spec 2026-11-21: la de la factura, para el directorio de canales y el sender de Meta.
        services.AddScoped<IInvoiceTemplateReadiness, InvoiceTemplateReadiness>();
        // Soporte fase 2: la de «Aviso de respuesta», para las opciones de respuesta de un ticket y su envío por plantilla.
        services.AddScoped<ISupportReplyTemplateReadiness, SupportReplyTemplateReadiness>();
        // Soporte fase 4b: la de «Respuesta formal», para las opciones de respuesta formal y su envío por plantilla con el PDF.
        services.AddScoped<ISupportFormalReplyTemplateReadiness, SupportFormalReplyTemplateReadiness>();
        // Soporte fase 4b: la de la encuesta, para su envío por WhatsApp.
        services.AddScoped<ISupportSurveyTemplateReadiness, SupportSurveyTemplateReadiness>();
        // Mayorista: la del aviso de invitación de distribuidor, para las conexiones que Mayorista ofrece y el envío del aviso.
        services.AddScoped<IWholesaleInvitationNoticeReadiness, WholesaleInvitationNoticeTemplateReadiness>();
        // Support task notices: the readiness of the assignment notice template (the escalation worker and /settings/support read it).
        services.AddScoped<ITaskNoticeTemplateReadiness, TaskNoticeTemplateReadiness>();
        // HR birthday notices: the readiness of the birthday notice template (the delivery worker reads it).
        services.AddScoped<IHrBirthdayNoticeTemplateReadiness, HrBirthdayNoticeTemplateReadiness>();
        // Agenda: la del recordatorio de cita, para su envío.
        services.AddScoped<IAppointmentReminderReadiness, AppointmentReminderTemplateReadiness>();
        // §8.6: la copia de medios entrantes a R2 (por IMessagingMediaStore) y su lectura para servirlos.
        services.AddScoped<IMediaReads, MediaReads>();
        services.AddScoped<MediaTransfer>();
        services.AddScoped<MediaCopyProcessor>();
        services.AddHostedService<MediaCopyWorker>();
        // Spec 2026-10-11 §6.3: el worker de campañas. El cubo de ritmo es un singleton (el estado es del proceso); el despachador y su
        // persistencia, scoped. TimeProvider.System sólo si nadie registró otro.
        services.TryAddSingleton(TimeProvider.System);
        // Decisión del owner 2026-10-12 (P3 y P5): el límite de envío es un cubo por conexión en Postgres, compartido por las réplicas.
        services.AddScoped<IConnectionSendBudget, ConnectionSendBudget>();
        services.AddScoped<ICampaignDispatchStore, CampaignDispatchStore>();
        services.AddScoped<CampaignDispatcher>();
        services.AddHostedService<CampaignDispatchWorker>();
        // Spec 2026-11-09 «Worker y ejecución»: el worker de mensajes programados. El SQL del reclamo y del cierre, el despachador
        // (recuperación y purga) y el ejecutor, scoped: un scope por fila.
        services.AddScoped<IScheduledMessageStore, ScheduledMessageStore>();
        services.AddScoped<ScheduledMessageDispatcher>();
        services.AddScoped<ScheduledMessageExecutor>();
        services.AddHostedService<ScheduledMessageWorker>();
        // Spec 2026-10-29: el evento de coexistencia crea la importación de historial Pending. El procesador es singleton (el estado es del proceso).
        services.AddSingleton<Coexistence.CoexistenceEventsProcessor>();
        services.AddHostedService<Coexistence.CoexistenceEventsWorker>();
        // Spec 2026-11-10 (borrar clientes) A-9: borra de R2 los adjuntos que dejó un cliente borrado. Singleton: el estado es del proceso.
        services.AddSingleton<CustomerDeletion.CustomerMediaPurgeProcessor>();
        services.AddSingleton<CustomerDeletion.ICustomerMediaPurgeProcessor>(provider => provider.GetRequiredService<CustomerDeletion.CustomerMediaPurgeProcessor>());
        services.AddHostedService<CustomerDeletion.CustomerMediaPurgeWorker>();
        // Spec 2026-12-09 §2.3: lo que Messaging guarda de una empresa que se elimina, con sus medios de R2.
        services.AddScoped<BuildingBlocks.Application.ITenantDataPurger, MessagingTenantDataPurger>();
        // Spec 2026-10-29: el worker que le pide a Meta los contactos y el historial de cada importación Pending.
        services.TryAddSingleton(Coexistence.HistorySyncRequestSchedule.Default);
        services.AddSingleton<Coexistence.HistorySyncRequestProcessor>();
        services.AddHostedService<Coexistence.HistorySyncRequestWorker>();

        // Spec 2026-10-09 §9. Meta:App se valida en Integrations (P1); acá sólo se bindea lo que se usa.
        services.AddOptions<MessagingMetaOptions>().Bind(configuration.GetSection(MessagingMetaOptions.SectionName));
        // Spec 2026-10-14 §9: Meta:Instagram se valida en Integrations; acá sólo el secreto del webhook y la versión.
        services.AddOptions<MessagingInstagramOptions>().Bind(configuration.GetSection(MessagingInstagramOptions.SectionName));
        services.AddOptions<MessagingWebhookOptions>()
            .Bind(configuration.GetSection(MessagingWebhookOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MessagingWebhookOptions>, MessagingWebhookOptionsValidator>();
        services.AddOptions<MessagingCampaignOptions>()
            .Bind(configuration.GetSection(MessagingCampaignOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MessagingCampaignOptions>, MessagingCampaignOptionsValidator>();
        services.AddOptions<MessagingMarketingOptOutOptions>().Bind(configuration.GetSection(MessagingMarketingOptOutOptions.SectionName));
        services.AddSingleton<MarketingOptOutButtons>();
        services.AddOptions<MessagingWorkerOptions>().Bind(configuration.GetSection(MessagingWorkerOptions.SectionName));
        services.AddOptions<MessagingAutomationOptions>().Bind(configuration.GetSection(MessagingAutomationOptions.Section));
        services.AddOptions<MessagingSearchOptions>().Bind(configuration.GetSection(MessagingSearchOptions.SectionName));

        return services;
    }
}
