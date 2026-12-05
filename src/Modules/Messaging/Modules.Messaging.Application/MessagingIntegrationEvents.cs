namespace Modules.Messaging.Application;

/// <summary>
/// Nombres de los eventos de integración que Messaging escribe en <c>platform.outbox_messages</c> para otros módulos.
/// </summary>
public static class MessagingIntegrationEvents
{
    /// <summary>
    /// Spec 2026-11-17 «No orphaned images»: la imagen fija del encabezado de una plantilla quedó sin fila (se borró la plantilla, el refresco
    /// la eliminó, o una creación falló y Storage no pudo liberarla en el momento). Payload: <c>{ "tenantId": "&lt;guid&gt;", "fileId":
    /// "&lt;guid&gt;" }</c>. Lo consume Storage, que despublica y borra el archivo; Storage lo nombra igual en <c>StorageSubscribedEvents</c>.
    /// </summary>
    public const string TemplateHeaderImageReleased = "messaging.template.header-image-released.v1";

    /// <summary>
    /// Spec 2026-12-04 (push de mensaje entrante) §2.1: entró en vivo un mensaje del cliente (WhatsApp o Instagram). Lo escribe
    /// <c>InboundIngestion.IngestOnceAsync</c> en la misma transacción que el mensaje, sólo si el mensaje se insertó (un reenvío de Meta no
    /// lo escribe); el eco, el historial de coexistencia y los salientes no lo escriben. Payload (camelCase, sólo ids y banderas, nunca el
    /// texto, la leyenda ni un nombre): <c>{ "tenantId": "&lt;guid&gt;", "conversationId": "&lt;guid&gt;", "messageId": "&lt;guid&gt;",
    /// "connectionId": "&lt;guid&gt;", "assignedMemberId": "&lt;guid&gt;" | null, "automationQueued": bool, "occurredAt": "&lt;fecha UTC&gt;"
    /// }</c>. <c>assignedMemberId</c> es el asesor de después de la ingesta (un entrante que reabre una resuelta lo suelta y viaja
    /// <c>null</c>); <c>automationQueued</c> dice si esta misma transacción lo dejó en <c>messaging.automation_inbox</c> para el bot;
    /// <c>occurredAt</c> es la hora del mensaje según Meta. Lo consume Notifications por nombre (push FCM), sin referenciar Messaging.
    /// </summary>
    public const string InboundMessageReceived = "messaging.message.received.v1";
}
