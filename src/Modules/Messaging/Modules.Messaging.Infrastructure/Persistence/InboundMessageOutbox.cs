using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;

namespace Modules.Messaging.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-04 (push de mensaje entrante) §2.1: escribe <see cref="MessagingIntegrationEvents.InboundMessageReceived"/> dentro de la
/// transacción de la ingesta en vivo, con SQL crudo como <see cref="ConversationAssignmentOutbox.InsertAsync"/>. La fila del outbox lleva la
/// hora de la escritura (<c>now</c>), no la de Meta: Notifications sólo reclama eventos de menos de 24 h, y una reentrega tardía de Meta
/// traería horas del pasado. La hora del mensaje viaja en el payload.
/// </summary>
internal static class InboundMessageOutbox
{
    public static async Task InsertAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, Guid conversationId, Guid messageId, Guid? assignedMemberId,
        bool automationQueued, DateTimeOffset messageAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var payload = PayloadOf(tenantId, connectionId, conversationId, messageId, assignedMemberId, automationQueued, messageAt);
        var correlationId = conversationId.ToString("D");
        // Las mismas columnas que la del asignado; processed_at y last_error quedan en null. Un INSERT crudo también toca el timbre del outbox.
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({Guid.CreateVersion7()}, {MessagingIntegrationEvents.InboundMessageReceived}, {payload}::jsonb, {correlationId}, {now.ToUniversalTime()}, 0)
            """,
            cancellationToken);
    }

    // camelCase, leído por nombre con JsonDocument por el consumidor de Notifications. Sólo ids y banderas: nunca el texto, la leyenda ni un
    // nombre (el push lo resuelve al enviar).
    private static string PayloadOf(
        Guid tenantId, Guid connectionId, Guid conversationId, Guid messageId, Guid? assignedMemberId, bool automationQueued,
        DateTimeOffset messageAt) =>
        JsonSerializer.Serialize(
            new
            {
                tenantId,
                conversationId,
                messageId,
                connectionId,
                assignedMemberId,
                automationQueued,
                occurredAt = messageAt.ToUniversalTime(),
            },
            JsonSerializerOptions.Web);
}
