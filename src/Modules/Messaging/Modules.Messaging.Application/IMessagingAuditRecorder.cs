using Modules.Messaging.Domain;

namespace Modules.Messaging.Application;

/// <summary>§6.4: auditoría atómica propia (proyección de audit.entries en MessagingDbContext, como
/// Integrations). No el IAuditRecorder compartido, ligado a TenancyDbContext. Un envío no se audita.</summary>
public interface IMessagingAuditRecorder
{
    void Record(Guid tenantId, Guid actorId, string action, Guid conversationId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-10-21 §5.5: un cambio de conversación que hace el motor de chatbots, sin una persona detrás: actor
    /// <see cref="Guid.Empty"/> y tipo System, como las campañas que cierra el worker.</summary>
    void RecordBySystem(Guid tenantId, string action, Guid conversationId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-10-11 §6.2: la auditoría de una campaña (creada, lanzada, cancelada, terminada o fallida). Las dos últimas las
    /// escribe el worker, sin una persona detrás: <paramref name="bySystem"/> y actor vacío, como Customers con la ingesta.</summary>
    void RecordCampaign(Guid tenantId, Guid actorId, bool bySystem, string action, Guid campaignId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-10-12 §3.3: crear, editar y borrar una respuesta rápida, en la misma transacción que el cambio.</summary>
    void RecordQuickReply(Guid tenantId, Guid actorId, string action, Guid quickReplyId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-10-29: el guardado del orden personal de las respuestas rápidas. El recurso es la membresía cuyo orden cambió.</summary>
    void RecordQuickReplyOrder(Guid tenantId, Guid actorId, Guid memberId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-10-15 §3.8: crear (sólo cuando el resolver lo crea), renombrar y archivar un motivo de resolución, en la misma
    /// transacción que el cambio.</summary>
    void RecordResolutionReason(Guid tenantId, Guid actorId, string action, Guid reasonId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-10-21 §5: crear, editar, borrar, duplicar, volver predeterminado y reasignar conexiones de un horario de atención, en la
    /// misma transacción que el cambio. Siempre una persona.</summary>
    void RecordBusinessHours(Guid tenantId, Guid actorId, string action, Guid scheduleId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-12-06 §2: crear, editar y borrar un equipo de la bandeja y cambiar quién pertenece, en la misma transacción que el
    /// cambio. Siempre una persona.</summary>
    void RecordTeam(Guid tenantId, Guid actorId, string action, Guid teamId, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-10-14 §4.6: crear, aprovisionar y borrar una plantilla, en la misma transacción que el espejo. Los cambios de
    /// estado que trae el webhook no se auditan (D-T14). <paramref name="changedFields"/> va a <c>changed_fields</c>: la adopción de una
    /// plantilla externa como de cotización manda <c>["kind"]</c>; <c>null</c> es <c>[]</c>, como el resto del módulo.</summary>
    void RecordTemplate(
        Guid tenantId, Guid actorId, string action, Guid templateId, DateTimeOffset occurredAt, IReadOnlyCollection<string>? changedFields = null);

    /// <summary>Spec 2026-10-29 §5: el reintento de la importación del historial de una conexión, en la misma transacción que el cambio.
    /// El recurso es la conexión y <paramref name="retriedTypes"/> (los <see cref="HistorySyncType"/> por nombre) va a
    /// <c>changed_fields</c>. Siempre una persona.</summary>
    void RecordHistorySync(
        Guid tenantId, Guid actorId, string action, Guid connectionId, DateTimeOffset occurredAt, IReadOnlyCollection<string> retriedTypes);

    /// <summary>Spec 2026-11-09 «Auditoría»: un mensaje programado, en la misma transacción que el cambio. Lo que cierra el worker
    /// (enviado, fallido) no tiene una persona detrás: <paramref name="bySystem"/> y actor vacío. <paramref name="changedFields"/>
    /// (<c>null</c> es <c>[]</c>) va a <c>changed_fields</c>.</summary>
    void RecordScheduledMessage(
        Guid tenantId, Guid actorId, bool bySystem, string action, Guid scheduledMessageId, DateTimeOffset occurredAt,
        IReadOnlyCollection<string>? changedFields = null);
}

public static class MessagingAuditActions
{
    public const string ResourceType = "conversation";
    public const string Resolved = "messaging.conversation.resolved";
    public const string Reopened = "messaging.conversation.reopened";
    public const string Taken = "messaging.conversation.taken";
    public const string Transferred = "messaging.conversation.transferred";
    public const string Released = "messaging.conversation.released";
    public const string AutoTaken = "messaging.conversation.auto_taken";
    public const string AutomationPaused = "messaging.conversation.automation_paused";
    public const string AutomationResumed = "messaging.conversation.automation_resumed";
    public const string CustomerChanged = "messaging.conversation.customer_changed";
    public const string AutomationStarted = "messaging.conversation.automation_started";

    /// <summary>Spec 2026-11-01 D-13: distinta de <see cref="AutomationResumed"/>, que reinicia el flujo.</summary>
    public const string AutomationContinued = "messaging.conversation.automation_continued";

    /// <summary>Spec 2026-11-17 (agente IA en chatbots) §5.3: el chatbot delegó la conversación en un agente y el agente la devolvió.
    /// Siempre de sistema.</summary>
    public const string AutomationDelegated = "messaging.conversation.automation_delegated";
    public const string AutomationReturned = "messaging.conversation.automation_returned";

    /// <summary>Spec 2026-10-26 §3.2: bloquear y desbloquear el contacto, sólo cuando Meta lo aceptó y el estado cambió.</summary>
    public const string ContactBlocked = "messaging.conversation.contact_blocked";
    public const string ContactUnblocked = "messaging.conversation.contact_unblocked";

    /// <summary>Spec 2026-10-11 decisión 9: una conversación abierta desde la plataforma, asignada a quien la inició.</summary>
    public const string Started = "messaging.conversation.started";

    /// <summary>La acción de auditoría de un evento de asignación o de asistente: un cambio puede escribir varios eventos
    /// (tomar una conversación con asistente activo escribe <c>Taken</c> y <c>AutomationPaused</c>) y cada uno tiene la suya.</summary>
    public static string ForEvent(ConversationEventType type) => type switch
    {
        ConversationEventType.Taken => Taken,
        ConversationEventType.Transferred => Transferred,
        ConversationEventType.Released => Released,
        ConversationEventType.AutoTaken => AutoTaken,
        ConversationEventType.AutomationPaused => AutomationPaused,
        ConversationEventType.AutomationResumed => AutomationResumed,
        ConversationEventType.CustomerChanged => CustomerChanged,
        ConversationEventType.AutomationStarted => AutomationStarted,
        ConversationEventType.AutomationContinued => AutomationContinued,
        ConversationEventType.AutomationDelegated => AutomationDelegated,
        ConversationEventType.AutomationReturned => AutomationReturned,
        ConversationEventType.ContactBlocked => ContactBlocked,
        ConversationEventType.ContactUnblocked => ContactUnblocked,
        // Spec 2026-11-17: abrir la conversación del cliente reabre una resuelta en el mismo cambio que la toma.
        ConversationEventType.Reopened => Reopened,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "That event type has no assignment audit action."),
    };

    public const string CampaignResourceType = "campaign";
    public const string CampaignCreated = "messaging.campaign.created";
    public const string CampaignLaunched = "messaging.campaign.launched";
    public const string CampaignCancelled = "messaging.campaign.cancelled";
    public const string CampaignRetried = "messaging.campaign.retried";
    public const string CampaignCompleted = "messaging.campaign.completed";
    public const string CampaignFailed = "messaging.campaign.failed";

    public const string QuickReplyResourceType = "quick_reply";
    public const string QuickReplyCreated = "messaging.quick_reply.created";
    public const string QuickReplyUpdated = "messaging.quick_reply.updated";
    public const string QuickReplyDeleted = "messaging.quick_reply.deleted";
    public const string QuickReplyOrderResourceType = "quick_reply_order";
    public const string QuickReplyOrderSaved = "messaging.quick_reply.order_saved";
    public const string ResolutionReasonResourceType = "resolution_reason";
    public const string ResolutionReasonCreated = "messaging.resolution_reason.created";
    public const string ResolutionReasonRenamed = "messaging.resolution_reason.renamed";
    public const string ResolutionReasonArchived = "messaging.resolution_reason.archived";

    public const string BusinessHoursResourceType = "business_hours_schedule";
    public const string BusinessHoursCreated = "messaging.business_hours.created";
    public const string BusinessHoursUpdated = "messaging.business_hours.updated";
    public const string BusinessHoursDeleted = "messaging.business_hours.deleted";
    public const string BusinessHoursDuplicated = "messaging.business_hours.duplicated";
    public const string BusinessHoursDefaultSet = "messaging.business_hours.default_set";
    public const string BusinessHoursConnectionsAssigned = "messaging.business_hours.connections_assigned";

    public const string TeamResourceType = "team";
    public const string TeamCreated = "messaging.team.created";
    public const string TeamUpdated = "messaging.team.updated";
    public const string TeamDeleted = "messaging.team.deleted";
    public const string TeamMembersChanged = "messaging.team.members_changed";

    public const string TemplateResourceType = "message_template";
    public const string TemplateCreated = "messaging.template.created";
    public const string TemplateQuotationProvisioned = "messaging.template.quotation_provisioned";
    public const string TemplateBillingProvisioned = "messaging.template.billing_provisioned";
    public const string TemplateOrderProvisioned = "messaging.template.order_provisioned";
    public const string TemplateInvoiceProvisioned = "messaging.template.invoice_provisioned";
    public const string TemplateSupportReplyProvisioned = "messaging.template.support_reply_provisioned";
    public const string TemplateSupportFormalReplyProvisioned = "messaging.template.support_formal_reply_provisioned";
    public const string TemplateSupportSurveyProvisioned = "messaging.template.support_survey_provisioned";
    public const string TemplateWholesaleInvitationNoticeProvisioned = "messaging.template.wholesale_invitation_notice_provisioned";
    public const string TemplateTaskNoticeProvisioned = "messaging.template.task_notice_provisioned";
    public const string TemplateHrBirthdayNoticeProvisioned = "messaging.template.hr_birthday_notice_provisioned";
    public const string TemplateAppointmentReminderProvisioned = "messaging.template.appointment_reminder_provisioned";
    public const string TemplateDeleted = "messaging.template.deleted";
    // Spec 2026-11-20: cambiar la imagen fija del encabezado sin pasar por Meta.
    public const string TemplateHeaderImageReplaced = "messaging.template.header_image_replaced";

    public const string HistorySyncResourceType = "history_sync";
    public const string HistorySyncRetried = "messaging.history_sync.retried";

    public const string ScheduledMessageResourceType = "scheduled_message";
    public const string ScheduledMessageCreated = "messaging.scheduled_message.created";
    public const string ScheduledMessageUpdated = "messaging.scheduled_message.updated";
    public const string ScheduledMessageCancelled = "messaging.scheduled_message.cancelled";
    public const string ScheduledMessageSendNow = "messaging.scheduled_message.send_now";
    public const string ScheduledMessageRetried = "messaging.scheduled_message.retried";
    public const string ScheduledMessageDiscarded = "messaging.scheduled_message.discarded";
    public const string ScheduledMessageSent = "messaging.scheduled_message.sent";
    public const string ScheduledMessageFailed = "messaging.scheduled_message.failed";
}
