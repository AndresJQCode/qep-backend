using System.Text.Json;
using Modules.Notifications.Domain;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec WMS 2026-11-28 §4.4: <c>wms.task.notice.v1</c> becomes one bell entry for the member Wms chose (the producer writes one message
/// per member). The key is <c>wms-task-notice:{eventId}</c>, the history event behind the notice, so a message Wms republishes changes
/// nothing and a later assignment of the same task is another notice.
/// </summary>
public sealed class InAppWmsTaskTests
{
    private const string Consumer = "notifications.in-app.wms";
    private const string NoticeEvent = "wms.task.notice.v1";

    private static string NoticePayload(Guid tenantId, Guid memberId, Guid taskId, string kind, Guid eventId, string number = "TSK-20261128-0001") =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            memberId,
            taskId,
            taskNumber = number,
            warehouseId = Guid.Parse("88888888-8888-8888-8888-888888888888"),
            kind,
            eventId,
        });

    [Theory]
    [InlineData("Assigned", nameof(InAppNotificationKind.WmsTaskAssigned))]
    [InlineData("Unassigned", nameof(InAppNotificationKind.WmsTaskUnassigned))]
    [InlineData("Urgent", nameof(InAppNotificationKind.WmsTaskUrgent))]
    public async Task WmsTaskNoticeCreatesOneEntryPerMember(string kind, string expectedKind)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var colleague = Guid.CreateVersion7();
        var taskId = Guid.CreateVersion7();
        var eventId = Guid.CreateVersion7();
        var first = await InsertOutboxAsync(
            database.GetConnectionString(), NoticeEvent, NoticePayload(tenantId, owner, taskId, kind, eventId));
        await InsertOutboxAsync(
            database.GetConnectionString(), NoticeEvent, NoticePayload(tenantId, colleague, taskId, kind, eventId));

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(database.GetConnectionString(), tenantId);
        Assert.Equal(2, entries.Count);
        var mine = entries.Single(entry => entry.MemberId == owner);
        Assert.Equal(expectedKind, mine.Kind);
        Assert.Equal(taskId, mine.ResourceId);
        Assert.Equal(first, mine.SourceMessageId);
        Assert.Equal($"wms-task-notice:{eventId}", mine.DedupeKey);
        Assert.Equal(taskId, mine.Data.GetProperty("taskId").GetGuid());
        Assert.Equal("TSK-20261128-0001", mine.Data.GetProperty("taskNumber").GetString());
        Assert.Equal(Guid.Parse("88888888-8888-8888-8888-888888888888"), mine.Data.GetProperty("warehouseId").GetGuid());
        Assert.Equal(3, mine.Data.EnumerateObject().Count());
        Assert.Contains(entries, entry => entry.MemberId == colleague);
    }

    [Fact]
    public async Task ARepublishedNoticeWritesNoSecondEntry()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var payload = NoticePayload(tenantId, owner, Guid.CreateVersion7(), "Assigned", Guid.CreateVersion7());
        await InsertOutboxAsync(database.GetConnectionString(), NoticeEvent, payload);
        await InsertOutboxAsync(database.GetConnectionString(), NoticeEvent, payload);

        await DrainAsync(factory, Consumer);

        Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
    }

    [Fact]
    public async Task ASecondAssignmentOfTheSameTaskIsAnotherEntry()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var taskId = Guid.CreateVersion7();
        await InsertOutboxAsync(
            database.GetConnectionString(), NoticeEvent, NoticePayload(tenantId, owner, taskId, "Assigned", Guid.CreateVersion7()));
        await InsertOutboxAsync(
            database.GetConnectionString(), NoticeEvent, NoticePayload(tenantId, owner, taskId, "Assigned", Guid.CreateVersion7()));

        await DrainAsync(factory, Consumer);

        Assert.Equal(2, (await EntriesAsync(database.GetConnectionString(), tenantId)).Count);
    }

    [Fact]
    public async Task TaskNoticeEntryAnnouncesNotificationsChanged()
    {
        await using var database = await StartDatabaseAsync();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(database.GetConnectionString(), publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        await InsertOutboxAsync(
            database.GetConnectionString(), NoticeEvent,
            NoticePayload(tenantId, owner, Guid.CreateVersion7(), "Assigned", Guid.CreateVersion7()));

        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(database.GetConnectionString(), tenantId));
        var notice = Assert.Single(publisher.Published);
        Assert.Equal((tenantId, owner, "notificationsChanged"), (notice.TenantId, notice.MemberId, notice.Kind));
        Assert.Equal(entry.Id, notice.Payload.GetProperty("notificationId").GetGuid());
    }

    [Fact]
    public async Task NoticeOlderThan24HoursIsNotClaimed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var message = await InsertOutboxAsync(
            database.GetConnectionString(), NoticeEvent,
            NoticePayload(tenantId, owner, Guid.CreateVersion7(), "Assigned", Guid.CreateVersion7()),
            DateTimeOffset.UtcNow.AddHours(-25));

        await DrainAsync(factory, Consumer);

        Assert.Null(await FindInboxAsync(database.GetConnectionString(), Consumer, message));
        Assert.Empty(await EntriesAsync(database.GetConnectionString(), tenantId));
    }

    [Fact]
    public async Task ANoticeOfAKindThisVersionDoesNotKnowIsProcessedWithoutAnEntry()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var message = await InsertOutboxAsync(
            database.GetConnectionString(), NoticeEvent,
            NoticePayload(tenantId, owner, Guid.CreateVersion7(), "SomethingNew", Guid.CreateVersion7()));

        await DrainAsync(factory, Consumer);

        Assert.Empty(await EntriesAsync(database.GetConnectionString(), tenantId));
        var inbox = await FindInboxAsync(database.GetConnectionString(), Consumer, message);
        Assert.NotNull(inbox);
    }
}
