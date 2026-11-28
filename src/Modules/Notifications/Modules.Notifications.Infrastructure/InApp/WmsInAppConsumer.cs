using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
internal sealed class WmsInAppConsumer(IServiceScopeFactory scopeFactory, ILogger<WmsInAppConsumer> logger)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    internal const string InventoryEventStoppedEvent = "wms.inventory.event-stopped.v1";
    internal const string TaskNoticeEvent = "wms.task.notice.v1";

    protected override string Consumer => "notifications.in-app.wms";

    protected override IReadOnlyCollection<string> EventNames => [InventoryEventStoppedEvent, TaskNoticeEvent];

    protected override Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var entry = record.EventName == TaskNoticeEvent
            ? BuildTaskNotice(root, record, context)
            : BuildEventStopped(root, record, context);

        IReadOnlyList<InAppNotification> entries = entry is null ? [] : [entry];
        return Task.FromResult(entries);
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
