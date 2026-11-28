using System.Text.Json;
using Modules.Notifications.Domain;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec WMS 2026-11-28 §2: <c>wms.inventory.event-stopped.v1</c> becomes one bell entry for the member Wms chose (the producer writes one
/// message per member holding <c>wms.inventory.events.manage</c>). The key is the stop, so a message Wms republishes changes nothing.
/// </summary>
public sealed class InAppWmsTests
{
    private const string Consumer = "notifications.in-app.wms";
    private const string StoppedEvent = "wms.inventory.event-stopped.v1";

    private static string StoppedPayload(Guid tenantId, Guid memberId, Guid stopId, string documentType, Guid documentId) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            memberId,
            stopId,
            documentType,
            documentId,
            eventName = "quotations.order.created.v1",
            stoppedAt = DateTimeOffset.UtcNow,
        });

    [Fact]
    public async Task ConsumerMapsEventStoppedToWmsInventoryEventStopped()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var stopId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(
            database.GetConnectionString(), StoppedEvent, StoppedPayload(tenantId, owner, stopId, "Order", documentId));

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        Assert.Equal(owner, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.WmsInventoryEventStopped), entry.Kind);
        Assert.Equal(stopId, entry.ResourceId);
        Assert.Equal(stopId, entry.Data.GetProperty("stopId").GetGuid());
        Assert.Equal("Order", entry.Data.GetProperty("documentType").GetString());
        Assert.Equal(documentId, entry.Data.GetProperty("documentId").GetGuid());
        Assert.False(entry.Data.TryGetProperty("eventName", out _));
        Assert.Equal($"wms-inventory-event-stop:{stopId}", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        var notice = Assert.Single(publisher.Published);
        Assert.Equal((tenantId, owner, "notificationsChanged"), (notice.TenantId, notice.MemberId, notice.Kind));
    }

    [Fact]
    public async Task ConsumerDedupesTheSameStop()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var stopId = Guid.CreateVersion7();
        var payload = StoppedPayload(tenantId, owner, stopId, "PurchaseOrder", Guid.CreateVersion7());
        await InsertOutboxAsync(database.GetConnectionString(), StoppedEvent, payload);
        await InsertOutboxAsync(database.GetConnectionString(), StoppedEvent, payload);

        await DrainAsync(factory, Consumer);

        Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
    }

    [Fact]
    public async Task AStopOfAnotherDocumentIsAnotherEntry()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        await InsertOutboxAsync(
            database.GetConnectionString(), StoppedEvent, StoppedPayload(tenantId, owner, Guid.CreateVersion7(), "Order", Guid.CreateVersion7()));
        await InsertOutboxAsync(
            database.GetConnectionString(), StoppedEvent, StoppedPayload(tenantId, owner, Guid.CreateVersion7(), "PosSale", Guid.CreateVersion7()));

        await DrainAsync(factory, Consumer);

        Assert.Equal(2, (await EntriesAsync(database.GetConnectionString(), tenantId)).Count);
    }
}
