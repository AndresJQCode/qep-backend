using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.InApp;

/// <summary>
/// Spec WMS 2026-11-28 §2: <c>wms.inventory.event-stopped.v1</c> becomes <see cref="InAppNotificationKind.WmsInventoryEventStopped"/> for
/// the member Wms chose. The producer already resolved the recipients (whoever holds <c>wms.inventory_event.manage</c>) and writes one
/// message per member, so this consumer never looks at roles and Wms never references Notifications. The key is the stop, not the message:
/// a message Wms republishes finds the entry already written and changes nothing. The stored data keeps only what the screen draws
/// (the stop, its document type and its document); the error and the event name stay in Wms, behind the permission.
/// <para>
/// Spec WMS 2026-11-28 §4.4: <c>wms.task.notice.v1</c> becomes <see cref="InAppNotificationKind.WmsTaskAssigned"/>,
/// <see cref="InAppNotificationKind.WmsTaskUnassigned"/> or <see cref="InAppNotificationKind.WmsTaskUrgent"/>, one entry per member (Wms
/// writes one message each). The key is <c>wms-task-notice:{eventId}</c>, the history event that caused it: a second assignment later is
/// another notice, and a message Wms republishes writes nothing twice. Only ids and the task number are stored.
/// </para>
/// </summary>
internal sealed class WmsInAppConsumer(
    IServiceScopeFactory scopeFactory, ILogger<WmsInAppConsumer> logger, IOptions<NotificationsOptions> options)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    internal const string InventoryEventStoppedEvent = "wms.inventory.event-stopped.v1";
    internal const string TaskNoticeEvent = "wms.task.notice.v1";
    internal const string TaskUrgentFreeEvent = "wms.task.urgent-free.v1";

    protected override string Consumer => "notifications.in-app.wms";

    protected override IReadOnlyCollection<string> EventNames => [InventoryEventStoppedEvent, TaskNoticeEvent, TaskUrgentFreeEvent];

    // Spec §4.6: a free urgent task has no bell entry, so its push is written even though the message builds none.
    protected override bool RunsHookWithoutEntries(OutboxRecord record) => record.EventName == TaskUrgentFreeEvent;

    protected override Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var entry = record.EventName switch
        {
            TaskNoticeEvent => BuildTaskNotice(root, record, context),
            // Push only: no bell entry (nobody to put it on). The delivery is written by the hook.
            TaskUrgentFreeEvent => null,
            _ => BuildEventStopped(root, record, context),
        };

        IReadOnlyList<InAppNotification> entries = entry is null ? [] : [entry];
        return Task.FromResult(entries);
    }

    /// <summary>
    /// Spec WMS 2026-11-28 §4.6: the push of a task notice is owed in the same transaction as its bell entry, so it carries the entry's id
    /// (the app dedupes the push against the bell by it). Only the entries that really were new get a row; a redelivered message finds the
    /// unique key taken. With <c>Push:Provider = off</c> (the default) no row is written and the cost is zero.
    /// </summary>
    protected override async Task OnInsertedAsync(
        NotificationsDbContext dbContext,
        OutboxRecord record,
        IReadOnlyList<InAppNotification> inserted,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (record.EventName == TaskUrgentFreeEvent)
        {
            await InsertUrgentFreeDeliveryAsync(dbContext, record, now);
            return;
        }

        if (record.EventName != TaskNoticeEvent
            || string.Equals(options.Value.Push.Provider, PushOptions.OffProvider, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var document = JsonDocument.Parse(record.PayloadJson);
        var warehouseId = document.RootElement.GetProperty("warehouseId").GetGuid();
        var created = now.ToUniversalTime();
        foreach (var entry in inserted)
        {
            // ON CONFLICT: idempotent even if the entry came from an earlier claim.
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO notifications.push_deliveries
                    (id, tenant_id, member_id, kind, task_id, warehouse_id, in_app_notification_id, dedupe_key, status, attempts, created_at)
                VALUES ({Guid.CreateVersion7()}, {entry.TenantId}, {entry.MemberId}, {entry.Kind.ToString()}, {entry.ResourceId}, {warehouseId},
                        {entry.Id}, {entry.DedupeKey}, 'Pending', 0, {created})
                ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING
                """,
                CancellationToken.None);
        }
    }

    /// <summary>
    /// Spec WMS 2026-11-28 §4.6 and §4.7: <c>wms.task.urgent-free.v1</c> (one message per operator, written by Wms only when the tenant's
    /// setting is <c>WarehouseOperators</c>) becomes a push delivery with <b>no</b> bell entry, so the app dedupes it by <c>taskId:kind</c>
    /// instead of a notification id. The key is the history event behind it: a message Wms republishes finds the unique key taken. With
    /// <c>Push:Provider = off</c> nothing is written.
    /// </summary>
    private async Task InsertUrgentFreeDeliveryAsync(NotificationsDbContext dbContext, OutboxRecord record, DateTimeOffset now)
    {
        if (string.Equals(options.Value.Push.Provider, PushOptions.OffProvider, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var eventId = root.GetProperty("eventId").GetGuid();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, task_id, warehouse_id, in_app_notification_id, dedupe_key, status, attempts, created_at)
            VALUES ({Guid.CreateVersion7()}, {root.GetProperty("tenantId").GetGuid()}, {root.GetProperty("memberId").GetGuid()},
                    {nameof(InAppNotificationKind.WmsTaskUrgent)}, {root.GetProperty("taskId").GetGuid()}, {root.GetProperty("warehouseId").GetGuid()},
                    NULL, {"wms-urgent-free:" + eventId}, 'Pending', 0, {now.ToUniversalTime()})
            ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING
            """,
            CancellationToken.None);
    }

    private static InAppNotification BuildEventStopped(JsonElement root, OutboxRecord record, InAppContext context)
    {
        var stopId = root.GetProperty("stopId").GetGuid();
        return InAppNotification.Create(
            root.GetProperty("tenantId").GetGuid(),
            root.GetProperty("memberId").GetGuid(),
            InAppNotificationKind.WmsInventoryEventStopped,
            resourceId: stopId,
            JsonSerializer.Serialize(new
            {
                stopId,
                documentType = root.GetProperty("documentType").GetString() ?? string.Empty,
                documentId = root.GetProperty("documentId").GetGuid(),
            }),
            dedupeKey: "wms-inventory-event-stop:" + stopId,
            sourceMessageId: record.Id,
            createdAt: context.Clock.UtcNow);
    }

    // A kind this version does not know (a newer producer) builds nothing: the message is still processed, never retried to exhaustion.
    private static InAppNotification? BuildTaskNotice(JsonElement root, OutboxRecord record, InAppContext context)
    {
        var kind = root.GetProperty("kind").GetString() switch
        {
            "Assigned" => InAppNotificationKind.WmsTaskAssigned,
            "Unassigned" => InAppNotificationKind.WmsTaskUnassigned,
            "Urgent" => InAppNotificationKind.WmsTaskUrgent,
            _ => (InAppNotificationKind?)null,
        };
        if (kind is null)
        {
            return null;
        }

        var taskId = root.GetProperty("taskId").GetGuid();
        return InAppNotification.Create(
            root.GetProperty("tenantId").GetGuid(),
            root.GetProperty("memberId").GetGuid(),
            kind.Value,
            resourceId: taskId,
            JsonSerializer.Serialize(new
            {
                taskId,
                taskNumber = root.GetProperty("taskNumber").GetString() ?? string.Empty,
                warehouseId = root.GetProperty("warehouseId").GetGuid(),
            }),
            dedupeKey: "wms-task-notice:" + root.GetProperty("eventId").GetGuid(),
            sourceMessageId: record.Id,
            createdAt: context.Clock.UtcNow);
    }
}
