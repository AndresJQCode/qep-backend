using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Push;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the FCM adapter (HTTP v1 through the Firebase Admin SDK). <c>FirebaseApp</c> is process state in memory and
/// touches no database, so it is created when this singleton is built, never inside <c>RunUnderStartupLockAsync</c> (that lock is for
/// initializations that write to the database); it is per pod by design (<c>MultiReplicaInventory</c>, <c>PerPodByDesign</c>).
/// A credential that does not parse does not stop the host: every send then answers <see cref="PushTokenResult.Failed"/> and logs an
/// error, because configuration is the one thing retrying cannot fix. The token and the service account are never logged.
/// </summary>
internal sealed partial class FcmPushSender : IPushSender
{
    internal const string AppName = "qep-push";

    private readonly ILogger<FcmPushSender> _logger;
    private readonly FirebaseMessaging? _messaging;

    public FcmPushSender(IOptions<NotificationsOptions> options, ILogger<FcmPushSender> logger)
    {
        _logger = logger;
        var fcm = options.Value.Push.Fcm;
        try
        {
            var app = FirebaseApp.GetInstance(AppName) ?? FirebaseApp.Create(
                new AppOptions
                {
                    Credential = CredentialFactory.FromJson<ServiceAccountCredential>(fcm.ServiceAccountJson).ToGoogleCredential(),
                    ProjectId = fcm.ProjectId,
                },
                AppName);
            _messaging = FirebaseMessaging.GetMessaging(app);
        }
        catch (Exception exception)
        {
            LogCredentialInvalid(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The FCM credential could not be loaded ({ExceptionType}); no push will be sent until Notifications:Push:Fcm is fixed.")]
    private static partial void LogCredentialInvalid(ILogger logger, string exceptionType);

    // Ids only (task or conversation): never the token nor the contact name of a conversation push.
    [LoggerMessage(Level = LogLevel.Error, Message = "FCM rejected the configuration ({ErrorCode}); the push of task {TaskId} / conversation {ConversationId} / check {CheckId} is failed, not retried.")]
    private static partial void LogConfigurationRejected(
        ILogger logger, string errorCode, Guid? taskId, Guid? conversationId, Guid? checkId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "FCM failed for task {TaskId} / conversation {ConversationId} / check {CheckId} ({ErrorCode}); {Result}.")]
    private static partial void LogSendFailed(
        ILogger logger, Guid? taskId, Guid? conversationId, Guid? checkId, string errorCode, PushTokenResult result);

    [LoggerMessage(Level = LogLevel.Warning, Message = "FCM could not be reached for task {TaskId} / conversation {ConversationId} / check {CheckId} ({ExceptionType}); it is retried.")]
    private static partial void LogNetworkFailed(
        ILogger logger, Guid? taskId, Guid? conversationId, Guid? checkId, string exceptionType);

    public async Task<PushTokenResult> SendAsync(PushMessage message, string token, CancellationToken cancellationToken)
    {
        if (_messaging is null)
        {
            return PushTokenResult.Failed;
        }

        try
        {
            await _messaging.SendAsync(FcmMessages.Build(message, token), cancellationToken);
            return PushTokenResult.Accepted;
        }
        catch (FirebaseMessagingException exception)
        {
            var result = FcmErrorMapper.Map(exception.MessagingErrorCode, exception.ErrorCode);
            var code = exception.MessagingErrorCode?.ToString() ?? exception.ErrorCode.ToString();
            if (result == PushTokenResult.Failed)
            {
                LogConfigurationRejected(_logger, code, message.TaskId, message.ConversationId, message.CheckId);
            }
            else
            {
                LogSendFailed(_logger, message.TaskId, message.ConversationId, message.CheckId, code, result);
            }

            return result;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or TimeoutException
            && !cancellationToken.IsCancellationRequested)
        {
            LogNetworkFailed(_logger, message.TaskId, message.ConversationId, message.CheckId, exception.GetType().Name);
            return PushTokenResult.Retry;
        }
    }
}
