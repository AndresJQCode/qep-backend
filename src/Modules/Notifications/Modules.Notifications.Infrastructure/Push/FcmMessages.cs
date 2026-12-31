using System.Text.RegularExpressions;
using FirebaseAdmin.Messaging;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Push;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the FCM HTTP v1 message. <b>No</b> <c>notification</c> block: the app draws the text from its own data
/// (a notification block would show something without the app deciding, and carry text the backend cannot know). High priority, or a
/// data-only message may not wake the app in Doze; a 30 minute ttl (a «you were assigned» from hours ago is noise, the bell keeps it)
/// and the task as collapse key, so a second notice about the same task replaces the first on a device that was offline.
/// <c>notificationId</c> is left out when there is no bell entry.
///
/// <para>Spec 2026-12-04 (push de mensaje entrante) §3: an inbound message's push carries <c>kind</c>, <c>tenantId</c>,
/// <c>conversationId</c> and, only when there is one, <c>contactName</c>; never a task, a bell entry or the message text. It lives
/// <see cref="ConversationTimeToLive"/> and collapses by conversation, so a phone back online gets one notice per chat, the last.</para>
///
/// <para>Spec 982: the push of a waiter's ready items carries <c>kind</c>, <c>tenantId</c>, <c>checkId</c> and always <c>tableName</c>.
/// It lives <see cref="RestaurantTimeToLive"/> and collapses by check.</para>
/// </summary>
internal static partial class FcmMessages
{
    internal static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(30);

    /// <summary>Longer than a task's: a customer without an answer is still waiting. Past an hour it is no longer «they just wrote to you»
    /// (the inbox shows the unread ones).</summary>
    internal static readonly TimeSpan ConversationTimeToLive = TimeSpan.FromHours(1);

    /// <summary>The contact name is the only free text in the body. <see cref="FcmErrorMapper"/> deletes the device on
    /// <c>INVALID_ARGUMENT</c> because it assumes a fixed body of ours, so the name is kept short and on one line.</summary>
    internal const int ContactNameMaxLength = 100;

    /// <summary>Short: a phone back online half an hour later would announce plates already served, and FCM does not re-check.</summary>
    internal static readonly TimeSpan RestaurantTimeToLive = TimeSpan.FromMinutes(10);

    internal const int TableNameMaxLength = 40;

    /// <summary>The app drops an incomplete message, so an empty name still names a table.</summary>
    internal const string TableNameFallback = "Mesa";

    internal static Message Build(PushMessage message, string token)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        return message switch
        {
            { TaskId: { } taskId, WarehouseId: { } warehouseId, CheckId: null } => ForTask(message, taskId, warehouseId, token),
            { TaskId: null, WarehouseId: null, ConversationId: { } conversationId, CheckId: null } =>
                ForConversation(message, conversationId, token),
            { TaskId: null, WarehouseId: null, ConversationId: null, CheckId: { } checkId } =>
                ForRestaurantCheck(message, checkId, token),
            _ => throw new ArgumentException(
                "A push names a task and its warehouse, a conversation or a restaurant check.", nameof(message)),
        };
    }

    private static Message ForTask(PushMessage message, Guid taskId, Guid warehouseId, string token)
    {
        var data = new Dictionary<string, string>
        {
            ["kind"] = message.Kind,
            ["tenantId"] = message.TenantId.ToString("D"),
            ["taskId"] = taskId.ToString("D"),
            ["warehouseId"] = warehouseId.ToString("D"),
        };
        if (message.NotificationId is { } notificationId)
        {
            data["notificationId"] = notificationId.ToString("D");
        }

        return Addressed(token, data, TimeToLive, taskId);
    }

    private static Message ForConversation(PushMessage message, Guid conversationId, string token)
    {
        var data = new Dictionary<string, string>
        {
            ["kind"] = message.Kind,
            ["tenantId"] = message.TenantId.ToString("D"),
            ["conversationId"] = conversationId.ToString("D"),
        };
        if (OneLine(message.ContactName, ContactNameMaxLength) is { Length: > 0 } contactName)
        {
            data["contactName"] = contactName;
        }

        return Addressed(token, data, ConversationTimeToLive, conversationId);
    }

    private static Message ForRestaurantCheck(PushMessage message, Guid checkId, string token)
    {
        var tableName = OneLine(message.TableName, TableNameMaxLength);
        var data = new Dictionary<string, string>
        {
            ["kind"] = message.Kind,
            ["tenantId"] = message.TenantId.ToString("D"),
            ["checkId"] = checkId.ToString("D"),
            ["tableName"] = tableName.Length > 0 ? tableName : TableNameFallback,
        };

        return Addressed(token, data, RestaurantTimeToLive, checkId);
    }

    private static Message Addressed(string token, Dictionary<string, string> data, TimeSpan timeToLive, Guid collapseKey)
    {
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
                TimeToLive = timeToLive,
                CollapseKey = collapseKey.ToString("D"),
            },
        };
#pragma warning restore CS0618
    }

    // The same «one line» rule as the WhatsApp templates (TaskNoticeWhatsAppSender.OneLine, in Bootstrapper, which this module cannot
    // reference): any run of whitespace becomes one space. Cut at maxLength without splitting a surrogate pair.
    private static string OneLine(string? value, int maxLength)
    {
        if (value is null)
        {
            return string.Empty;
        }

        var oneLine = Whitespace().Replace(value, " ").Trim();
        if (oneLine.Length <= maxLength)
        {
            return oneLine;
        }

        var length = char.IsHighSurrogate(oneLine[maxLength - 1]) ? maxLength - 1 : maxLength;
        return oneLine[..length].TrimEnd();
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
