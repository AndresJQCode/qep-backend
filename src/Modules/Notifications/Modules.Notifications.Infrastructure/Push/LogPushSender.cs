using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Push;

/// <summary>Spec WMS 2026-11-28 §4.6: the development sender (<c>Provider = log</c>). It records that a push would go, with ids, and sends
/// nothing; never the token. Production rejects it (<c>NotificationsOptionsValidator</c>).</summary>
internal sealed partial class LogPushSender(ILogger<LogPushSender> logger) : IPushSender
{
    // Ids only: the contact name of a conversation push and the table name of a restaurant one are never logged.
    [LoggerMessage(Level = LogLevel.Information, Message = "Push {Kind} for task {TaskId} / conversation {ConversationId} / check {CheckId} of tenant {TenantId} would be sent (log provider).")]
    private static partial void LogPush(ILogger logger, string kind, Guid? taskId, Guid? conversationId, Guid? checkId, Guid tenantId);

    public Task<PushTokenResult> SendAsync(PushMessage message, string token, CancellationToken cancellationToken)
    {
        LogPush(logger, message.Kind, message.TaskId, message.ConversationId, message.CheckId, message.TenantId);
        return Task.FromResult(PushTokenResult.Accepted);
    }
}
