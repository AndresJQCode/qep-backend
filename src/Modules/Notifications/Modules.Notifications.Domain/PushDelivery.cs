namespace Modules.Notifications.Domain;

/// <summary>Spec WMS 2026-11-28 §4.6: where a push delivery ends. Stored by name in a <c>varchar(16)</c>.</summary>
public enum PushDeliveryStatus
{
    Pending,
    Sent,
    Skipped,
    Failed,
}

/// <summary>Why the processor did not push; stored in <c>skip_reason</c> (also next to <c>Failed</c>, so the cause stays readable).</summary>
public static class PushSkipReasons
{
    public const string MemberInactive = "member_inactive";
    public const string ModuleOff = "module_off";

    /// <summary>Spec 2026-12-04 §2.4: the member no longer has the permission the push's kind needs (a conversation push needs
    /// <c>messaging.conversation.read</c>).</summary>
    public const string Forbidden = "forbidden";
    public const string Connected = "connected";
    public const string Read = "read";
    public const string NoDevice = "no_device";

    /// <summary>Spec 989: the member has devices, but all of them belong to revoked sessions.</summary>
    public const string SessionRevoked = "session_revoked";
    public const string AttemptsExhausted = "attempts_exhausted";
    public const string ProviderRejected = "provider_rejected";
    public const string AllDevicesDead = "all_devices_dead";

    /// <summary>Spec 982: the waiter has nothing left ready in that check (served, cancelled, released or charged).</summary>
    public const string NothingReady = "nothing_ready";
}

/// <summary>
/// The push kinds that are not a bell kind (<see cref="InAppNotificationKind"/>): stored in <c>push_deliveries.kind</c> and sent as the
/// FCM <c>kind</c>. Spec 2026-12-04 (push de mensaje entrante): an inbound message has no bell entry.
/// </summary>
public static class PushKinds
{
    public const string ConversationMessageReceived = "ConversationMessageReceived";

    /// <summary>Spec 982: the kitchen marked a waiter's item ready. No bell entry either.</summary>
    public const string RestaurantItemsReady = "RestaurantItemsReady";
}

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the push owed for one fact to one member. Rows are created by raw SQL
/// (<c>ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING</c>) in the same transaction as the bell entry they duplicate, so
/// <see cref="Create"/> is for tests and the processor's own bookkeeping. It carries only ids and the bell's kind: never business data.
/// Every transition is only valid from <see cref="PushDeliveryStatus.Pending"/>.
///
/// <para>A delivery names a task (<see cref="TaskId"/> and <see cref="WarehouseId"/>), a conversation
/// (<see cref="ConversationId"/>, spec 2026-12-04) or a restaurant check (<see cref="RestaurantCheckId"/>, spec 982);
/// <c>CK_push_deliveries_target</c> keeps a row with none of them out of the table.</para>
/// </summary>
public sealed class PushDelivery
{
    public const int KindMaxLength = 64;

    public const int DedupeKeyMaxLength = 128;

    private PushDelivery()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MemberId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    /// <summary><c>null</c> unless it is a task delivery.</summary>
    public Guid? TaskId { get; private set; }

    /// <summary><c>null</c> unless it is a task delivery.</summary>
    public Guid? WarehouseId { get; private set; }

    /// <summary>The conversation of an inbound message (spec 2026-12-04); <c>null</c> for a task delivery.</summary>
    public Guid? ConversationId { get; private set; }

    /// <summary>The restaurant check whose items are ready (spec 982); <c>null</c> otherwise. The table's name is never stored.</summary>
    public Guid? RestaurantCheckId { get; private set; }

    /// <summary><c>null</c> for a push-only notice (a free urgent task): there is no bell entry to read.</summary>
    public Guid? InAppNotificationId { get; private set; }

    public string DedupeKey { get; private set; } = string.Empty;

    public PushDeliveryStatus Status { get; private set; }

    public string? SkipReason { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset? ClaimedUntil { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static PushDelivery Create(
        Guid tenantId,
        Guid memberId,
        string kind,
        Guid taskId,
        Guid warehouseId,
        Guid? inAppNotificationId,
        string dedupeKey,
        DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(dedupeKey);
        return new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MemberId = memberId,
            Kind = kind,
            TaskId = taskId,
            WarehouseId = warehouseId,
            InAppNotificationId = inAppNotificationId,
            DedupeKey = dedupeKey,
            Status = PushDeliveryStatus.Pending,
            CreatedAt = createdAt,
        };
    }

    /// <summary>Spec 2026-12-04 §2.5: the push of an inbound message. It has no bell entry (an inbound message does not write one), so the
    /// app never gets a <c>notificationId</c> for it.</summary>
    public static PushDelivery CreateForConversation(
        Guid tenantId,
        Guid memberId,
        Guid conversationId,
        string dedupeKey,
        DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dedupeKey);
        return new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MemberId = memberId,
            Kind = PushKinds.ConversationMessageReceived,
            ConversationId = conversationId,
            InAppNotificationId = null,
            DedupeKey = dedupeKey,
            Status = PushDeliveryStatus.Pending,
            CreatedAt = createdAt,
        };
    }

    /// <summary>Spec 982: the push of a waiter's ready items. Push only, like a conversation's.</summary>
    public static PushDelivery CreateForRestaurantCheck(
        Guid tenantId,
        Guid memberId,
        Guid checkId,
        string dedupeKey,
        DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dedupeKey);
        return new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MemberId = memberId,
            Kind = PushKinds.RestaurantItemsReady,
            RestaurantCheckId = checkId,
            DedupeKey = dedupeKey,
            Status = PushDeliveryStatus.Pending,
            CreatedAt = createdAt,
        };
    }

    public void Sent(DateTimeOffset now) => Finish(PushDeliveryStatus.Sent, null, now);

    public void Skip(string reason, DateTimeOffset now) => Finish(PushDeliveryStatus.Skipped, reason, now);

    public void Fail(string reason, DateTimeOffset now) => Finish(PushDeliveryStatus.Failed, reason, now);

    /// <summary>A transient provider failure: the row stays <see cref="PushDeliveryStatus.Pending"/> and is claimed again once
    /// <paramref name="retryAt"/> passes. The attempt the claim counted is kept, so a provider that never recovers ends in
    /// <see cref="PushSkipReasons.AttemptsExhausted"/>.</summary>
    public void RetryAt(DateTimeOffset retryAt)
    {
        EnsurePending();
        ClaimedUntil = retryAt;
    }

    /// <summary>The member looked connected, but a phone that just left the app still does until the hub times it out: the row stays
    /// <see cref="PushDeliveryStatus.Pending"/> and is looked at again after <paramref name="until"/>. It gives back the attempt the claim
    /// counted (waiting for presence is not a failed send, so it never spends the provider's retries). Trello card 6WesunL9.</summary>
    public void DeferForPresence(DateTimeOffset until)
    {
        EnsurePending();
        ClaimedUntil = until;
        Attempts = Math.Max(0, Attempts - 1);
    }

    private void Finish(PushDeliveryStatus status, string? reason, DateTimeOffset now)
    {
        EnsurePending();
        if (status != PushDeliveryStatus.Sent)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        }

        Status = status;
        SkipReason = reason;
        ClaimedUntil = null;
        CompletedAt = now;
    }

    private void EnsurePending()
    {
        if (Status != PushDeliveryStatus.Pending)
        {
            throw new InvalidOperationException($"The delivery is {Status}; only a pending one changes.");
        }
    }
}
