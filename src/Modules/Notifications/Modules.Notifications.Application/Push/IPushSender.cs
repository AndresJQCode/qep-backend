namespace Modules.Notifications.Application;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: what a push carries. Data only, never business data: ids and the kind (the app asks the API for the rest with
/// its own authorization). <paramref name="Kind"/> is the bell's (<c>WmsTaskAssigned</c>…); <paramref name="NotificationId"/> is the bell
/// entry the push duplicates, or <c>null</c> for a push-only notice (the app then dedupes by <c>taskId:kind</c>).
///
/// <para>Spec 2026-12-04 (push de mensaje entrante) §2.5: a push names either a task (<paramref name="TaskId"/> and
/// <paramref name="WarehouseId"/>) or a conversation (<paramref name="ConversationId"/>); the FCM adapter rejects any other shape.
/// <paramref name="ContactName"/> is the only free text a push carries (the title of an inbound message's notice), resolved when sending
/// and never stored nor logged.</para>
///
/// <para>Spec 982: or a restaurant check (<paramref name="CheckId"/>), with the table's current name in <paramref name="TableName"/>,
/// under the same rule as the contact's name. Its <c>ToString</c> carries both, so a whole message is never logged.</para>
/// </summary>
public sealed record PushMessage(
    string Kind,
    Guid TenantId,
    Guid? TaskId,
    Guid? WarehouseId,
    Guid? NotificationId,
    Guid? ConversationId = null,
    string? ContactName = null,
    Guid? CheckId = null,
    string? TableName = null);

/// <summary>What the provider said about one device token.</summary>
public enum PushTokenResult
{
    /// <summary>The provider accepted the message for this token.</summary>
    Accepted,

    /// <summary>The token is dead or never was one (unregistered, malformed, another sender): the device is deleted.</summary>
    DeleteDevice,

    /// <summary>A transient failure (provider unavailable, quota, network): the delivery is retried through its claim.</summary>
    Retry,

    /// <summary>Configuration (an invalid credential, a rejected sender): retrying cannot help and it is logged as an error.</summary>
    Failed,
}

/// <summary>
/// Sends one push to one device token. Adapters (FCM in production, a log channel in development) never leak the provider's types to the
/// processor, and never log the token: it is a credential to push to the device. Like <see cref="IEmailChannel"/>, a port with one
/// implementation chosen by <c>Notifications:Push:Provider</c>.
/// </summary>
public interface IPushSender
{
    Task<PushTokenResult> SendAsync(PushMessage message, string token, CancellationToken cancellationToken);
}

/// <summary>Spec §4.6: the membership and the module behind a delivery, asked right before sending. Implemented in Bootstrapper
/// (Notifications references neither Tenancy.Infrastructure nor Wms). Spec 2026-12-04 §2.4: what is checked depends on the push's
/// <c>kind</c>: a task push needs the <c>wms</c> module; a conversation push needs <c>messaging</c> and <c>messaging.conversation.read</c>;
/// a restaurant one (spec 982), <c>restaurant</c> and <c>restaurant.table.serve</c>.</summary>
public interface IPushRecipientGate
{
    /// <summary><c>null</c> when the push may go; otherwise the skip reason (<c>member_inactive</c>, <c>module_off</c> or
    /// <c>forbidden</c>). A kind the gate does not know is checked as a task push.</summary>
    Task<string?> SkipReasonAsync(Guid tenantId, Guid memberId, string kind, CancellationToken cancellationToken);

    /// <summary>Spec 2026-12-04 §2.3: the active memberships of the tenant that can read conversations (<c>messaging.conversation.read</c>),
    /// the recipients of an inbound message nobody is assigned to. There are no permissions by connection, so it is every reader of the
    /// tenant (P-2), the same audience as the live notice of the inbox.</summary>
    Task<IReadOnlyList<Guid>> ListConversationReadersAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Spec 982: the current name of the table when that member still has a ready item of their own in that open check;
    /// <c>null</c> when there is nothing left to pick up. A failure propagates: without it the push cannot be known to be true.</summary>
    Task<PushReadyTable?> FindReadyTableAsync(Guid tenantId, Guid memberId, Guid checkId, CancellationToken cancellationToken);
}

/// <summary>The table a waiter's ready items are at. <paramref name="TableName"/> is free text: never stored nor logged.</summary>
public sealed record PushReadyTable(string TableName);
