using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;
using Modules.Tenancy.Application;

namespace Modules.Notifications.Infrastructure.Push;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: one pass of the push. It is <b>not</b> a hosted service: <see cref="Messaging.NotificationsDeliveryWorker"/>
/// drains it in its own loop, after the bell's consumers, so a row written in this loop is sent in the same one. Like
/// <see cref="TaskNotices.TaskNoticeEscalationProcessor"/> it claims rows in SQL (<c>FOR UPDATE SKIP LOCKED</c> and a lease of
/// <see cref="Lease"/>, so two replicas never take the same one), counts the attempt at claim time and re-checks right before sending:
/// the membership, the module and, by kind, the permission (<see cref="IPushRecipientGate"/>), for a restaurant delivery whether the
/// waiter still has something ready (spec 982; a failed read is not caught: the row keeps its claim), whether the member has QEP open (only for
/// deliveries with a bell entry or a conversation; a failure to ask counts as «not connected»: a repeated push is a nuisance, one that never goes out defeats the feature), whether the bell entry was already read, and
/// whether there is any device, and whether the session that registered each one was revoked (spec 989, <see cref="IPushDeviceSessions"/>,
/// asked on every attempt after presence; a failed read is not caught: the row keeps its claim). It never sends to a device of another
/// member: devices are read by tenant and member. A crash between the
/// send and the save can repeat a push; the app absorbs it (same tag), and FCM does not dedupe.
///
/// <para>A row of a tenant with a requested deletion (<see cref="ITenantDeletionState"/>, no cache) is left untouched, before anything else, and
/// its tenant is left out of the claim for the rest of the pass so it cannot fill the batches of the others (<see cref="LeasedClaimLoop"/>, which
/// also takes a fresh lease on every lap).</para>
///
/// <para>A row that throws is logged, keeps its claim (retried after the lease, up to <see cref="MaxAttempts"/>) and never stops the
/// others. With <c>Provider = off</c> no row is ever written and this does nothing.</para>
/// </summary>
internal partial class PushDeliveryProcessor(IServiceScopeFactory scopeFactory, ILogger<PushDeliveryProcessor> logger)
{
    internal const int BatchSize = 20;

    internal const int MaxAttempts = 3;

    internal static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    /// <summary>How long a row that FCM could not take waits before the claim can take it again, per attempt already used.</summary>
    internal static readonly TimeSpan RetryStep = TimeSpan.FromSeconds(30);

    /// <summary>When a member connected at the first look is looked at again, counted from the row's <c>created_at</c>: longer than the
    /// hub's client timeout (30 s by default), measured 21 to 29 s on a phone with battery saver. The delivery worker's loop wakes at
    /// least every 30 s (the outbox doorbell's safety net), so the second look lands between 45 and about 75 s.</summary>
    internal static readonly TimeSpan PresenceRecheck = TimeSpan.FromSeconds(45);

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Push delivery {DeliveryId} failed; it is retried after the lease.")]
    private static partial void LogRowFailed(ILogger logger, Guid deliveryId, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Push delivery {DeliveryId} could not read the member presence; it is treated as not connected.")]
    private static partial void LogPresenceFailed(ILogger logger, Guid deliveryId, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Push delivery {DeliveryId} deleted {Count} dead devices of member {MemberId}.")]
    private static partial void LogDevicesDeleted(ILogger logger, Guid deliveryId, int count, Guid memberId);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Push delivery {DeliveryId} could not read the contact name; it is sent without it.")]
    private static partial void LogContactNameFailed(ILogger logger, Guid deliveryId, Exception exception);

    /// <summary>Called by the loop of the delivery worker and, directly, by the tests. Virtual so the loop tests can count drains without a
    /// database. <c>true</c> when the batch came full: there may be more.</summary>
    internal virtual async Task<bool> DrainAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
        return await RunAsync(scope.ServiceProvider, now, cancellationToken) == BatchSize;
    }

    /// <returns>How many rows the last claim of this pass took; a full batch means there may be more. Internal for the tests, which pass their own clock.</returns>
    internal async Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await RunAsync(scope.ServiceProvider, now, cancellationToken);
    }

    private async Task<int> RunAsync(IServiceProvider services, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (string.Equals(
            services.GetRequiredService<IOptions<NotificationsOptions>>().Value.Push.Provider,
            PushOptions.OffProvider,
            StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var dbContext = services.GetRequiredService<NotificationsDbContext>();
        // The pass's clock only measures how long it has taken (see LeasedClaimLoop): `now` is the caller's.
        var clock = services.GetRequiredService<IClock>();
        var startedAt = clock.UtcNow;
        return await LeasedClaimLoop.RunAsync(
            services.GetRequiredService<ITenantDeletionState>(),
            BatchSize,
            now,
            () => clock.UtcNow - startedAt,
            Lease,
            (lapNow, leaseEnd, excluded, token) => ClaimAsync(dbContext, lapNow, leaseEnd, excluded, token),
            (id, lapNow, leaseEnd, token) => ProcessAsync(services, dbContext, id, lapNow, leaseEnd, token),
            (id, exception) => LogRowFailed(logger, id, exception),
            dbContext.ChangeTracker.Clear,
            cancellationToken);
    }

    private static async Task<IReadOnlyList<LeasedClaimLoop.ClaimedRow>> ClaimAsync(
        NotificationsDbContext dbContext,
        DateTimeOffset now,
        DateTimeOffset leaseEnd,
        Guid[] excludedTenants,
        CancellationToken cancellationToken)
    {
        var utcNow = now.ToUniversalTime();
        return await dbContext.Database
            .SqlQuery<LeasedClaimLoop.ClaimedRow>(
                $"""
                UPDATE notifications.push_deliveries SET claimed_until = {leaseEnd}, attempts = attempts + 1
                WHERE id IN (SELECT id FROM notifications.push_deliveries
                             WHERE status = 'Pending' AND (claimed_until IS NULL OR claimed_until < {utcNow})
                               AND tenant_id <> ALL({excludedTenants})
                             ORDER BY created_at LIMIT {BatchSize} FOR UPDATE SKIP LOCKED)
                RETURNING id AS "Id", tenant_id AS "TenantId"
                """)
            .ToListAsync(cancellationToken);
    }

    private async Task ProcessAsync(
        IServiceProvider services,
        NotificationsDbContext dbContext,
        Guid id,
        DateTimeOffset now,
        DateTimeOffset leaseEnd,
        CancellationToken cancellationToken)
    {
        var delivery = await dbContext.PushDeliveries.SingleAsync(row => row.Id == id, cancellationToken);
        // By the time this row's turn comes its lease may have expired and another replica may have it (or have finished it).
        if (delivery.Status != PushDeliveryStatus.Pending || delivery.ClaimedUntil != leaseEnd)
        {
            return;
        }

        if (delivery.Attempts > MaxAttempts)
        {
            await FinishAsync(dbContext, () => delivery.Fail(PushSkipReasons.AttemptsExhausted, now));
            return;
        }

        // By kind (spec 2026-12-04 §2.4): a conversation push needs the messaging module and the permission to read conversations.
        var gate = services.GetRequiredService<IPushRecipientGate>();
        var skip = await gate.SkipReasonAsync(delivery.TenantId, delivery.MemberId, delivery.Kind, cancellationToken);
        if (skip is not null)
        {
            await FinishAsync(dbContext, () => delivery.Skip(skip, now));
            return;
        }

        // Spec 982: asked on every attempt, so a late one is never false. No try: without this read nobody knows whether the notice is
        // still true, so a failure leaves the claim alive and the row is retried. The table's name only passes through memory.
        PushReadyTable? readyTable = null;
        if (delivery.RestaurantCheckId is { } checkId)
        {
            readyTable = await gate.FindReadyTableAsync(delivery.TenantId, delivery.MemberId, checkId, cancellationToken);
            if (readyTable is null)
            {
                await FinishAsync(dbContext, () => delivery.Skip(PushSkipReasons.NothingReady, now));
                return;
            }
        }

        // Read goes before presence, so an entry read during the presence wait ends as «read», not «connected».
        // An entry the retention already deleted takes its row with it (cascade), so a missing one here is a race: nothing left to say.
        if (delivery.InAppNotificationId is { } entryId
            && await dbContext.InAppNotifications.AsNoTracking()
                .Where(row => row.Id == entryId)
                .Select(row => (bool?)(row.ReadAt != null))
                .SingleOrDefaultAsync(cancellationToken) is not false)
        {
            await FinishAsync(dbContext, () => delivery.Skip(PushSkipReasons.Read, now));
            return;
        }

        // Only an ACTIVE connection counts (spec 2026-12-07): a tab the browser reports as hidden, forgotten on another PC, must not stop the
        // push to the phone. A connection that never reports (Android in the foreground, an old web) counts as active. Task notice escalation
        // keeps asking «connected»: WMS and the escalation read IsConnectedAsync on purpose (spec §1.3). The skip reason stays «connected»,
        // now meaning «connected and active».
        // The bell and the hub already told a connected member. But a phone that just left the app still looks connected until the hub
        // times it out (30 s), so the first look waits until PresenceRecheck after the row was written and only the second one is
        // definitive (owner's decision 2026-11-28, Trello card 6WesunL9). The wait is anchored on created_at, so it happens once: a row
        // looked at past that moment is skipped for good. A push-only delivery (urgent free task, no bell entry) has nothing else telling a
        // connected member, so presence never skips it (owner's decision 2026-11-28, Trello card B2w1bi9b). An inbound message has no bell
        // entry either, but a connected member already hears it live in the inbox, so it waits for presence like a bell notice (D-4,
        // spec 2026-12-04 §2.5).
        if ((delivery.InAppNotificationId is not null || delivery.ConversationId is not null)
            && await IsActiveAsync(services.GetRequiredService<ITaskNoticePresence>(), delivery, cancellationToken))
        {
            var recheckAt = delivery.CreatedAt + PresenceRecheck;
            await FinishAsync(
                dbContext,
                now < recheckAt
                    ? () => delivery.DeferForPresence(recheckAt)
                    : () => delivery.Skip(PushSkipReasons.Connected, now));
            return;
        }

        // Tenant and member both: a device registered to another membership of the same person is never a destination.
        var devices = await dbContext.PushDevices.AsNoTracking()
            .Where(device => device.TenantId == delivery.TenantId && device.MemberId == delivery.MemberId)
            .Select(device => new { device.Id, device.Token, device.SessionId })
            .ToListAsync(cancellationToken);
        if (devices.Count == 0)
        {
            await FinishAsync(dbContext, () => delivery.Skip(PushSkipReasons.NoDevice, now));
            return;
        }

        // Spec 989: a device of a revoked session gets nothing; one without a known session keeps receiving. No try: sending without
        // knowing would be the defect itself, so a failure leaves the claim alive and the row is retried.
        var sessionIds = devices.Where(device => device.SessionId is not null).Select(device => device.SessionId!.Value).Distinct().ToArray();
        if (sessionIds.Length > 0)
        {
            var revoked = await services.GetRequiredService<IPushDeviceSessions>().FindRevokedAsync(sessionIds, cancellationToken);
            devices.RemoveAll(device => device.SessionId is { } sessionId && revoked.Contains(sessionId));
            if (devices.Count == 0)
            {
                await FinishAsync(dbContext, () => delivery.Skip(PushSkipReasons.SessionRevoked, now));
                return;
            }
        }

        // The checks above read other modules and can take a while: confirm the row is still this pass's and push the lease forward in the
        // same statement, right before sending, so a slow pass does not push twice while another replica took the row over.
        if (!await RenewOwnershipAsync(dbContext, delivery.Id, leaseEnd, cancellationToken))
        {
            return;
        }

        // D-3: the contact's name is the notice's title. Resolved when sending, never stored in the row (it keeps ids only).
        var contactName = delivery.ConversationId is { } conversationId
            ? await ContactNameAsync(services, delivery, conversationId, cancellationToken)
            : null;
        var sender = services.GetRequiredService<IPushSender>();
        var message = new PushMessage(
            delivery.Kind,
            delivery.TenantId,
            delivery.TaskId,
            delivery.WarehouseId,
            delivery.InAppNotificationId,
            delivery.ConversationId,
            contactName,
            delivery.RestaurantCheckId,
            readyTable?.TableName);
        var accepted = 0;
        var retry = 0;
        var failed = 0;
        var dead = 0;
        foreach (var device in devices)
        {
            switch (await sender.SendAsync(message, device.Token, cancellationToken))
            {
                case PushTokenResult.Accepted:
                    accepted++;
                    break;
                case PushTokenResult.DeleteDevice:
                    dead++;
                    await dbContext.Database.ExecuteSqlAsync(
                        $"DELETE FROM notifications.push_devices WHERE id = {device.Id} AND token = {device.Token}",
                        CancellationToken.None);
                    break;
                case PushTokenResult.Retry:
                    retry++;
                    break;
                default:
                    failed++;
                    break;
            }
        }

        if (dead > 0)
        {
            LogDevicesDeleted(logger, delivery.Id, dead, delivery.MemberId);
        }

        // At least one accepted token ends it: retrying would push again to the devices that already got it.
        if (accepted > 0)
        {
            await FinishAsync(dbContext, () => delivery.Sent(now));
        }
        else if (retry > 0)
        {
            // Stays Pending: the claim takes it again after the wait, and the attempt cap ends a provider that never recovers.
            await FinishAsync(dbContext, () => delivery.RetryAt(now + (RetryStep * delivery.Attempts)));
        }
        else if (failed > 0)
        {
            await FinishAsync(dbContext, () => delivery.Fail(PushSkipReasons.ProviderRejected, now));
        }
        else
        {
            await FinishAsync(dbContext, () => delivery.Skip(PushSkipReasons.AllDevicesDead, now));
        }
    }

    // The outcome is saved with a token that ignores the host shutdown: a sent push must not be sent again because the host stopped.
    private static async Task FinishAsync(NotificationsDbContext dbContext, Action transition)
    {
        transition();
        await dbContext.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<bool> RenewOwnershipAsync(
        NotificationsDbContext dbContext, Guid id, DateTimeOffset leaseEnd, CancellationToken cancellationToken)
    {
        var renewed = leaseEnd + Lease;
        var affected = await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE notifications.push_deliveries SET claimed_until = {renewed}
            WHERE id = {id} AND status = 'Pending' AND claimed_until = {leaseEnd}
            """,
            cancellationToken);
        return affected == 1;
    }

    // A push without a title is worth more than none (same criterion as presence): a failed lookup is logged and the push goes without
    // the name. A conversation without a name, or of another tenant, is not in the result: the app then says «un contacto».
    private async Task<string?> ContactNameAsync(
        IServiceProvider services, PushDelivery delivery, Guid conversationId, CancellationToken cancellationToken)
    {
        try
        {
            var names = await services.GetRequiredService<IInAppNotificationNames>()
                .ConversationContactNamesAsync(delivery.TenantId, [conversationId], cancellationToken);
            return names.TryGetValue(conversationId, out var name) ? name : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogContactNameFailed(logger, delivery.Id, exception);
            return null;
        }
    }

    private async Task<bool> IsActiveAsync(ITaskNoticePresence presence, PushDelivery delivery, CancellationToken cancellationToken)
    {
        try
        {
            return await presence.IsActiveAsync(delivery.TenantId, delivery.MemberId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogPresenceFailed(logger, delivery.Id, exception);
            return false;
        }
    }
}
