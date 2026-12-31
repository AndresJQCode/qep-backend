using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-12-04 (push de mensaje entrante) §2.5: a delivery for an inbound message names the conversation, never a task, and
/// has no bell entry (an inbound message does not write one).</summary>
public sealed class PushDeliveryDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ACreatedConversationDeliveryHasNoTaskAndNoEntry()
    {
        var tenant = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var conversation = Guid.CreateVersion7();

        var row = PushDelivery.CreateForConversation(tenant, member, conversation, "messaging-inbound:" + Guid.NewGuid(), Now);

        Assert.Equal(PushKinds.ConversationMessageReceived, row.Kind);
        Assert.Equal("ConversationMessageReceived", row.Kind);
        Assert.Equal((tenant, member, conversation), (row.TenantId, row.MemberId, row.ConversationId));
        Assert.Null(row.TaskId);
        Assert.Null(row.WarehouseId);
        Assert.Null(row.InAppNotificationId);
        Assert.Equal(PushDeliveryStatus.Pending, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Equal(Now, row.CreatedAt);
    }

    [Fact]
    public void ATaskDeliveryNamesNoConversation()
    {
        var task = Guid.CreateVersion7();
        var warehouse = Guid.CreateVersion7();

        var row = PushDelivery.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "WmsTaskAssigned", task, warehouse, null, "wms:" + Guid.NewGuid(), Now);

        Assert.Equal((task, warehouse), (row.TaskId, row.WarehouseId));
        Assert.Null(row.ConversationId);
    }

    // §2.4: a member who lost messaging.conversation.read between the row and the send. skip_reason is a varchar(32).
    [Fact]
    public void TheForbiddenReasonFitsItsColumn()
    {
        Assert.Equal("forbidden", PushSkipReasons.Forbidden);
        Assert.True(PushSkipReasons.Forbidden.Length <= 32);
    }

    // Spec 989: the member has devices, all of revoked sessions.
    [Fact]
    public void TheSessionRevokedReasonFitsItsColumn()
    {
        Assert.Equal("session_revoked", PushSkipReasons.SessionRevoked);
        Assert.True(PushSkipReasons.SessionRevoked.Length <= 32);
    }

    [Fact]
    public void ACreatedRestaurantDeliveryNamesOnlyTheCheck()
    {
        var tenant = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var check = Guid.CreateVersion7();

        var row = PushDelivery.CreateForRestaurantCheck(tenant, member, check, "restaurant-item-ready:" + Guid.NewGuid(), Now);

        Assert.Equal("RestaurantItemsReady", row.Kind);
        Assert.Equal((tenant, member, check), (row.TenantId, row.MemberId, row.RestaurantCheckId));
        Assert.Null(row.TaskId);
        Assert.Null(row.WarehouseId);
        Assert.Null(row.ConversationId);
        Assert.Null(row.InAppNotificationId);
        Assert.Equal(PushDeliveryStatus.Pending, row.Status);
        Assert.Equal(Now, row.CreatedAt);
    }

    // skip_reason is a varchar(32).
    [Fact]
    public void TheNothingReadyReasonFitsItsColumn()
    {
        Assert.Equal("nothing_ready", PushSkipReasons.NothingReady);
        Assert.True(PushSkipReasons.NothingReady.Length <= 32);
    }

    [Fact]
    public void AConversationDeliveryNeedsADedupeKey() =>
        Assert.Throws<ArgumentException>(() =>
            PushDelivery.CreateForConversation(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), " ", Now));
}
