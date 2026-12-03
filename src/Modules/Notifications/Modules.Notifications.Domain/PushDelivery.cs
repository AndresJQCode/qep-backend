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
    public const string Connected = "connected";
    public const string Read = "read";
    public const string NoDevice = "no_device";
    public const string AttemptsExhausted = "attempts_exhausted";
    public const string ProviderRejected = "provider_rejected";
    public const string AllDevicesDead = "all_devices_dead";
}

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the push owed for one fact to one member. Rows are created by raw SQL
/// (<c>ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING</c>) in the same transaction as the bell entry they duplicate, so
/// <see cref="Create"/> is for tests and the processor's own bookkeeping. It carries only ids and the bell's kind: never business data.
/// Every transition is only valid from <see cref="PushDeliveryStatus.Pending"/>.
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

    public Guid TaskId { get; private set; }

    public Guid WarehouseId { get; private set; }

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
