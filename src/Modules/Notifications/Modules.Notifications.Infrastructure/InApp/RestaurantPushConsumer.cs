using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.InApp;

/// <summary>
/// Spec 982: <c>pos.check-item.ready.v1</c> becomes at most one push delivery for the waiter who sent the plate's round. It is push only,
/// like <see cref="ConversationsPushConsumer"/>, and a consumer of its own so a failure here never spends another module's attempts.
/// <para>
/// The first notice of a check goes at once; the ones within <see cref="GroupingWindow"/> of the previous one going out (of its creation
/// while it has not) wait in a single row, held by <c>claimed_until</c>. A new row is skipped only while another one has not been
/// claimed yet (<c>attempts = 0</c>): the claim counts the attempt before asking what is ready, so that row will still see this plate. A
/// claimed row may have asked already, and must not hide it.
/// </para>
/// <para>
/// A transaction lock per tenant, waiter and check, held until the hook's transaction commits, makes two replicas queue: without it
/// neither sees the other's row and both would ring at once.
/// </para>
/// </summary>
internal sealed class RestaurantPushConsumer(
    IServiceScopeFactory scopeFactory, ILogger<RestaurantPushConsumer> logger, IOptions<NotificationsOptions> options)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    private const int LockNamespace = AdvisoryLockNamespaces.RestaurantReadyPush;

    private static readonly TimeSpan GroupingWindow = TimeSpan.FromSeconds(15);

    protected override string Consumer => "notifications.push.restaurant";

    protected override IReadOnlyCollection<string> EventNames => [RestaurantPushEvents.CheckItemReady];

    // Push only: the hook writes the delivery even though no entry is built.
    protected override bool RunsHookWithoutEntries(OutboxRecord record) => true;

    protected override Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InAppNotification>>([]);

    protected override async Task OnInsertedAsync(
        NotificationsDbContext dbContext,
        OutboxRecord record,
        IReadOnlyList<InAppNotification> inserted,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.Equals(options.Value.Push.Provider, PushOptions.OffProvider, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var tenantId = root.GetProperty("tenantId").GetGuid();
        var checkId = root.GetProperty("checkId").GetGuid();
        var itemId = root.GetProperty("itemId").GetGuid();
        var waiterId = root.GetProperty("waiterId").GetGuid();

        var created = now.ToUniversalTime();
        var since = created - GroupingWindow;
        var dedupeKey = "restaurant-item-ready:" + itemId.ToString("D");
        var lockKey = $"{tenantId}:{waiterId}:{checkId}";
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({LockNamespace}, hashtext({lockKey}))", CancellationToken.None);
        // ON CONFLICT: a republished event, or a hook that ran in an earlier claim, writes nothing twice.
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, restaurant_check_id, dedupe_key, status, attempts, claimed_until, created_at)
            SELECT {Guid.CreateVersion7()}, {tenantId}, {waiterId}, {PushKinds.RestaurantItemsReady}, {checkId}, {dedupeKey}, 'Pending', 0,
                   (SELECT max(COALESCE(recent.completed_at, recent.created_at)) + {GroupingWindow}
                      FROM notifications.push_deliveries AS recent
                     WHERE recent.tenant_id = {tenantId} AND recent.member_id = {waiterId} AND recent.restaurant_check_id = {checkId}
                       AND recent.status IN ('Pending', 'Sent') AND COALESCE(recent.completed_at, recent.created_at) > {since}),
                   {created}
             WHERE NOT EXISTS (
                    SELECT 1 FROM notifications.push_deliveries AS waiting
                     WHERE waiting.tenant_id = {tenantId} AND waiting.member_id = {waiterId} AND waiting.restaurant_check_id = {checkId}
                       AND waiting.status = 'Pending' AND waiting.attempts = 0)
            ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING
            """,
            CancellationToken.None);
    }
}
