using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Messaging.Domain;
using NpgsqlTypes;

namespace Modules.Messaging.Infrastructure.Persistence;

/// <summary>
/// Esquema <c>messaging</c> (spec 2026-10-09 §7): <c>conversations</c> (agregado), <c>messages</c>,
/// <c>message_media</c> y <c>webhook_deliveries</c> (filas de lectura; se escriben por SQL). Proyecta
/// <c>audit.entries</c> como Integrations (ExcludeFromMigrations). Lo que EF no modela —extensiones, la
/// configuración de búsqueda y el fillfactor— va en SQL dentro de <c>InitialMessaging</c>.
/// </summary>
public sealed class MessagingDbContext(DbContextOptions<MessagingDbContext> options) : DbContext(options)
{
    public const string Schema = "messaging";

    public const string DirectionCheck = "direction IN (1, 2, 3)";
    /// <summary>Spec 2026-10-14 D-I4: 14 es <c>Share</c>.</summary>
    public const string KindCheck = "kind BETWEEN 1 AND 14";

    /// <summary>Spec 2026-10-14 decisión 4.</summary>
    public const string ChannelCheck = "channel IN ('WhatsApp','Instagram')";
    public const string StatusCheck = "status BETWEEN 1 AND 4";

    /// <summary>Spec 2026-10-10 §7.1: un evento es System y Event a la vez, nunca uno sin el otro.</summary>
    public const string SystemIsEventCheck = "(direction = 3) = (kind = 13)";

    /// <summary>§7.1: un evento no fue a WhatsApp (sin wamid), no tiene clientId, está Delivered (D-A5) y lleva su detalle.</summary>
    public const string EventShapeCheck = "direction <> 3 OR (wamid IS NULL AND client_id IS NULL AND status = 2 AND details IS NOT NULL)";

    public const string IdentityCheck = "user_id IS NOT NULL OR wa_id IS NOT NULL";
    public const string AssignmentCheck = "(assigned_member_id IS NULL) = (assigned_at IS NULL)";

    // Spec 2026-10-21 §4.1: la automatización de la conversación (asistente), seis CHECK con los nombres del spec.
    public const string AutomationStatusCheck = "automation_status IN ('None','Active','Paused')";

    /// <summary>Pausada si y sólo si tiene cuándo y por qué se pausó.</summary>
    public const string AutomationPauseCheck = "(automation_status = 'Paused') = (automation_paused_at IS NOT NULL AND automation_pause_reason IS NOT NULL)";

    public const string AutomationStartedCheck = "(automation_status = 'None') = (automation_started_at IS NULL)";
    public const string AutomationReasonCheck = "automation_pause_reason IS NULL OR automation_pause_reason IN ('AdvisorTook','AdvisorReplied','AdvisorTransferred','Manual','Handoff')";

    /// <summary>I-1: nunca activa con asesor.</summary>
    public const string AutomationAssignmentCheck = "automation_status <> 'Active' OR assigned_member_id IS NULL";

    /// <summary>I-2 (D-A5): una resuelta no la atiende nadie. Sólo <c>Resolve()</c> lo garantiza en el código; el CHECK es la red.</summary>
    public const string AutomationResolvedCheck = "status <> 'Resolved' OR automation_status = 'None'";

    /// <summary>Spec 2026-10-29 §4.4 (reemplaza <c>CK_conversations_automation_chatbot</c>): un asistente en curso (o pausado) siempre sabe qué
    /// bot es, y es uno solo: un chatbot o un agente de IA.</summary>
    public const string AutomationBotCheck =
        "automation_status = 'None' "
        + "OR (automation_bot_kind = 1 AND automation_chatbot_id IS NOT NULL AND automation_agent_id IS NULL) "
        + "OR (automation_bot_kind = 2 AND automation_agent_id IS NOT NULL AND automation_chatbot_id IS NULL)";

    /// <summary>Spec 2026-11-17 (agente IA en chatbots) §5.3: una delegación viva sólo con el asistente activo y en manos de un agente. Toda
    /// transición que saca la conversación de <c>Active</c> tiene que limpiarla (<c>Conversation.LeaveDelegation</c> y la autoasignación por
    /// SQL), o este CHECK la rechaza.</summary>
    public const string DelegationCheck =
        "automation_delegation_id IS NULL OR (automation_status = 'Active' AND automation_bot_kind = 2)";

    /// <summary>Spec 2026-11-17 §5.3: un resultado si y sólo si se devolvió.</summary>
    public const string BotDelegationResultCheck = "(status = 'Returned') = (result IS NOT NULL)";

    /// <summary>Spec 2026-11-17 §5.3: las filas de la delegación (al agente y de vuelta al chatbot) llevan su delegación; las demás no.</summary>
    public const string AutomationInboxDelegationCheck = "(kind IN ('Delegated','AgentReturned')) = (delegation_id IS NOT NULL)";

    /// <summary>Spec 2026-10-26 §3.1: el bloqueo son tres columnas que se escriben y se borran juntas.</summary>
    public const string BlockCheck =
        "(blocked_at IS NULL AND blocked_by_member_id IS NULL AND blocked_wa_id IS NULL) OR (blocked_at IS NOT NULL AND blocked_by_member_id IS NOT NULL AND blocked_wa_id IS NOT NULL)";

    /// <summary>Spec 2026-10-29 §4.4: el 3 es un agente de IA.</summary>
    public const string SentByKindCheck = "sent_by_kind IN (1,2,3,4)";

    /// <summary>El autor es chatbot si y sólo si hay chatbot.</summary>
    public const string SentByChatbotCheck = "(sent_by_kind = 2) = (sent_by_chatbot_id IS NOT NULL)";

    /// <summary>Spec 2026-10-29 §4.4: el autor es un agente si y sólo si hay agente.</summary>
    public const string SentByAgentCheck = "(sent_by_kind = 3) = (sent_by_agent_id IS NOT NULL)";

    /// <summary>Sólo un mensaje de un miembro lleva miembro: el del chatbot, el del agente y el de una clave de API no.</summary>
    public const string SentByOneCheck = "sent_by_kind = 1 OR sent_by_member_id IS NULL";

    /// <summary>Spec 2026-10-30 §4.4: el autor es una clave si y sólo si hay clave, y el id y el nombre se escriben juntos.</summary>
    public const string SentByApiKeyCheck =
        "(sent_by_kind = 4) = (sent_by_api_key_id IS NOT NULL) AND (sent_by_api_key_id IS NULL) = (sent_by_api_key_name IS NULL)";

    /// <summary>Spec 2026-10-30 §4.4: un <c>clientId</c> de clave de API sale una sola vez por tenant, en cualquier conversación.</summary>
    public const string ApiClientIndex = "IX_messages_tenant_api_client";

    /// <summary>Spec 2026-12-03 D-1: el hilo por hora de llegada, para el reporte de mensajería.</summary>
    public const string ConversationCreatedIndex = "IX_messages_conversation_created";

    /// <summary>§7.3: calificada con esquema para no depender del search_path de quien inserte.</summary>
    public const string SearchVectorSql = "to_tsvector('messaging.es_unaccent', coalesce(text, '') || ' ' || coalesce(caption, ''))";

    /// <summary>Spec 2026-10-12 §3.4: <c>MessagingUnitOfWork</c> discrimina por este nombre para responder <c>shortcut_taken</c>.</summary>
    public const string QuickReplyShortcutIndex = "IX_quick_replies_tenant_shortcut";

    /// <summary>Spec 2026-11-17 §5.3 y revisión de la rama, hallazgo 3: una sola delegación viva por conversación. <c>MessagingSaveChanges</c>
    /// discrimina por este nombre para responder <c>messaging.automation.delegation_live_exists</c>.</summary>
    public const string BotDelegationLiveIndex = "IX_bot_delegations_live";

    /// <summary>Spec 2026-10-29: el mismo tope que <c>QuickReplyOrder.MaxItems</c> (500).</summary>
    public const string QuickReplyOrderCapCheck = "cardinality(quick_reply_ids) <= 500";

    /// <summary>Spec 2026-10-15 §3.1: único por <c>(tenant_id, lower(name)) WHERE deleted_at IS NULL</c>. Va en la migración con SQL —EF
    /// no modela índices por expresión— y <c>MessagingUnitOfWork</c> lo traduce por este nombre a 409 <c>name_taken</c>.</summary>
    public const string ResolutionReasonNameIndex = "IX_resolution_reasons_tenant_name";

    /// <summary>Spec 2026-10-21 §5.1: único por <c>(tenant_id, lower(name))</c>. Va en la migración con SQL —EF no modela índices por
    /// expresión— y <c>MessagingUnitOfWork</c> lo traduce por este nombre a 409 <c>name_taken</c>.</summary>
    public const string BusinessHoursNameIndex = "IX_business_hours_tenant_name";

    /// <summary>Spec 2026-10-21 §5.1: a lo sumo un predeterminado por tenant (<c>(tenant_id) WHERE is_default</c>, también por SQL). La
    /// carrera entre dos «predeterminado» sale como 409 <c>default_conflict</c>.</summary>
    public const string BusinessHoursDefaultIndex = "IX_business_hours_tenant_default";

    /// <summary>Spec 2026-12-06 §2: único por <c>(tenant_id, lower(name))</c>. Va en la migración con SQL —EF no modela índices por
    /// expresión— y <c>MessagingSaveChanges</c> lo traduce por este nombre a 409 <c>messaging.team.name_taken</c>.</summary>
    public const string TeamNameIndex = "IX_teams_tenant_name";

    /// <summary>Spec 2026-12-06 §2: la PK <c>(team_id, member_id)</c>. La carrera entre dos guardados que agregan a la misma persona sale como
    /// <c>concurrency.conflict</c>.</summary>
    public const string TeamMembersPrimaryKey = "PK_team_members";

    /// <summary>La FK de <c>team_members</c> al equipo. Agregar personas a un equipo que otro pedido ya borró choca aquí antes que con el
    /// token de versión de <c>teams</c> (EF inserta antes de actualizar): sale como <c>concurrency.conflict</c>, no como 500.</summary>
    public const string TeamMembersTeamForeignKey = "FK_team_members_team";

    /// <summary>Spec 2026-10-21 D-H10: la PK de <c>connection_business_hours</c> (una conexión, un horario). La carrera entre dos asignaciones de la
    /// misma conexión sale como <c>concurrency.conflict</c>.</summary>
    public const string ConnectionBusinessHoursPrimaryKey = "PK_connection_business_hours";

    /// <summary>Spec 2026-12-11: la FK RESTRICT de <c>connection_business_hours</c> al horario. Borrar el horario con una asignación responde
    /// <c>23001</c> (<c>messaging.business_hours.in_use</c>); asignar a un horario ya borrado responde <c>23503</c> (<c>concurrency.conflict</c>).</summary>
    public const string ConnectionBusinessHoursScheduleForeignKey = "FK_connection_business_hours_schedule";

    /// <summary>Spec 2026-10-21 D-H9: sin país no hay festivos automáticos; hoy el único país es Colombia (<c>CO</c>).</summary>
    public const string BusinessHoursCountryCheck = "holiday_country IS NULL OR holiday_country IN ('CO')";

    /// <summary>La forma guardada de las franjas: <c>[{"day":1,"ranges":[{"from":480,"to":1080}]}]</c> y
    /// <c>[{"date":"2026-11-02","ranges":[]}]</c> (camelCase; <c>DateOnly</c> como <c>yyyy-MM-dd</c>).</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Spec 2026-10-14 §4.1: los dos únicos del espejo. La unidad de trabajo los traduce por nombre.</summary>
    public const string MessageTemplateMetaIdIndex = "UX_message_templates_meta_id";

    public const string MessageTemplateNameLanguageIndex = "UX_message_templates_name_language";

    /// <summary>Spec 2026-11-17 (fix round 2 del bloque C): una imagen de encabezado pertenece a una sola plantilla. Parcial sobre
    /// <c>header_image_file_id IS NOT NULL</c>. Dos creaciones con el mismo archivo a la vez: la que pierde choca acá, el guardado lo traduce
    /// a <c>header_image_rejected</c> y su compensación ve la fila de la ganadora y no libera la imagen.</summary>
    public const string MessageTemplateHeaderImageIndex = "UX_message_templates_header_image";

    /// <summary>Spec 2026-11-20: un archivo retirado lo es una sola vez en todo el sistema.</summary>
    public const string MessageTemplateRetiredHeaderImageFileIndex = "UX_message_template_retired_header_images_file";

    /// <summary>Fix de la Task 8 (spec 2026-10-14 §4.5): una sola <c>Quotation</c> por conexión. Parcial sobre <c>kind = 'Quotation'</c>,
    /// que se guarda como texto (<c>CK_message_templates_kind</c>). Dos primeros aprovisionamientos a la vez chocan acá y la unidad de
    /// trabajo lo traduce por nombre a <c>quotation_exists</c>.</summary>
    public const string MessageTemplateQuotationIndex = "UX_message_templates_quotation";

    /// <summary>Cobros recurrentes §5: una plantilla por tipo de aviso de cobro en cada conexión; el guardado lo traduce a
    /// <c>billing_exists</c>.</summary>
    public const string MessageTemplateBillingIndex = "UX_message_templates_billing";

    /// <summary>Spec 2026-11-09 D1: una fila <c>Order</c> por conexión.</summary>
    public const string MessageTemplateOrderIndex = "UX_message_templates_order";

    /// <summary>Spec 2026-11-21: una fila <c>Invoice</c> por conexión.</summary>
    public const string MessageTemplateInvoiceIndex = "UX_message_templates_invoice";

    /// <summary>Soporte fase 2: una fila <c>SupportReply</c> por conexión.</summary>
    public const string MessageTemplateSupportReplyIndex = "UX_message_templates_support_reply";

    /// <summary>Soporte fase 4b: una fila <c>SupportFormalReply</c> por conexión.</summary>
    public const string MessageTemplateSupportFormalReplyIndex = "UX_message_templates_support_formal_reply";

    /// <summary>Soporte fase 4b: una fila <c>SupportSurvey</c> por conexión.</summary>
    public const string MessageTemplateSupportSurveyIndex = "UX_message_templates_support_survey";

    /// <summary>HR birthday notices: one <c>HrBirthdayNotice</c> row per connection.</summary>
    public const string MessageTemplateHrBirthdayNoticeIndex = "UX_message_templates_hr_birthday_notice";

    /// <summary>Support task notices: one <c>TaskNotice</c> row per connection.</summary>
    public const string MessageTemplateTaskNoticeIndex = "UX_message_templates_task_notice";

    /// <summary>Mayorista: una fila <c>WholesaleInvitationNotice</c> por conexión.</summary>
    public const string MessageTemplateWholesaleInvitationNoticeIndex = "UX_message_templates_wholesale_invitation_notice";

    /// <summary>Agenda: una fila <c>AppointmentReminder</c> por conexión.</summary>
    public const string MessageTemplateAppointmentReminderIndex = "UX_message_templates_appointment_reminder";

    /// <summary>El PK de <c>template_mirror_syncs</c> (el nombre por defecto de EF, el de la migración <c>AddMessageTemplates</c>): dos
    /// primeros llenados de la misma conexión chocan acá y la unidad de trabajo lo traduce a <c>concurrency.conflict</c>.</summary>
    public const string TemplateMirrorSyncPrimaryKey = "PK_template_mirror_syncs";

    /// <summary>Spec 2026-11-09 «Modelo de datos»: a lo sumo un programado activo (<c>Scheduled</c>, <c>Sending</c> o <c>Failed</c>) por
    /// conversación. <c>MessagingSaveChanges</c> lo traduce por nombre a <c>scheduled.already_exists</c>.</summary>
    public const string ScheduledActiveConversationIndex = "UX_scheduled_messages_active_conversation";

    /// <summary>Un <c>clientId</c> sale una sola vez por conversación: el reintento del mismo POST choca acá y el handler relee la fila.</summary>
    public const string ScheduledConversationClientIndex = "UX_scheduled_messages_conversation_client";

    /// <summary>El worker barre sólo los <c>Scheduled</c> que ya vencieron.</summary>
    public const string ScheduledDueIndex = "IX_scheduled_messages_due";

    public DbSet<Conversation> Conversations => Set<Conversation>();

    internal DbSet<MessageRecord> Messages => Set<MessageRecord>();

    internal DbSet<MessageMediaRecord> Media => Set<MessageMediaRecord>();

    internal DbSet<WebhookDeliveryRecord> Deliveries => Set<WebhookDeliveryRecord>();

    /// <summary>Spec 2026-10-11 §6.1: el agregado de la campaña.</summary>
    public DbSet<Campaign> Campaigns => Set<Campaign>();

    internal DbSet<CampaignRecipientRecord> CampaignRecipients => Set<CampaignRecipientRecord>();

    /// <summary>Spec 2026-10-12 §3.1: el agregado de la respuesta rápida.</summary>
    public DbSet<QuickReply> QuickReplies => Set<QuickReply>();

    /// <summary>Spec 2026-11-09: los mensajes programados.</summary>
    public DbSet<ScheduledMessage> ScheduledMessages => Set<ScheduledMessage>();

    /// <summary>Spec 2026-10-29: el orden personal de las respuestas rápidas.</summary>
    internal DbSet<QuickReplyOrderRecord> QuickReplyOrders => Set<QuickReplyOrderRecord>();

    /// <summary>Spec 2026-10-15 §3.1: el catálogo de motivos de resolución.</summary>
    public DbSet<ResolutionReason> ResolutionReasons => Set<ResolutionReason>();

    /// <summary>Spec 2026-10-21 §5.1: los horarios de atención del tenant.</summary>
    public DbSet<BusinessHoursSchedule> BusinessHours => Set<BusinessHoursSchedule>();

    /// <summary>Spec 2026-12-06 §2: los equipos de la bandeja.</summary>
    public DbSet<Team> Teams => Set<Team>();

    /// <summary>Spec 2026-12-06 §2: quién pertenece a cada equipo.</summary>
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    /// <summary>Spec 2026-10-21 §5.1: qué horario atiende cada conexión.</summary>
    public DbSet<ConnectionBusinessHours> ConnectionBusinessHours => Set<ConnectionBusinessHours>();

    /// <summary>Spec 2026-10-14 §4.1: el espejo de plantillas.</summary>
    public DbSet<MessageTemplate> MessageTemplates => Set<MessageTemplate>();

    public DbSet<MessageTemplateRetiredHeaderImage> MessageTemplateRetiredHeaderImages => Set<MessageTemplateRetiredHeaderImage>();

    internal DbSet<TemplateMirrorSyncRecord> TemplateMirrorSyncs => Set<TemplateMirrorSyncRecord>();

    /// <summary>Spec 2026-10-21 §4.2: la cola del motor de chatbots.</summary>
    internal DbSet<AutomationInboxRecord> AutomationInbox => Set<AutomationInboxRecord>();

    /// <summary>Spec 2026-11-17 (agente IA en chatbots) §5.3.</summary>
    public DbSet<BotDelegation> BotDelegations => Set<BotDelegation>();

    /// <summary>Spec 2026-10-29 §4.3: quién atiende cada conexión, chatbot o agente.</summary>
    internal DbSet<ConnectionBotRecord> ConnectionBots => Set<ConnectionBotRecord>();

    /// <summary>Spec 2026-10-29: la importación del historial por coexistencia, una por conexión.</summary>
    public DbSet<HistorySync> HistorySyncs => Set<HistorySync>();

    internal DbSet<MessagingInboxMessage> InboxMessages => Set<MessagingInboxMessage>();

    internal DbSet<MessagingOutboxRecord> OutboxMessages => Set<MessagingOutboxRecord>();

    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureConversation(modelBuilder);
        ConfigureMessage(modelBuilder);
        ConfigureMedia(modelBuilder);
        ConfigureDelivery(modelBuilder);
        ConfigureSendBudget(modelBuilder);
        ConfigureCampaign(modelBuilder);
        ConfigureCampaignRecipient(modelBuilder);
        ConfigureScheduledMessage(modelBuilder);
        ConfigureQuickReply(modelBuilder);
        ConfigureQuickReplyOrder(modelBuilder);
        ConfigureResolutionReason(modelBuilder);
        ConfigureBusinessHours(modelBuilder);
        ConfigureTeams(modelBuilder);
        ConfigureAutomationInbox(modelBuilder);
        ConfigureBotDelegation(modelBuilder);
        ConfigureConnectionBots(modelBuilder);
        ConfigureMessageTemplate(modelBuilder);
        ConfigureMessageTemplateRetiredHeaderImage(modelBuilder);
        ConfigureTemplateMirrorSync(modelBuilder);
        ConfigureHistorySync(modelBuilder);
        ConfigureInbox(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
    }

    private static void ConfigureConversation(ModelBuilder modelBuilder)
    {
        var conversation = modelBuilder.Entity<Conversation>();
        conversation.ToTable("conversations", Schema, table =>
        {
            table.HasCheckConstraint("CK_conversations_status", "status IN ('Open','Resolved')");
            table.HasCheckConstraint("CK_conversations_unread", "unread_count >= 0");
            table.HasCheckConstraint("CK_conversations_identity", IdentityCheck);
            table.HasCheckConstraint("CK_conversations_assignment", AssignmentCheck);
            table.HasCheckConstraint("CK_conversations_channel", ChannelCheck);
            table.HasCheckConstraint("CK_conversations_automation_status", AutomationStatusCheck);
            table.HasCheckConstraint("CK_conversations_automation_pause", AutomationPauseCheck);
            table.HasCheckConstraint("CK_conversations_automation_started", AutomationStartedCheck);
            table.HasCheckConstraint("CK_conversations_automation_reason", AutomationReasonCheck);
            table.HasCheckConstraint("CK_conversations_automation_assignment", AutomationAssignmentCheck);
            table.HasCheckConstraint("CK_conversations_automation_resolved", AutomationResolvedCheck);
            table.HasCheckConstraint("CK_conversations_automation_bot", AutomationBotCheck);
            table.HasCheckConstraint("CK_conversations_block", BlockCheck);
            table.HasCheckConstraint("CK_conversations_delegation", DelegationCheck);
        });
        conversation.HasKey(value => value.Id);
        conversation.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        conversation.Property(value => value.TenantId).HasColumnName("tenant_id");
        conversation.Property(value => value.ConnectionId).HasColumnName("connection_id");
        // Spec 2026-10-14 decisión 4: por nombre, con default para las filas que ya existían (todas de WhatsApp). El centinela hace
        // que EF escriba siempre la columna, también cuando vale WhatsApp (el 0 del enum).
        conversation.Property(value => value.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(16)
            .HasDefaultValue(ConversationChannel.WhatsApp).HasSentinel((ConversationChannel)(-1));
        conversation.Property(value => value.UserId).HasColumnName("user_id").HasMaxLength(Conversation.UserIdMaxLength);
        conversation.Property(value => value.WaId).HasColumnName("wa_id").HasMaxLength(Conversation.WaIdMaxLength);
        conversation.Property(value => value.Username).HasColumnName("username").HasMaxLength(Conversation.UsernameMaxLength);
        conversation.Property(value => value.ParentUserId).HasColumnName("parent_user_id").HasMaxLength(Conversation.UserIdMaxLength);
        conversation.Property(value => value.CustomerId).HasColumnName("customer_id");
        conversation.Property(value => value.AssignedMemberId).HasColumnName("assigned_member_id");
        conversation.Property(value => value.AssignedAt).HasColumnName("assigned_at");
        conversation.Property(value => value.ProfileName).HasColumnName("profile_name").HasMaxLength(Conversation.ProfileNameMaxLength);
        conversation.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        conversation.Property(value => value.UnreadCount).HasColumnName("unread_count").HasDefaultValue(0);
        conversation.Property(value => value.LastInboundAt).HasColumnName("last_inbound_at");
        conversation.Property(value => value.LastInboundWamid).HasColumnName("last_inbound_wamid");
        conversation.Property(value => value.LastActivityAt).HasColumnName("last_activity_at");
        conversation.Property(value => value.LastMessageId).HasColumnName("last_message_id");
        conversation.Property(value => value.LastMessageDirection).HasColumnName("last_message_direction")
            .HasConversion(value => value == null ? (short?)null : MessageColumnCodes.ToCode(value.Value), code => code == null ? null : MessageColumnCodes.ToDirection(code.Value));
        conversation.Property(value => value.LastMessageKind).HasColumnName("last_message_kind")
            .HasConversion(value => value == null ? (short?)null : MessageColumnCodes.ToCode(value.Value), code => code == null ? null : MessageColumnCodes.ToKind(code.Value));
        conversation.Property(value => value.LastMessagePreview).HasColumnName("last_message_preview").HasMaxLength(Conversation.PreviewMaxLength);
        conversation.Property(value => value.LastMessageStatus).HasColumnName("last_message_status")
            .HasConversion(value => value == null ? (short?)null : MessageColumnCodes.ToCode(value.Value), code => code == null ? null : MessageColumnCodes.ToStatus(code.Value));
        conversation.Property(value => value.LastMessageAt).HasColumnName("last_message_at");
        conversation.Property(value => value.CreatedAt).HasColumnName("created_at");
        conversation.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        conversation.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        // Spec 2026-10-15 §3.1: el motivo vigente. RESTRICT porque una fila de motivo nunca se borra (D-R5: archivar es deleted_at).
        conversation.Property(value => value.ResolutionReasonId).HasColumnName("resolution_reason_id");
        conversation.HasOne<ResolutionReason>().WithMany().HasForeignKey(value => value.ResolutionReasonId)
            .HasConstraintName("FK_conversations_resolution_reasons").OnDelete(DeleteBehavior.Restrict);
        // Spec 2026-10-21 §4.1: como channel, con default y centinela para que EF escriba siempre la columna (None es el 0 del enum).
        // automation_paused_by_member_id es una referencia blanda a la membresía; NULL = lo pausó el sistema.
        conversation.Property(value => value.AutomationStatus).HasColumnName("automation_status").HasConversion<string>().HasMaxLength(16)
            .HasDefaultValue(ConversationAutomationStatus.None).HasSentinel((ConversationAutomationStatus)(-1));
        conversation.Property(value => value.AutomationStartedAt).HasColumnName("automation_started_at");
        conversation.Property(value => value.AutomationPausedAt).HasColumnName("automation_paused_at");
        conversation.Property(value => value.AutomationPausedByMemberId).HasColumnName("automation_paused_by_member_id");
        conversation.Property(value => value.AutomationPauseReason).HasColumnName("automation_pause_reason").HasConversion<string>().HasMaxLength(32);
        conversation.Property(value => value.AutomationChatbotId).HasColumnName("automation_chatbot_id");
        // Spec 2026-10-29 §4.4: smallint con los valores de BotKind (1 Chatbot, 2 Agent); el agente es referencia blanda a Ai.
        conversation.Property(value => value.AutomationBotKind).HasColumnName("automation_bot_kind").HasColumnType("smallint")
            .HasConversion<short?>();
        conversation.Property(value => value.AutomationAgentId).HasColumnName("automation_agent_id");
        conversation.Property(value => value.AutomationStep).HasColumnName("automation_step").HasMaxLength(120);
        conversation.Property(value => value.AutomationResumedAt).HasColumnName("automation_resumed_at");
        // Spec 2026-10-26 §3.1: el bloqueo del contacto. blocked_by_member_id es referencia blanda a la membresía (sin FK, como
        // automation_paused_by_member_id); blocked_wa_id congela el número bloqueado, y los tres viajan juntos (CK_conversations_block).
        conversation.Property(value => value.BlockedAt).HasColumnName("blocked_at");
        conversation.Property(value => value.BlockedByMemberId).HasColumnName("blocked_by_member_id");
        conversation.Property(value => value.BlockedWaId).HasColumnName("blocked_wa_id").HasMaxLength(Conversation.WaIdMaxLength);
        // Spec 2026-10-29: lo escribe la importación del historial por SQL. En un bool el centinela no puede ser otro valor que
        // false, que es el mismo default de la base: EF omite la columna sólo cuando vale false, y la base pone false.
        conversation.Property(value => value.HistoryManaged).HasColumnName("history_managed").HasDefaultValue(false).HasSentinel(false);
        // Decisión del owner del 2026-10-30: la marca durable de lo importado (history_managed se apaga; ésta no). Mismo criterio de
        // centinela que history_managed.
        conversation.Property(value => value.Imported).HasColumnName("imported").HasDefaultValue(false).HasSentinel(false);
        conversation.Property(value => value.StartedByEcho).HasColumnName("started_by_echo").HasDefaultValue(false).HasSentinel(false);
        conversation.Ignore(value => value.CustomerWindowExpiresAt);
        // Spec 2026-11-17 §5.3: referencia a messaging.bot_delegations, sin FK como el resto de referencias del asistente (borrar una
        // conversación borra sus delegaciones a mano, CustomerDeletionReferences).
        conversation.Property(value => value.AutomationDelegationId).HasColumnName("automation_delegation_id");

        // Todos con el overload con nombre: sin nombre en HasIndex, EF funde los que tienen las mismas columnas
        // y el segundo pisa el filtro del primero.
        // Spec 2026-10-10 §7.1: la clave nueva (blanco del ON CONFLICT de la ingesta) y la vieja, sólo entre filas sin BSUID.
        conversation.HasIndex(value => new { value.ConnectionId, value.UserId }, "IX_conversations_connection_user")
            .IsUnique().HasFilter("user_id IS NOT NULL");
        conversation.HasIndex(value => new { value.ConnectionId, value.WaId }, "IX_conversations_connection_wa_legacy")
            .IsUnique().HasFilter("user_id IS NULL");
        conversation.HasIndex(value => new { value.TenantId, value.CreatedAt }, "IX_conversations_tenant_created");
        conversation.HasIndex(value => new { value.TenantId, value.Status, value.LastActivityAt, value.Id }, "IX_conversations_tenant_status_activity")
            .IsDescending(false, false, true, true);
        // Pestaña «Mías» y counts.mine; pestaña «Sin asignar» y counts.unassigned.
        conversation.HasIndex(value => new { value.TenantId, value.AssignedMemberId, value.Status, value.LastActivityAt, value.Id }, "IX_conversations_tenant_assignee_status_activity")
            .IsDescending(false, false, false, true, true).HasFilter("assigned_member_id IS NOT NULL");
        conversation.HasIndex(value => new { value.TenantId, value.Status, value.LastActivityAt, value.Id }, "IX_conversations_tenant_unassigned_status_activity")
            .IsDescending(false, false, true, true).HasFilter("assigned_member_id IS NULL");
        // §8.2: la herencia del asignado — la conversación más reciente del cliente.
        conversation.HasIndex(value => new { value.TenantId, value.CustomerId, value.LastActivityAt }, "IX_conversations_tenant_customer_activity")
            .IsDescending(false, false, true).HasFilter("customer_id IS NOT NULL");
        conversation.HasIndex(value => value.TenantId, "IX_conversations_tenant_open").HasFilter("status = 'Open'");
        // MessagingReportSource: la sesión de una importada sale de su primer entrante en vivo; parcial porque la mayoría no es importada.
        conversation.HasIndex(value => value.TenantId, "IX_conversations_tenant_imported").HasFilter("imported");
        conversation.HasIndex(value => value.TenantId, "IX_conversations_tenant_unread")
            .HasFilter("unread_count > 0").IncludeProperties(value => value.UnreadCount);
        conversation.HasIndex(value => value.ProfileName, "IX_conversations_profile_name_trgm")
            .HasMethod("gin").HasOperators("gin_trgm_ops");
        conversation.HasIndex(value => value.WaId, "IX_conversations_wa_id_trgm")
            .HasMethod("gin").HasOperators("gin_trgm_ops");
        conversation.HasIndex(value => value.Username, "IX_conversations_username_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
        // Spec 2026-10-21 §4.1: la pestaña y el contador de automatizadas; parcial porque la mayoría no tiene asistente.
        conversation.HasIndex(value => new { value.TenantId, value.AutomationStatus, value.LastActivityAt }, "IX_conversations_tenant_automation_activity")
            .IsDescending(false, false, true).HasFilter("automation_status <> 'None'");
        // Spec 2026-10-14 §5.2: el filtro por canal de la lista, con la misma forma que el índice de la lista.
        conversation.HasIndex(value => new { value.TenantId, value.Channel, value.Status, value.LastActivityAt, value.Id }, "IX_conversations_tenant_channel_status_activity")
            .IsDescending(false, false, false, true, true);
    }

    private static void ConfigureMessage(ModelBuilder modelBuilder)
    {
        var message = modelBuilder.Entity<MessageRecord>();
        message.ToTable("messages", Schema, table =>
        {
            table.HasCheckConstraint("CK_messages_direction", DirectionCheck);
            table.HasCheckConstraint("CK_messages_kind", KindCheck);
            table.HasCheckConstraint("CK_messages_status", StatusCheck);
            table.HasCheckConstraint("CK_messages_inbound_not_failed", "direction = 2 OR status <> 4");
            table.HasCheckConstraint("CK_messages_system_is_event", SystemIsEventCheck);
            table.HasCheckConstraint("CK_messages_event_shape", EventShapeCheck);
            table.HasCheckConstraint("CK_messages_sent_by_kind", SentByKindCheck);
            table.HasCheckConstraint("CK_messages_sent_by_chatbot", SentByChatbotCheck);
            table.HasCheckConstraint("CK_messages_sent_by_agent", SentByAgentCheck);
            table.HasCheckConstraint("CK_messages_sent_by_one", SentByOneCheck);
            table.HasCheckConstraint("CK_messages_sent_by_api_key", SentByApiKeyCheck);
        });
        message.HasKey(value => value.Id);
        message.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        message.Property(value => value.ConversationId).HasColumnName("conversation_id");
        message.Property(value => value.TenantId).HasColumnName("tenant_id");
        message.Property(value => value.ConnectionId).HasColumnName("connection_id");
        message.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        message.Property(value => value.Direction).HasColumnName("direction").HasColumnType("smallint")
            .HasConversion(value => MessageColumnCodes.ToCode(value), code => MessageColumnCodes.ToDirection(code));
        message.Property(value => value.Kind).HasColumnName("kind").HasColumnType("smallint")
            .HasConversion(value => MessageColumnCodes.ToCode(value), code => MessageColumnCodes.ToKind(code));
        message.Property(value => value.Status).HasColumnName("status").HasColumnType("smallint")
            .HasConversion(value => MessageColumnCodes.ToCode(value), code => MessageColumnCodes.ToStatus(code));
        message.Property(value => value.Text).HasColumnName("text");
        message.Property(value => value.Caption).HasColumnName("caption").HasMaxLength(1024);
        message.Property(value => value.Details).HasColumnName("details").HasColumnType("jsonb");
        message.Property(value => value.Wamid).HasColumnName("wamid");
        message.Property(value => value.ClientId).HasColumnName("client_id");
        message.Property(value => value.SentByMemberId).HasColumnName("sent_by_member_id");
        message.Property(value => value.SentByKind).HasColumnName("sent_by_kind").HasColumnType("smallint").HasConversion<short>()
            .HasDefaultValue(MessageAuthorKind.Member).HasSentinel((MessageAuthorKind)0);
        message.Property(value => value.SentByChatbotId).HasColumnName("sent_by_chatbot_id");
        message.Property(value => value.SentByApiKeyId).HasColumnName("sent_by_api_key_id");
        message.Property(value => value.SentByApiKeyName).HasColumnName("sent_by_api_key_name").HasMaxLength(80);
        message.Property(value => value.SentByAgentId).HasColumnName("sent_by_agent_id");
        message.Property(value => value.ReplyToMessageId).HasColumnName("reply_to_message_id");
        message.Property(value => value.ReplyToWamid).HasColumnName("reply_to_wamid");
        message.Property(value => value.FailureCode).HasColumnName("failure_code");
        message.Property(value => value.FailureTitle).HasColumnName("failure_title");
        message.Property(value => value.CreatedAt).HasColumnName("created_at");
        // Decisión del owner del 2026-10-30: el mensaje llegó por la importación del historial; su created_at es la hora de la
        // importación, no la de llegada, y el reporte lo deja fuera de sesiones y respuestas (MessagingReportSource).
        message.Property(value => value.Imported).HasColumnName("imported").HasDefaultValue(false).HasSentinel(false);
        // Spec 2026-11-09 D8b: descartar un programado fallido quema el reintento de su mensaje Failed (mismo clientId).
        message.Property(value => value.RetryDisabled).HasColumnName("retry_disabled").HasDefaultValue(false).HasSentinel(false);
        // §7.3: generada y almacenada; EF la lee pero nunca la escribe.
        message.Property<NpgsqlTsVector>("SearchVector").HasColumnName("search_vector")
            .HasComputedColumnSql(SearchVectorSql, stored: true);
        message.HasOne<Conversation>().WithMany().HasForeignKey(value => value.ConversationId)
            .HasConstraintName("FK_messages_conversation").OnDelete(DeleteBehavior.Cascade);
        message.HasOne(value => value.Media).WithOne().HasForeignKey<MessageMediaRecord>(value => value.MessageId)
            .HasConstraintName("FK_message_media_message").OnDelete(DeleteBehavior.Cascade);

        message.HasIndex(value => new { value.ConversationId, value.OccurredAt, value.Id })
            .IsDescending(false, true, true).HasDatabaseName("IX_messages_thread");
        // Spec 2026-10-28: el reporte barre por tenant y fecha de llegada (created_at), no por conversación.
        message.HasIndex(value => new { value.TenantId, value.CreatedAt }, "IX_messages_tenant_created").IncludeProperties(value => new { value.ConversationId, value.Direction });
        message.HasIndex(value => new { value.TenantId, value.CreatedAt }, "IX_messages_events_reopened")
            .HasFilter("direction = 3 AND kind = 13");
        // Spec 2026-12-03 D-1: el reporte recorre cada hilo por created_at (fin de sesión, entrante de arranque, respuestas, primer mensaje);
        // IX_messages_thread ordena por occurred_at y obliga a leer el hilo entero. La migración lo crea CONCURRENTLY, con SQL a mano (D-2).
        message.HasIndex(value => new { value.ConversationId, value.CreatedAt }, ConversationCreatedIndex);
        message.HasIndex(value => new { value.ConnectionId, value.Wamid }).IsUnique()
            .HasDatabaseName("IX_messages_connection_wamid").HasFilter("wamid IS NOT NULL");
        message.HasIndex(value => new { value.ConversationId, value.ClientId }).IsUnique()
            .HasDatabaseName("IX_messages_conversation_client").HasFilter("client_id IS NOT NULL");
        message.HasIndex(value => new { value.TenantId, value.ClientId }).IsUnique()
            .HasDatabaseName(ApiClientIndex).HasFilter("sent_by_kind = 4");
        message.HasIndex(nameof(MessageRecord.TenantId), "SearchVector").HasDatabaseName("IX_messages_tenant_search").HasMethod("gin");
    }

    private static void ConfigureMedia(ModelBuilder modelBuilder)
    {
        var media = modelBuilder.Entity<MessageMediaRecord>();
        media.ToTable("message_media", Schema);
        media.HasKey(value => value.MessageId);
        media.Property(value => value.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        media.Property(value => value.MimeType).HasColumnName("mime_type").HasMaxLength(128);
        media.Property(value => value.FileName).HasColumnName("file_name").HasMaxLength(256);
        media.Property(value => value.MetaMediaId).HasColumnName("meta_media_id").HasMaxLength(64);
        media.Property(value => value.SizeBytes).HasColumnName("size_bytes");
        media.Property(value => value.Sha256).HasColumnName("sha256").HasMaxLength(64);
        media.Property(value => value.StorageKey).HasColumnName("storage_key").HasMaxLength(256);
        media.Property(value => value.StoredAt).HasColumnName("stored_at");
        media.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue(0);
        media.Property(value => value.NextAttemptAt).HasColumnName("next_attempt_at");
        media.Property(value => value.LastError).HasColumnName("last_error").HasMaxLength(256);
        // Spec 2026-10-14 §6.2: la URL pública (firmada, con vencimiento) del adjunto de Instagram; null en WhatsApp.
        media.Property(value => value.SourceUrl).HasColumnName("source_url");
        // Spec 2026-11-18: el archivo de un chatbot se referencia, no se copia.
        media.Property(value => value.StorageFileId).HasColumnName("storage_file_id");
        media.Property(value => value.PublicUrl).HasColumnName("public_url").HasMaxLength(2048);
        media.HasIndex(value => value.NextAttemptAt).HasDatabaseName("IX_message_media_pending").HasFilter("stored_at IS NULL");
        // Spec 2026-11-18, regla 2 del owner: Storage pregunta por estos ids a diario y al borrar un chatbot. Parcial: sólo las filas de bot.
        media.HasIndex(value => value.StorageFileId).HasDatabaseName("IX_message_media_storage_file").HasFilter("storage_file_id IS NOT NULL");
    }

    private static readonly ValueConverter<IReadOnlyList<Guid>, Guid[]> GuidListConverter = new(list => list.ToArray(), array => array);

    private static readonly ValueComparer<IReadOnlyList<Guid>> GuidListComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        list => list.Aggregate(0, (hash, id) => HashCode.Combine(hash, id)),
        list => list.ToArray());

    private static void ConfigureCampaign(ModelBuilder modelBuilder)
    {
        var campaign = modelBuilder.Entity<Campaign>();
        campaign.ToTable("campaigns", Schema, table =>
        {
            table.HasCheckConstraint("CK_campaigns_status", "status IN ('Draft','Scheduled','Sending','Completed','Cancelled','Failed')");
            table.HasCheckConstraint("CK_campaigns_customers_cap", "cardinality(audience_customer_ids) <= 500");
            table.HasCheckConstraint("CK_campaigns_audience", "cardinality(audience_tag_ids) + cardinality(audience_customer_ids) > 0");
        });
        campaign.HasKey(value => value.Id);
        campaign.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        campaign.Property(value => value.TenantId).HasColumnName("tenant_id");
        campaign.Property(value => value.ConnectionId).HasColumnName("connection_id");
        campaign.Property(value => value.Name).HasColumnName("name").HasMaxLength(Campaign.NameMaxLength);
        campaign.Property(value => value.TemplateName).HasColumnName("template_name").HasMaxLength(512);
        campaign.Property(value => value.TemplateLanguage).HasColumnName("template_language").HasMaxLength(16);
        campaign.Property(value => value.TemplateCategory).HasColumnName("template_category").HasMaxLength(32);
        campaign.Property(value => value.Parameters).HasColumnName("parameters").HasColumnType("jsonb")
            .HasConversion(CampaignParametersJson.Converter, CampaignParametersJson.Comparer);
        campaign.Property(value => value.AudienceTagIds).HasColumnName("audience_tag_ids").HasColumnType("uuid[]")
            .HasConversion(GuidListConverter, GuidListComparer);
        campaign.Property(value => value.AudienceCustomerIds).HasColumnName("audience_customer_ids").HasColumnType("uuid[]")
            .HasConversion(GuidListConverter, GuidListComparer);
        campaign.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        campaign.Property(value => value.FailureReason).HasColumnName("failure_reason").HasMaxLength(512);
        campaign.Property(value => value.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
        campaign.Property(value => value.ScheduledAt).HasColumnName("scheduled_at");
        campaign.Property(value => value.StartedAt).HasColumnName("started_at");
        campaign.Property(value => value.CompletedAt).HasColumnName("completed_at");
        campaign.Property(value => value.AudienceFrozenAt).HasColumnName("audience_frozen_at");
        campaign.Property(value => value.RetryCount).HasColumnName("retry_count").HasDefaultValue(0);
        campaign.Property(value => value.CreatedByMemberId).HasColumnName("created_by_member_id");
        campaign.Property(value => value.CreatedAt).HasColumnName("created_at");
        campaign.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        campaign.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        campaign.HasIndex(value => new { value.TenantId, value.CreatedAt }, "IX_campaigns_tenant_created").IsDescending(false, true);
        // El worker busca las programadas que ya vencieron y las que están enviándose; ninguna de las dos es la mayoría de la tabla.
        campaign.HasIndex(value => value.ScheduledAt, "IX_campaigns_scheduled").HasFilter("status = 'Scheduled'");
        campaign.HasIndex(value => value.Status, "IX_campaigns_sending").HasFilter("status = 'Sending'");
    }

    private static void ConfigureScheduledMessage(ModelBuilder modelBuilder)
    {
        var scheduled = modelBuilder.Entity<ScheduledMessage>();
        scheduled.ToTable("scheduled_messages", Schema, table =>
        {
            table.HasCheckConstraint("CK_scheduled_messages_status", "status IN ('Scheduled','Sending','Sent','Failed','Cancelled')");
            // La forma por tipo: un texto lleva texto y ningún adjunto; todo lo demás lleva adjunto. Partida en dos para que cada una
            // diga qué rompió.
            table.HasCheckConstraint("CK_scheduled_messages_text_shape", "kind <> 'Text' OR (text IS NOT NULL AND media_mime_type IS NULL)");
            table.HasCheckConstraint("CK_scheduled_messages_media_shape", "kind = 'Text' OR media_mime_type IS NOT NULL");
            table.HasCheckConstraint("CK_scheduled_messages_voice_note", "NOT is_voice_note OR kind = 'Audio'");
        });
        scheduled.HasKey(value => value.Id);
        scheduled.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        scheduled.Property(value => value.TenantId).HasColumnName("tenant_id");
        scheduled.Property(value => value.ConversationId).HasColumnName("conversation_id");
        scheduled.Property(value => value.ClientId).HasColumnName("client_id");
        scheduled.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        scheduled.Property(value => value.IsVoiceNote).HasColumnName("is_voice_note");
        scheduled.Property(value => value.Text).HasColumnName("text").HasMaxLength(4096);
        scheduled.Property(value => value.Caption).HasColumnName("caption").HasMaxLength(1024);
        scheduled.Property(value => value.MediaStorageKey).HasColumnName("media_storage_key").HasMaxLength(512);
        scheduled.Property(value => value.MediaMimeType).HasColumnName("media_mime_type").HasMaxLength(128);
        scheduled.Property(value => value.MediaFileName).HasColumnName("media_file_name").HasMaxLength(256);
        scheduled.Property(value => value.MediaSizeBytes).HasColumnName("media_size_bytes");
        scheduled.Property(value => value.MediaSha256).HasColumnName("media_sha256").HasMaxLength(64);
        scheduled.Property(value => value.ScheduledAt).HasColumnName("scheduled_at");
        scheduled.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        scheduled.Property(value => value.AuthorMemberId).HasColumnName("author_member_id");
        scheduled.Property(value => value.CreatedByMemberId).HasColumnName("created_by_member_id");
        scheduled.Property(value => value.CreatedAt).HasColumnName("created_at");
        scheduled.Property(value => value.UpdatedByMemberId).HasColumnName("updated_by_member_id");
        scheduled.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        scheduled.Property(value => value.CancelledByMemberId).HasColumnName("cancelled_by_member_id");
        scheduled.Property(value => value.CancelledAt).HasColumnName("cancelled_at");
        scheduled.Property(value => value.SentMessageId).HasColumnName("sent_message_id");
        scheduled.Property(value => value.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
        scheduled.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue(0);
        scheduled.Property(value => value.LockedUntil).HasColumnName("locked_until");
        scheduled.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        scheduled.Ignore(value => value.CanEdit);
        scheduled.Ignore(value => value.CanCancel);
        scheduled.Ignore(value => value.CanSendNow);
        scheduled.Ignore(value => value.CanRetry);
        scheduled.Ignore(value => value.CanDiscard);
        scheduled.Ignore(value => value.IsActive);
        scheduled.HasOne<Conversation>().WithMany().HasForeignKey(value => value.ConversationId)
            .HasConstraintName("FK_scheduled_messages_conversation").OnDelete(DeleteBehavior.Cascade);
        scheduled.HasIndex(value => value.ConversationId, ScheduledActiveConversationIndex).IsUnique()
            .HasFilter("status IN ('Scheduled','Sending','Failed')");
        scheduled.HasIndex(value => new { value.ConversationId, value.ClientId }, ScheduledConversationClientIndex).IsUnique();
        scheduled.HasIndex(value => value.ScheduledAt, ScheduledDueIndex).HasFilter("status = 'Scheduled'");
    }

    private static void ConfigureCampaignRecipient(ModelBuilder modelBuilder)
    {
        var recipient = modelBuilder.Entity<CampaignRecipientRecord>();
        recipient.ToTable("campaign_recipients", Schema, table =>
        {
            table.HasCheckConstraint("CK_campaign_recipients_status", "status IN ('Pending','Sending','Sent','Failed','Skipped')");
        });
        recipient.HasKey(value => value.Id);
        recipient.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        recipient.Property(value => value.CampaignId).HasColumnName("campaign_id");
        recipient.Property(value => value.TenantId).HasColumnName("tenant_id");
        recipient.Property(value => value.CustomerId).HasColumnName("customer_id");
        recipient.Property(value => value.CustomerName).HasColumnName("customer_name").HasMaxLength(256);
        recipient.Property(value => value.WaId).HasColumnName("wa_id").HasMaxLength(Conversation.WaIdMaxLength);
        recipient.Property(value => value.UserId).HasColumnName("user_id").HasMaxLength(Conversation.UserIdMaxLength);
        recipient.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        recipient.Property(value => value.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
        recipient.Property(value => value.FailureReason).HasColumnName("failure_reason").HasMaxLength(512);
        recipient.Property(value => value.ConversationId).HasColumnName("conversation_id");
        recipient.Property(value => value.MessageId).HasColumnName("message_id");
        recipient.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue(0);
        recipient.Property(value => value.NextAttemptAt).HasColumnName("next_attempt_at");
        recipient.Property(value => value.LockedUntil).HasColumnName("locked_until");
        recipient.Property(value => value.SentAt).HasColumnName("sent_at");
        recipient.Property(value => value.RetryCount).HasColumnName("retry_count").HasDefaultValue(0);
        recipient.Property(value => value.CustomerCreatedAt).HasColumnName("customer_created_at");
        recipient.HasOne<Campaign>().WithMany().HasForeignKey(value => value.CampaignId)
            .HasConstraintName("FK_campaign_recipients_campaign").OnDelete(DeleteBehavior.Cascade);
        // El blanco del ON CONFLICT DO NOTHING con el que el worker congela la audiencia: repetirlo es inocuo.
        recipient.HasIndex(value => new { value.CampaignId, value.CustomerId }, "IX_campaign_recipients_campaign_customer").IsUnique();
        recipient.HasIndex(value => value.NextAttemptAt, "IX_campaign_recipients_due").HasFilter("status IN ('Pending','Sending')");
        // Los contadores y el filtro por estado del detalle.
        recipient.HasIndex(value => new { value.CampaignId, value.Status }, "IX_campaign_recipients_campaign_status");
        // El fallo que Meta avisa después de aceptar (StatusIngestion) busca al destinatario por su mensaje: sin índice, cada
        // acuse failed recorrería la tabla entera. Parcial porque los Pending y los Skipped no tienen mensaje.
        recipient.HasIndex(value => value.MessageId, "IX_campaign_recipients_message").HasFilter("message_id IS NOT NULL");
    }

    /// <summary>Spec 2026-10-12 §3.1: el atajo es único por tenant. El índice va con nombre porque la unidad de trabajo lo reconoce
    /// por nombre (§3.4).</summary>
    private static void ConfigureQuickReply(ModelBuilder modelBuilder)
    {
        var quickReply = modelBuilder.Entity<QuickReply>();
        quickReply.ToTable("quick_replies", Schema);
        quickReply.HasKey(value => value.Id);
        quickReply.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        quickReply.Property(value => value.TenantId).HasColumnName("tenant_id");
        quickReply.Property(value => value.Shortcut).HasColumnName("shortcut").HasMaxLength(QuickReply.ShortcutMaxLength);
        quickReply.Property(value => value.Body).HasColumnName("body").HasMaxLength(QuickReply.BodyMaxLength);
        quickReply.Property(value => value.CreatedAt).HasColumnName("created_at");
        quickReply.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        quickReply.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        quickReply.HasIndex(value => new { value.TenantId, value.Shortcut }, QuickReplyShortcutIndex).IsUnique();
    }

    /// <summary>Spec 2026-10-29: el orden personal, una fila por miembro. El CHECK es la red del tope del validador.</summary>
    private static void ConfigureQuickReplyOrder(ModelBuilder modelBuilder)
    {
        var order = modelBuilder.Entity<QuickReplyOrderRecord>();
        order.ToTable("quick_reply_orders", Schema, table =>
            table.HasCheckConstraint("CK_quick_reply_orders_cap", QuickReplyOrderCapCheck));
        order.HasKey(value => new { value.TenantId, value.MemberId });
        order.Property(value => value.TenantId).HasColumnName("tenant_id");
        order.Property(value => value.MemberId).HasColumnName("member_id");
        order.Property(value => value.QuickReplyIds).HasColumnName("quick_reply_ids").HasColumnType("uuid[]");
        order.Property(value => value.UpdatedAt).HasColumnName("updated_at");
    }

    /// <summary>Spec 2026-10-15 §3.1. El único por nombre (<see cref="ResolutionReasonNameIndex"/>) va por SQL en la migración.</summary>
    private static void ConfigureResolutionReason(ModelBuilder modelBuilder)
    {
        var reason = modelBuilder.Entity<ResolutionReason>();
        reason.ToTable("resolution_reasons", Schema);
        reason.HasKey(value => value.Id);
        reason.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        reason.Property(value => value.TenantId).HasColumnName("tenant_id");
        reason.Property(value => value.Name).HasColumnName("name").HasMaxLength(ResolutionReason.NameMaxLength);
        reason.Property(value => value.CreatedAt).HasColumnName("created_at");
        reason.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        reason.Property(value => value.DeletedAt).HasColumnName("deleted_at");
        reason.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        reason.Ignore(value => value.IsArchived);
    }

    /// <summary>Spec 2026-10-21 §4.2: la cola de entrantes que el motor de chatbots procesa. <c>connection_id</c> y
    /// <c>conversation_id</c> son referencias blandas (sin FK), como el resto de la tabla.</summary>
    private static void ConfigureAutomationInbox(ModelBuilder modelBuilder)
    {
        var inbox = modelBuilder.Entity<AutomationInboxRecord>();
        inbox.ToTable("automation_inbox", Schema, table =>
        {
            table.HasCheckConstraint("CK_automation_inbox_kind", "kind IN ('Engine','ReleaseRun','Delegated','AgentReturned')");
            table.HasCheckConstraint("CK_automation_inbox_bot_kind", "bot_kind IN (1,2)");
            table.HasCheckConstraint("CK_automation_inbox_delegation", AutomationInboxDelegationCheck);
        });
        inbox.HasKey(value => value.MessageId);
        inbox.Property(value => value.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        inbox.Property(value => value.TenantId).HasColumnName("tenant_id");
        inbox.Property(value => value.ConnectionId).HasColumnName("connection_id");
        inbox.Property(value => value.ConversationId).HasColumnName("conversation_id");
        inbox.Property(value => value.Opened).HasColumnName("opened");
        inbox.Property(value => value.CreatedAt).HasColumnName("created_at");
        inbox.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue((short)0);
        inbox.Property(value => value.NextAttemptAt).HasColumnName("next_attempt_at");
        inbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        inbox.Property(value => value.Outcome).HasColumnName("outcome").HasMaxLength(24);
        inbox.Property(value => value.Kind).HasColumnName("kind").HasMaxLength(16).HasDefaultValue(Modules.Messaging.Application.AutomationInboxKinds.Engine);
        inbox.HasIndex(value => value.NextAttemptAt, "IX_automation_inbox_pending").HasFilter("processed_at IS NULL");
        inbox.HasIndex(value => new { value.ConversationId, value.CreatedAt }, "IX_automation_inbox_conversation").HasFilter("processed_at IS NULL");
        // Spec 2026-10-29 §6.1: cada procesador reclama sólo las suyas.
        inbox.Property(value => value.BotKind).HasColumnName("bot_kind").HasDefaultValue((short)BotKind.Chatbot);
        inbox.HasIndex(value => new { value.BotKind, value.NextAttemptAt }, "IX_automation_inbox_pending_kind").HasFilter("processed_at IS NULL");
        // Spec 2026-11-17 §5.3: la delegación de una fila Delegated o AgentReturned. Columna propia y no message_id (como pide el spec)
        // porque message_id es la llave: las dos filas de una misma delegación chocarían. Una sola fila de cada tipo por delegación.
        inbox.Property(value => value.DelegationId).HasColumnName("delegation_id");
        inbox.HasIndex(value => new { value.DelegationId, value.Kind }, "IX_automation_inbox_delegation")
            .IsUnique().HasFilter("delegation_id IS NOT NULL");
    }

    /// <summary>Spec 2026-11-17 (agente IA en chatbots) §5.3: chatbot, corrida, bloque y agente son referencias blandas a Automations y a
    /// Ai; la conversación y la conexión, a este esquema sin FK, como <c>automation_inbox</c> (el borrado de clientes la limpia a mano).</summary>
    private static void ConfigureBotDelegation(ModelBuilder modelBuilder)
    {
        var delegation = modelBuilder.Entity<BotDelegation>();
        delegation.ToTable("bot_delegations", Schema, table =>
        {
            table.HasCheckConstraint("CK_bot_delegations_status", "status IN ('Live','Returned','Interrupted')");
            table.HasCheckConstraint("CK_bot_delegations_result", BotDelegationResultCheck);
        });
        delegation.HasKey(value => value.Id);
        delegation.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        delegation.Property(value => value.TenantId).HasColumnName("tenant_id");
        delegation.Property(value => value.ConversationId).HasColumnName("conversation_id");
        delegation.Property(value => value.ConnectionId).HasColumnName("connection_id");
        delegation.Property(value => value.ChatbotId).HasColumnName("chatbot_id");
        delegation.Property(value => value.RunId).HasColumnName("run_id");
        delegation.Property(value => value.NodeId).HasColumnName("node_id").HasMaxLength(BotDelegation.NodeIdMaxLength);
        delegation.Property(value => value.AgentId).HasColumnName("agent_id");
        delegation.Property(value => value.LastInboundMessageId).HasColumnName("last_inbound_message_id");
        delegation.Property(value => value.Brief).HasColumnName("brief").HasColumnType("jsonb");
        delegation.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        delegation.Property(value => value.Result).HasColumnName("result").HasColumnType("jsonb");
        delegation.Property(value => value.StartedAt).HasColumnName("started_at");
        delegation.Property(value => value.EndedAt).HasColumnName("ended_at");
        // Nunca dos vivas de una conversación: la carrera de dos bloques se resuelve en la base.
        delegation.HasIndex(value => value.ConversationId, BotDelegationLiveIndex).IsUnique().HasFilter("status = 'Live'");
        // El borrado de clientes y el barrido de huérfanas buscan por conversación.
        delegation.HasIndex(value => new { value.TenantId, value.ConversationId }, "IX_bot_delegations_tenant_conversation");
    }

    /// <summary>Spec 2026-10-29 §4.3: la clave primaria es la conexión, así que una conexión tiene un solo bot.</summary>
    private static void ConfigureConnectionBots(ModelBuilder modelBuilder)
    {
        var slot = modelBuilder.Entity<ConnectionBotRecord>();
        slot.ToTable("connection_bots", Schema, table =>
            table.HasCheckConstraint("CK_connection_bots_kind", "bot_kind IN (1,2)"));
        slot.HasKey(value => value.ConnectionId);
        slot.Property(value => value.ConnectionId).HasColumnName("connection_id").ValueGeneratedNever();
        slot.Property(value => value.TenantId).HasColumnName("tenant_id");
        slot.Property(value => value.BotKind).HasColumnName("bot_kind");
        slot.Property(value => value.BotId).HasColumnName("bot_id");
        slot.Property(value => value.BotName).HasColumnName("bot_name").HasMaxLength(80);
        slot.Property(value => value.ReservedAt).HasColumnName("reserved_at");
        slot.HasIndex(value => new { value.TenantId, value.BotKind, value.BotId }, "IX_connection_bots_tenant_bot");
    }

    /// <summary>Spec 2026-10-21 §5.1. Los dos únicos (nombre sin distinguir mayúsculas y un predeterminado por tenant) van en la migración
    /// con SQL, así que acá no se declaran. La conexión es de Integrations (otro schema): <c>connection_id</c> es referencia blanda.</summary>
    private static void ConfigureBusinessHours(ModelBuilder modelBuilder)
    {
        var schedule = modelBuilder.Entity<BusinessHoursSchedule>();
        schedule.ToTable("business_hours_schedules", Schema, table =>
            table.HasCheckConstraint("CK_business_hours_holiday_country", BusinessHoursCountryCheck));
        schedule.HasKey(value => value.Id);
        schedule.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        schedule.Property(value => value.TenantId).HasColumnName("tenant_id");
        schedule.Property(value => value.Name).HasColumnName("name").HasMaxLength(BusinessHoursSchedule.NameMaxLength);
        schedule.Property(value => value.IsDefault).HasColumnName("is_default").HasDefaultValue(false);
        schedule.Property(value => value.Weekly).HasColumnName("weekly").HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, JsonOptions),
                value => JsonSerializer.Deserialize<List<WeekdayHours>>(value, JsonOptions)!,
                new ValueComparer<IReadOnlyList<WeekdayHours>>(
                    (left, right) => SameWeekly(left, right),
                    value => value.Count,
                    value => value.Select(day => new WeekdayHours(day.Day, day.Ranges.ToArray())).ToList()));
        schedule.Property(value => value.Exceptions).HasColumnName("exceptions").HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, JsonOptions),
                value => JsonSerializer.Deserialize<List<DateException>>(value, JsonOptions)!,
                new ValueComparer<IReadOnlyList<DateException>>(
                    (left, right) => SameExceptions(left, right),
                    value => value.Count,
                    value => value.Select(exception => new DateException(exception.Date, exception.Ranges.ToArray())).ToList()));
        schedule.Property(value => value.HolidayCountry).HasColumnName("holiday_country").HasMaxLength(2).HasConversion<string>();
        schedule.Property(value => value.CreatedAt).HasColumnName("created_at");
        schedule.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        schedule.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();

        var assignment = modelBuilder.Entity<ConnectionBusinessHours>();
        assignment.ToTable("connection_business_hours", Schema);
        assignment.HasKey(value => value.ConnectionId);
        assignment.Property(value => value.ConnectionId).HasColumnName("connection_id").ValueGeneratedNever();
        assignment.Property(value => value.TenantId).HasColumnName("tenant_id");
        assignment.Property(value => value.ScheduleId).HasColumnName("schedule_id");
        assignment.Property(value => value.AssignedAt).HasColumnName("assigned_at");
        // RESTRICT: borrar un horario asignado falla en la base; es la red de business_hours.in_use.
        assignment.HasOne<BusinessHoursSchedule>().WithMany().HasForeignKey(value => value.ScheduleId)
            .HasConstraintName(ConnectionBusinessHoursScheduleForeignKey).OnDelete(DeleteBehavior.Restrict);
        assignment.HasIndex(value => value.ScheduleId, "IX_connection_business_hours_schedule");
    }

    /// <summary>Spec 2026-12-06 §2. El único del nombre (<c>lower(name)</c>) va en la migración con SQL, así que acá no se declara. La persona es
    /// de Tenancy (otro schema): <c>member_id</c> es referencia blanda, sin FK.</summary>
    private static void ConfigureTeams(ModelBuilder modelBuilder)
    {
        var team = modelBuilder.Entity<Team>();
        team.ToTable("teams", Schema);
        team.HasKey(value => value.Id);
        team.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        team.Property(value => value.TenantId).HasColumnName("tenant_id");
        team.Property(value => value.Name).HasColumnName("name").HasMaxLength(Team.NameMaxLength);
        team.Property(value => value.CreatedAt).HasColumnName("created_at");
        team.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        team.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();

        var member = modelBuilder.Entity<TeamMember>();
        member.ToTable("team_members", Schema);
        member.HasKey(value => new { value.TeamId, value.MemberId }).HasName(TeamMembersPrimaryKey);
        member.Property(value => value.TeamId).HasColumnName("team_id").ValueGeneratedNever();
        member.Property(value => value.MemberId).HasColumnName("member_id").ValueGeneratedNever();
        member.Property(value => value.TenantId).HasColumnName("tenant_id");
        member.Property(value => value.AddedAt).HasColumnName("added_at");
        // CASCADE: borrar un equipo borra su pertenencia en la misma transacción (D4).
        member.HasOne<Team>().WithMany().HasForeignKey(value => value.TeamId)
            .HasConstraintName(TeamMembersTeamForeignKey).OnDelete(DeleteBehavior.Cascade);
        member.HasIndex(value => new { value.TenantId, value.MemberId }, "IX_team_members_tenant_member");
    }

    private static bool SameWeekly(IReadOnlyList<WeekdayHours>? left, IReadOnlyList<WeekdayHours>? right) =>
        ReferenceEquals(left, right) ||
        (left is not null && right is not null && left.Count == right.Count &&
         left.Zip(right).All(pair => pair.First.Day == pair.Second.Day && pair.First.Ranges.SequenceEqual(pair.Second.Ranges)));

    private static bool SameExceptions(IReadOnlyList<DateException>? left, IReadOnlyList<DateException>? right) =>
        ReferenceEquals(left, right) ||
        (left is not null && right is not null && left.Count == right.Count &&
         left.Zip(right).All(pair => pair.First.Date == pair.Second.Date && pair.First.Ranges.SequenceEqual(pair.Second.Ranges)));

    /// <summary>Spec 2026-10-14 §4.1. Sin FK a la conexión: es de Integrations, otro schema (como el cubo de envío).</summary>
    private static void ConfigureMessageTemplate(ModelBuilder modelBuilder)
    {
        var template = modelBuilder.Entity<MessageTemplate>();
        template.ToTable("message_templates", Schema, table =>
            table.HasCheckConstraint(
                "CK_message_templates_kind", "kind IN ('Free','Quotation','External','BillingReminder','BillingOverdue','Order','SupportReply',"
                + "'SupportFormalReply','SupportSurvey','WholesaleInvitationNotice','Invoice','AppointmentReminder','TaskNotice','HrBirthdayNotice')"));
        template.HasKey(value => value.Id);
        template.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        template.Property(value => value.TenantId).HasColumnName("tenant_id");
        template.Property(value => value.ConnectionId).HasColumnName("connection_id");
        template.Property(value => value.MetaTemplateId).HasColumnName("meta_template_id").HasMaxLength(MessageTemplate.MetaTemplateIdMaxLength);
        template.Property(value => value.Name).HasColumnName("name").HasMaxLength(MessageTemplateName.MaxLength);
        template.Property(value => value.Language).HasColumnName("language").HasMaxLength(MessageTemplate.LanguageMaxLength);
        template.Property(value => value.Category).HasColumnName("category").HasMaxLength(MessageTemplate.CategoryMaxLength);
        template.Property(value => value.ParameterFormat).HasColumnName("parameter_format").HasMaxLength(MessageTemplate.ParameterFormatMaxLength);
        template.Property(value => value.Status).HasColumnName("status").HasMaxLength(MessageTemplateStatuses.MaxLength);
        template.Property(value => value.StatusReason).HasColumnName("status_reason").HasMaxLength(MessageTemplate.StatusReasonMaxLength);
        template.Property(value => value.ComponentsJson).HasColumnName("components").HasColumnType("jsonb");
        template.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(MessageTemplate.KindMaxLength);
        template.Property(value => value.CreatedByMemberId).HasColumnName("created_by_member_id");
        template.Property(value => value.CreatedAt).HasColumnName("created_at");
        template.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        template.Property(value => value.SyncedAt).HasColumnName("synced_at");
        // Spec 2026-11-17: la imagen fija del encabezado; nulas en toda plantilla sin una.
        template.Property(value => value.HeaderImageFileId).HasColumnName("header_image_file_id");
        template.Property(value => value.HeaderImageUrl).HasColumnName("header_image_url").HasMaxLength(MessageTemplate.HeaderImageUrlMaxLength);
        template.HasIndex(value => value.HeaderImageFileId, MessageTemplateHeaderImageIndex).IsUnique()
            .HasFilter("header_image_file_id IS NOT NULL");
        template.HasIndex(value => new { value.TenantId, value.ConnectionId, value.MetaTemplateId }, MessageTemplateMetaIdIndex).IsUnique();
        template.HasIndex(value => new { value.TenantId, value.ConnectionId, value.Name, value.Language }, MessageTemplateNameLanguageIndex).IsUnique();
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateQuotationIndex).IsUnique().HasFilter("kind = 'Quotation'");
        // Spec 2026-11-09 D1: la del pedido, con la misma regla.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateOrderIndex).IsUnique().HasFilter("kind = 'Order'");
        // Spec 2026-11-21: la de la factura, con la misma regla.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateInvoiceIndex).IsUnique().HasFilter("kind = 'Invoice'");
        // Soporte fase 2: la de «Aviso de respuesta», con la misma regla.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateSupportReplyIndex).IsUnique()
            .HasFilter("kind = 'SupportReply'");
        // Soporte fase 4b: la «Respuesta formal» y la encuesta, con la misma regla.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateSupportFormalReplyIndex).IsUnique()
            .HasFilter("kind = 'SupportFormalReply'");
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateSupportSurveyIndex).IsUnique()
            .HasFilter("kind = 'SupportSurvey'");
        // Mayorista: el aviso de invitación de distribuidor, con la misma regla.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateWholesaleInvitationNoticeIndex).IsUnique()
            .HasFilter("kind = 'WholesaleInvitationNotice'");
        // Support task notices: the assignment notice, same rule.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateTaskNoticeIndex).IsUnique()
            .HasFilter("kind = 'TaskNotice'");
        // HR birthday notices: the birthday digest notice, same rule.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateHrBirthdayNoticeIndex).IsUnique()
            .HasFilter("kind = 'HrBirthdayNotice'");
        // Agenda: el recordatorio de cita, con la misma regla.
        template.HasIndex(value => new { value.TenantId, value.ConnectionId }, MessageTemplateAppointmentReminderIndex).IsUnique()
            .HasFilter("kind = 'AppointmentReminder'");
        // Cobros recurrentes §5: una fila por tipo de aviso en cada conexión, como la de cotización (dos aprovisionamientos a la vez).
        template.HasIndex(value => new { value.TenantId, value.ConnectionId, value.Kind }, MessageTemplateBillingIndex).IsUnique()
            .HasFilter("kind IN ('BillingReminder','BillingOverdue')");
        template.HasIndex(value => new { value.TenantId, value.ConnectionId, value.Status }, "IX_message_templates_status");
    }

    /// <summary>Spec 2026-11-20: las imágenes de encabezado que una plantilla dejó de usar. Se van con la plantilla (cascada).</summary>
    private static void ConfigureMessageTemplateRetiredHeaderImage(ModelBuilder modelBuilder)
    {
        var retired = modelBuilder.Entity<MessageTemplateRetiredHeaderImage>();
        retired.ToTable("message_template_retired_header_images", Schema);
        retired.HasKey(value => value.Id);
        retired.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        retired.Property(value => value.TenantId).HasColumnName("tenant_id");
        retired.Property(value => value.TemplateId).HasColumnName("template_id");
        retired.Property(value => value.FileId).HasColumnName("file_id");
        retired.Property(value => value.PublicUrl).HasColumnName("public_url").HasMaxLength(MessageTemplate.HeaderImageUrlMaxLength);
        retired.Property(value => value.RetiredAt).HasColumnName("retired_at");
        retired.HasOne<MessageTemplate>().WithMany().HasForeignKey(value => value.TemplateId).OnDelete(DeleteBehavior.Cascade);
        retired.HasIndex(value => value.FileId, MessageTemplateRetiredHeaderImageFileIndex).IsUnique();
    }

    /// <summary>Spec 2026-10-29: la importación del historial por conexión. Sin FK: la conexión es de Integrations, otro schema.
    /// <c>claimed_until</c> y <c>attempts</c> son del worker que hace los pedidos a Meta (SQL crudo), así que van como propiedades
    /// ocultas: el dominio no las ve.</summary>
    private static void ConfigureHistorySync(ModelBuilder modelBuilder)
    {
        var sync = modelBuilder.Entity<HistorySync>();
        sync.ToTable("history_syncs", Schema, table =>
        {
            table.HasCheckConstraint("CK_history_syncs_contacts_state", "contacts_state IN ('Pending','Requested','Failed')");
            table.HasCheckConstraint("CK_history_syncs_history_state", "history_state IN ('Pending','Requested','Failed')");
            table.HasCheckConstraint("CK_history_syncs_progress", "history_progress BETWEEN 0 AND 100");
        });
        sync.HasKey(value => value.ConnectionId);
        sync.Property(value => value.ConnectionId).HasColumnName("connection_id").ValueGeneratedNever();
        sync.Property(value => value.TenantId).HasColumnName("tenant_id");
        sync.Property(value => value.ConnectedAt).HasColumnName("connected_at");
        sync.Property(value => value.ContactsState).HasColumnName("contacts_state").HasConversion<string>().HasMaxLength(16);
        sync.Property(value => value.ContactsRequestId).HasColumnName("contacts_request_id").HasMaxLength(HistorySync.RequestIdMaxLength);
        sync.Property(value => value.ContactsRequestedAt).HasColumnName("contacts_requested_at");
        sync.Property(value => value.ContactsErrorCode).HasColumnName("contacts_error_code").HasMaxLength(HistorySync.ErrorCodeMaxLength);
        sync.Property(value => value.HistoryState).HasColumnName("history_state").HasConversion<string>().HasMaxLength(16);
        sync.Property(value => value.HistoryRequestId).HasColumnName("history_request_id").HasMaxLength(HistorySync.RequestIdMaxLength);
        sync.Property(value => value.HistoryRequestedAt).HasColumnName("history_requested_at");
        sync.Property(value => value.HistoryErrorCode).HasColumnName("history_error_code").HasMaxLength(HistorySync.ErrorCodeMaxLength);
        sync.Property(value => value.HistoryPhase).HasColumnName("history_phase").HasConversion<short?>();
        sync.Property(value => value.HistoryProgress).HasColumnName("history_progress").HasConversion<short?>();
        sync.Property(value => value.DeclinedAt).HasColumnName("declined_at");
        sync.Property(value => value.CompletedAt).HasColumnName("completed_at");
        sync.Property<DateTimeOffset?>("ClaimedUntil").HasColumnName("claimed_until");
        sync.Property<int>("Attempts").HasColumnName("attempts").HasDefaultValue(0);
        sync.Property(value => value.CreatedAt).HasColumnName("created_at");
        sync.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        sync.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        sync.Ignore(value => value.Deadline);
        sync.HasIndex(value => value.TenantId, "IX_history_syncs_tenant");
        sync.HasIndex("ClaimedUntil").HasDatabaseName("IX_history_syncs_pending")
            .HasFilter("contacts_state = 'Pending' OR history_state = 'Pending'");
    }

    /// <summary>Copia de <c>PipelineDbContext.ConfigureInbox</c>: la idempotencia por consumidor de los eventos del outbox.</summary>
    private static void ConfigureInbox(ModelBuilder modelBuilder)
    {
        var inbox = modelBuilder.Entity<MessagingInboxMessage>();
        inbox.ToTable("inbox_messages", Schema);
        inbox.HasKey(value => new { value.Consumer, value.MessageId });
        inbox.Property(value => value.Consumer).HasColumnName("consumer").HasMaxLength(100);
        inbox.Property(value => value.MessageId).HasColumnName("message_id");
        inbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        // Los nombres van a mano porque InboxClaims (BuildingBlocks) los escribe en SQL crudo.
        inbox.Property(value => value.ClaimedUntil).HasColumnName("claimed_until");
        inbox.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue(1);
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<MessagingOutboxRecord>();
        outbox.ToTable("outbox_messages", "platform", table => table.ExcludeFromMigrations());
        outbox.HasKey(value => value.Id);
        outbox.Property(value => value.Id).HasColumnName("id");
        outbox.Property(value => value.EventName).HasColumnName("event_name");
        outbox.Property(value => value.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
        outbox.Property(value => value.CorrelationId).HasColumnName("correlation_id").HasMaxLength(100);
        outbox.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        outbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        outbox.Property(value => value.Attempts).HasColumnName("attempts");
        outbox.Property(value => value.LastError).HasColumnName("last_error");
    }

    private static void ConfigureTemplateMirrorSync(ModelBuilder modelBuilder)
    {
        var sync = modelBuilder.Entity<TemplateMirrorSyncRecord>();
        sync.ToTable("template_mirror_syncs", Schema);
        sync.HasKey(value => new { value.TenantId, value.ConnectionId });
        sync.Property(value => value.TenantId).HasColumnName("tenant_id");
        sync.Property(value => value.ConnectionId).HasColumnName("connection_id");
        sync.Property(value => value.SyncedAt).HasColumnName("synced_at");
    }

    /// <summary>Decisión del owner 2026-10-12 (P3 y P5): el cubo de envío por conexión. Sin FK: la conexión es de Integrations, otro schema.</summary>
    private static void ConfigureSendBudget(ModelBuilder modelBuilder)
    {
        var budget = modelBuilder.Entity<ConnectionSendBudgetRecord>();
        budget.ToTable("connection_send_budgets", Schema, table =>
        {
            table.HasCheckConstraint("CK_connection_send_budgets_rate", "rate >= 1");
            table.HasCheckConstraint("CK_connection_send_budgets_tokens", "tokens >= 0");
        });
        budget.HasKey(value => value.ConnectionId);
        budget.Property(value => value.ConnectionId).HasColumnName("connection_id").ValueGeneratedNever();
        budget.Property(value => value.TenantId).HasColumnName("tenant_id");
        budget.Property(value => value.Tokens).HasColumnName("tokens");
        budget.Property(value => value.Rate).HasColumnName("rate");
        budget.Property(value => value.RefilledAt).HasColumnName("refilled_at");
        budget.Property(value => value.ThrottledUntil).HasColumnName("throttled_until");
        budget.Property(value => value.UpdatedAt).HasColumnName("updated_at");
    }

    private static void ConfigureDelivery(ModelBuilder modelBuilder)
    {
        var delivery = modelBuilder.Entity<WebhookDeliveryRecord>();
        delivery.ToTable("webhook_deliveries", Schema);
        delivery.HasKey(value => value.Id);
        delivery.Property(value => value.Id).HasColumnName("id").UseIdentityAlwaysColumn();
        delivery.Property(value => value.BodySha256).HasColumnName("body_sha256");
        delivery.Property(value => value.Payload).HasColumnName("payload").HasColumnType("jsonb");
        delivery.Property(value => value.ReceivedAt).HasColumnName("received_at");
        delivery.Property(value => value.ClaimedUntil).HasColumnName("claimed_until");
        delivery.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue(0);
        delivery.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        delivery.Property(value => value.LastError).HasColumnName("last_error").HasMaxLength(512);
        // Spec 2026-10-14 §6.2: con qué parser se procesa; las filas anteriores eran todas de WhatsApp.
        delivery.Property(value => value.Provider).HasColumnName("provider").HasMaxLength(16).HasDefaultValue("whatsapp");
        delivery.HasIndex(value => value.BodySha256).IsUnique().HasDatabaseName("IX_webhook_deliveries_body_sha256");
        delivery.HasIndex(value => value.Id).HasDatabaseName("IX_webhook_deliveries_pending").HasFilter("processed_at IS NULL");
        // Spec 2026-11-16: la hora del último webhook por proveedor (WebhookArrivalSource, cada 15 s). Sin él, un proveedor sin
        // filas recorre la tabla entera.
        delivery.HasIndex(value => new { value.Provider, value.Id }).HasDatabaseName("IX_webhook_deliveries_provider_id");
    }
}
