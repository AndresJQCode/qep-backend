using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;

namespace Modules.Messaging.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.7: todo lo que Messaging guarda de la empresa, con sus objetos del bucket privado que ninguna fila de
/// Storage nombra: la copia de cada medio entrante (<c>messaging/{t}/{messageId}</c>) y el adjunto de cada programado
/// (<c>messaging/scheduled/{t}/…</c>). Las conversaciones van por lotes con avance por id: por cada lote, primero R2 y después el
/// borrado del lote, que se lleva en cascada sus mensajes, sus medios y sus programados. Un fallo de R2 sube antes de borrar las filas
/// del lote, así que el reintento vuelve a borrar lo mismo (borrar una clave que no existe no falla), y lo ya borrado en lotes
/// anteriores queda commiteado: el lease de la eliminación no se renueva, y así cada intento avanza.
/// </summary>
internal sealed class MessagingTenantDataPurger(MessagingDbContext dbContext, IMessagingMediaStore mediaStore) : ITenantDataPurger
{
    private const int ConversationBatchSize = 200;

    public string Source => "messaging";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("messaging", "automation_inbox"),
        new("messaging", "bot_delegations"),
        new("messaging", "business_hours_schedules"),
        new("messaging", "campaign_recipients"),
        new("messaging", "campaigns"),
        new("messaging", "connection_bots"),
        new("messaging", "connection_business_hours"),
        new("messaging", "connection_send_budgets"),
        new("messaging", "conversations"),
        new("messaging", "history_syncs"),
        new("messaging", "message_template_retired_header_images"),
        new("messaging", "message_templates"),
        new("messaging", "messages"),
        new("messaging", "quick_replies"),
        new("messaging", "quick_reply_orders"),
        new("messaging", "resolution_reasons"),
        new("messaging", "scheduled_messages"),
        new("messaging", "team_members"),
        new("messaging", "teams"),
        new("messaging", "template_mirror_syncs"),
    ];

    /// <summary>Las conversaciones de la empresa (la definición de la rebanada 1, §2.6); lo demás no es de Messaging.</summary>
    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var conversations = await dbContext.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM messaging.conversations WHERE tenant_id = {tenantId}
            """).SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { Conversations = conversations };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await PurgeConversationsAsync(tenantId, cancellationToken);

        // RESTRICT desde conversations: por eso va después de ellas.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.resolution_reasons WHERE tenant_id = {tenantId}", cancellationToken);

        // RESTRICT de connection_business_hours a business_hours_schedules.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.connection_business_hours WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.business_hours_schedules WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a campaign_recipients.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.campaigns WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a message_template_retired_header_images. Las imágenes son archivos de Storage: las borra su purgador.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.message_templates WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a team_members.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.teams WHERE tenant_id = {tenantId}", cancellationToken);

        // Sin FK: los conversation_id y connection_id son uuid sueltos.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.automation_inbox WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.bot_delegations WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.connection_bots WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.connection_send_budgets WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.history_syncs WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.quick_replies WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.quick_reply_orders WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM messaging.template_mirror_syncs WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }

    /// <summary>Por lotes de conversaciones: los objetos de R2 del lote y después el lote, cada uno commiteado por su sentencia.</summary>
    private async Task<int> PurgeConversationsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;
        var last = Guid.Empty;
        while (true)
        {
            var batch = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM messaging.conversations
                WHERE tenant_id = {tenantId} AND id > {last}
                ORDER BY id
                LIMIT {ConversationBatchSize}
                """).ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                return rows;
            }

            var ids = batch.ToArray();
            await DeleteObjectsAsync(tenantId, ids, cancellationToken);

            // Cascada a messages (y de ahí a message_media, sin tenant_id) y a scheduled_messages.
            rows += await dbContext.Database.ExecuteSqlAsync(
                $"DELETE FROM messaging.conversations WHERE tenant_id = {tenantId} AND id = ANY({ids})", cancellationToken);
            last = batch[^1];
        }
    }

    /// <summary>Los medios copiados de los mensajes del lote que no son archivos de Storage (esos los borra su purgador), por su clave
    /// guardada o, si la columna es nula, por la determinística: cubre la copia que <c>MediaCopyProcessor</c> subió justo antes de caer
    /// sin escribir la clave. Y los adjuntos de los programados del lote.</summary>
    private async Task DeleteObjectsAsync(Guid tenantId, Guid[] conversationIds, CancellationToken cancellationToken)
    {
        var media = await dbContext.Database.SqlQuery<MediaRow>($"""
            SELECT m.id AS "MessageId", media.storage_key AS "StorageKey"
            FROM messaging.message_media media
            JOIN messaging.messages m ON m.id = media.message_id
            WHERE m.tenant_id = {tenantId} AND m.conversation_id = ANY({conversationIds}) AND media.storage_file_id IS NULL
            """).ToListAsync(cancellationToken);
        foreach (var row in media)
        {
            await mediaStore.DeleteAsync(row.StorageKey ?? MessagingMediaKeys.For(tenantId, row.MessageId), cancellationToken);
        }

        var scheduledKeys = await dbContext.Database.SqlQuery<string>($"""
            SELECT media_storage_key AS "Value"
            FROM messaging.scheduled_messages
            WHERE tenant_id = {tenantId} AND conversation_id = ANY({conversationIds}) AND media_storage_key IS NOT NULL
            """).ToListAsync(cancellationToken);
        foreach (var key in scheduledKeys)
        {
            await mediaStore.DeleteAsync(key, cancellationToken);
        }
    }

    private sealed class MediaRow
    {
        public Guid MessageId { get; init; }

        public string? StorageKey { get; init; }
    }
}
