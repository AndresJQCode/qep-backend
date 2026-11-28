using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.InApp;

/// <summary>
/// Spec WMS 2026-11-28 §2: <c>wms.inventory.event-stopped.v1</c> becomes <see cref="InAppNotificationKind.WmsInventoryEventStopped"/> for
/// the member Wms chose. The producer already resolved the recipients (whoever holds <c>wms.inventory.events.manage</c>) and writes one
/// message per member, so this consumer never looks at roles and Wms never references Notifications. The key is the stop, not the message:
/// a message Wms republishes finds the entry already written and changes nothing. The stored data keeps only what the screen draws
/// (the stop, its document type and its document); the error and the event name stay in Wms, behind the permission.
/// </summary>
internal sealed class WmsInAppConsumer(IServiceScopeFactory scopeFactory, ILogger<WmsInAppConsumer> logger)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    internal const string InventoryEventStoppedEvent = "wms.inventory.event-stopped.v1";

    protected override string Consumer => "notifications.in-app.wms";

    protected override IReadOnlyCollection<string> EventNames => [InventoryEventStoppedEvent];

    protected override Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var stopId = root.GetProperty("stopId").GetGuid();
        var entry = InAppNotification.Create(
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

        IReadOnlyList<InAppNotification> entries = [entry];
        return Task.FromResult(entries);
    }
}
