using FirebaseAdmin.Messaging;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Push;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the FCM HTTP v1 message. <b>No</b> <c>notification</c> block: the app draws the text from its own data
/// (a notification block would show something without the app deciding, and carry text the backend cannot know). High priority, or a
/// data-only message may not wake the app in Doze; a 30 minute ttl (a «you were assigned» from hours ago is noise, the bell keeps it)
/// and the task as collapse key, so a second notice about the same task replaces the first on a device that was offline.
/// <c>notificationId</c> is left out when there is no bell entry.
/// </summary>
internal static class FcmMessages
{
    internal static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(30);

    internal static Message Build(PushMessage message, string token)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        var data = new Dictionary<string, string>
        {
            ["kind"] = message.Kind,
            ["tenantId"] = message.TenantId.ToString("D"),
            ["taskId"] = message.TaskId.ToString("D"),
            ["warehouseId"] = message.WarehouseId.ToString("D"),
        };
        if (message.NotificationId is { } notificationId)
        {
            data["notificationId"] = notificationId.ToString("D");
        }

        // Message.Token is marked obsolete in FirebaseAdmin 3.7.1 («Use Fid instead»), but what the app registers is the FCM registration
        // token, not a Firebase installation id (Fid), and the registry stores exactly that: it is still the field that addresses it.
#pragma warning disable CS0618
        return new Message
        {
            Token = token,
            Data = data,
            Android = new AndroidConfig
            {
                Priority = Priority.High,
                TimeToLive = TimeToLive,
                CollapseKey = message.TaskId.ToString("D"),
            },
        };
#pragma warning restore CS0618
    }
}
