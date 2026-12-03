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
}
