using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Push;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: what each FCM error means for the device. A dead token (<c>UNREGISTERED</c>, a malformed one, another
/// sender's) is deleted; a transient failure is retried through the claim; configuration (<c>THIRD_PARTY_AUTH_ERROR</c>, an invalid
/// credential) cannot be fixed by retrying. The payload is fixed and ours, so an <c>INVALID_ARGUMENT</c> is the token.
/// </summary>
internal static class FcmErrorMapper
{
    internal static PushTokenResult Map(MessagingErrorCode? code, ErrorCode errorCode) =>
        code switch
        {
            MessagingErrorCode.Unregistered or MessagingErrorCode.SenderIdMismatch or MessagingErrorCode.InvalidArgument =>
                PushTokenResult.DeleteDevice,
            MessagingErrorCode.Unavailable or MessagingErrorCode.Internal or MessagingErrorCode.QuotaExceeded => PushTokenResult.Retry,
            MessagingErrorCode.ThirdPartyAuthError => PushTokenResult.Failed,
            _ => errorCode is ErrorCode.Unauthenticated or ErrorCode.PermissionDenied ? PushTokenResult.Failed : PushTokenResult.Retry,
        };
}
