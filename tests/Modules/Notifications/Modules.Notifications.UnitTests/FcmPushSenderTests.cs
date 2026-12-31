using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Push;

namespace Modules.Notifications.UnitTests;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the FCM message carries data only (never a <c>notification</c> block, never business data), with high
/// priority so Doze wakes the app, a 30 minute ttl and the task as collapse key; and each FCM error maps to what the processor does
/// with the device (delete it, retry through the claim, or fail as configuration).
/// </summary>
public sealed class FcmPushSenderTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Task = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Warehouse = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Notification = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Conversation = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Check = Guid.Parse("66666666-6666-6666-6666-666666666666");

    [Fact]
    public void FcmMessageIsDataOnlyWithHighPriority()
    {
        var message = FcmMessages.Build(new PushMessage("WmsTaskAssigned", Tenant, Task, Warehouse, Notification), "token-1");

#pragma warning disable CS0618 // Message.Token is the registration token the app registers; see FcmMessages.
        Assert.Equal("token-1", message.Token);
#pragma warning restore CS0618
        Assert.Null(message.Notification);
        Assert.Equal(Priority.High, message.Android!.Priority);
        Assert.Equal(TimeSpan.FromMinutes(30), message.Android.TimeToLive);
        Assert.Equal(Task.ToString("D"), message.Android.CollapseKey);
        Assert.Null(message.Android.Notification);
        Assert.Equal(5, message.Data!.Count);
        Assert.Equal("WmsTaskAssigned", message.Data["kind"]);
        Assert.Equal(Tenant.ToString("D"), message.Data["tenantId"]);
        Assert.Equal(Task.ToString("D"), message.Data["taskId"]);
        Assert.Equal(Warehouse.ToString("D"), message.Data["warehouseId"]);
        Assert.Equal(Notification.ToString("D"), message.Data["notificationId"]);
    }

    [Fact]
    public void FcmMessageOmitsNotificationIdWhenThereIsNone()
    {
        var message = FcmMessages.Build(new PushMessage("WmsTaskUrgent", Tenant, Task, Warehouse, null), "token-1");

        Assert.Equal(4, message.Data!.Count);
        Assert.False(message.Data.ContainsKey("notificationId"));
    }

    // Spec 2026-12-04 (push de mensaje entrante) §3: the inbound message's push names the conversation and, if there is one, the contact;
    // never a task, a bell entry or the message text.
    [Fact]
    public void FcmConversationMessageIsDataOnlyWithConversationFields()
    {
        var message = FcmMessages.Build(ConversationPush("Ana Pérez"), "token-1");

        Assert.Null(message.Notification);
        Assert.Null(message.Android!.Notification);
        Assert.Equal(Priority.High, message.Android.Priority);
        Assert.Equal(
            ["contactName", "conversationId", "kind", "tenantId"],
            message.Data!.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("ConversationMessageReceived", message.Data["kind"]);
        Assert.Equal(Tenant.ToString("D"), message.Data["tenantId"]);
        Assert.Equal(Conversation.ToString("D"), message.Data["conversationId"]);
        Assert.Equal("Ana Pérez", message.Data["contactName"]);
    }

    [Fact]
    public void FcmConversationMessageCollapsesByConversationForOneHour()
    {
        var message = FcmMessages.Build(ConversationPush("Ana"), "token-1");

        Assert.Equal(Conversation.ToString("D"), message.Android!.CollapseKey);
        Assert.Equal(TimeSpan.FromHours(1), message.Android.TimeToLive);
        Assert.Equal(TimeSpan.FromHours(1), FcmMessages.ConversationTimeToLive);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FcmConversationMessageOmitsContactNameWhenThereIsNone(string? name)
    {
        var message = FcmMessages.Build(ConversationPush(name), "token-1");

        Assert.False(message.Data!.ContainsKey("contactName"));
        Assert.Equal(3, message.Data.Count);
    }

    [Fact]
    public void FcmConversationMessageKeepsTheContactNameOnOneLineAndShort()
    {
        var multiline = FcmMessages.Build(ConversationPush("Ana\r\nPérez\nGómez"), "token-1");
        var longName = FcmMessages.Build(ConversationPush(new string('a', 150)), "token-1");

        // A cut in the middle of an emoji would leave half a surrogate pair, which FCM could refuse as INVALID_ARGUMENT (and that deletes
        // the device).
        var emojiAtTheCut = FcmMessages.Build(ConversationPush(new string('a', 99) + "\U0001F600 más"), "token-1");

        Assert.Equal("Ana Pérez Gómez", multiline.Data!["contactName"]);
        Assert.Equal(new string('a', 100), longName.Data!["contactName"]);
        Assert.Equal(new string('a', 99), emojiAtTheCut.Data!["contactName"]);
    }

    [Fact]
    public void FcmMessageWithoutTaskOrConversationIsRejected()
    {
        Assert.Throws<ArgumentException>(() => FcmMessages.Build(new PushMessage("WmsTaskAssigned", Tenant, null, null, null), "token-1"));
        Assert.Throws<ArgumentException>(() => FcmMessages.Build(new PushMessage("WmsTaskAssigned", Tenant, Task, null, null), "token-1"));
    }

    [Fact]
    public void FcmRestaurantMessageCarriesTheApprovedContract()
    {
        var message = FcmMessages.Build(RestaurantPush("Mesa 7"), "token-1");

        Assert.Equal(
            ["checkId", "kind", "tableName", "tenantId"], message.Data!.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Check.ToString("D"), message.Data["checkId"]);
        Assert.Equal("RestaurantItemsReady", message.Data["kind"]);
        Assert.Equal("Mesa 7", message.Data["tableName"]);
        Assert.Equal(Tenant.ToString("D"), message.Data["tenantId"]);
        Assert.Null(message.Notification);
        Assert.Equal(Priority.High, message.Android!.Priority);
        Assert.Equal(Check.ToString("D"), message.Android.CollapseKey);
        Assert.Equal(TimeSpan.FromMinutes(10), message.Android.TimeToLive);
    }

    [Fact]
    public void FcmRestaurantMessageKeepsTheTableNameOnOneLineAndShort()
    {
        var multiline = FcmMessages.Build(RestaurantPush("Mesa\r\n7"), "token-1");
        var longName = FcmMessages.Build(RestaurantPush(new string('a', 60)), "token-1");
        var emojiAtTheCut = FcmMessages.Build(RestaurantPush(new string('a', 39) + "\U0001F600"), "token-1");

        Assert.Equal("Mesa 7", multiline.Data!["tableName"]);
        Assert.Equal(new string('a', 40), longName.Data!["tableName"]);
        Assert.Equal(new string('a', 39), emojiAtTheCut.Data!["tableName"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FcmRestaurantMessageAlwaysNamesATable(string? name)
    {
        var message = FcmMessages.Build(RestaurantPush(name), "token-1");

        Assert.Equal("Mesa", message.Data!["tableName"]);
    }

    [Fact]
    public void FcmMessageWithTwoTargetsIsRejected()
    {
        Assert.Throws<ArgumentException>(() => FcmMessages.Build(
            new PushMessage("RestaurantItemsReady", Tenant, Task, Warehouse, null, CheckId: Check), "token-1"));
        Assert.Throws<ArgumentException>(() => FcmMessages.Build(
            new PushMessage("RestaurantItemsReady", Tenant, null, null, null, Conversation, CheckId: Check), "token-1"));
    }

    private static PushMessage RestaurantPush(string? tableName) =>
        new("RestaurantItemsReady", Tenant, null, null, null, CheckId: Check, TableName: tableName);

    [Theory]
    [InlineData(MessagingErrorCode.Unregistered, ErrorCode.NotFound, PushTokenResult.DeleteDevice)]
    [InlineData(MessagingErrorCode.SenderIdMismatch, ErrorCode.PermissionDenied, PushTokenResult.DeleteDevice)]
    [InlineData(MessagingErrorCode.InvalidArgument, ErrorCode.InvalidArgument, PushTokenResult.DeleteDevice)]
    [InlineData(MessagingErrorCode.Unavailable, ErrorCode.Unavailable, PushTokenResult.Retry)]
    [InlineData(MessagingErrorCode.Internal, ErrorCode.Internal, PushTokenResult.Retry)]
    [InlineData(MessagingErrorCode.QuotaExceeded, ErrorCode.ResourceExhausted, PushTokenResult.Retry)]
    [InlineData(MessagingErrorCode.ThirdPartyAuthError, ErrorCode.Unauthenticated, PushTokenResult.Failed)]
    public void FcmErrorMapperDeletesUnregisteredAndKeepsTransientOnes(
        MessagingErrorCode code, ErrorCode errorCode, PushTokenResult expected) =>
        Assert.Equal(expected, FcmErrorMapper.Map(code, errorCode));

    [Fact]
    public void AnErrorWithoutAMessagingCodeFollowsItsHttpClassAndAUnknownOneRetries()
    {
        Assert.Equal(PushTokenResult.Failed, FcmErrorMapper.Map(null, ErrorCode.Unauthenticated));
        Assert.Equal(PushTokenResult.Failed, FcmErrorMapper.Map(null, ErrorCode.PermissionDenied));
        Assert.Equal(PushTokenResult.Retry, FcmErrorMapper.Map(null, ErrorCode.Unavailable));
        Assert.Equal(PushTokenResult.Retry, FcmErrorMapper.Map(null, ErrorCode.Unknown));
    }

    private static PushMessage ConversationPush(string? contactName) =>
        new("ConversationMessageReceived", Tenant, null, null, null, Conversation, contactName);
}
