using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.InApp;
using Modules.Notifications.Infrastructure.Push;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the push of a task notice, end to end against a real database. The delivery row is written by the real
/// <c>wms.task.notice.v1</c> consumer in the same transaction as the bell entry, and the real processor claims it and re-checks (the real
/// membership and module gate), with doubles only for the two things outside the module: the provider (<see cref="IPushSender"/>, there is
/// no FCM here) and the member's presence. <c>RunAsync</c> takes an explicit <c>now</c>, so the retry wait is exercised without sleeping.
/// </summary>
public sealed class PushDeliveryTests
{
    private const string WmsConsumer = "notifications.in-app.wms";
    private const string NoticeEvent = "wms.task.notice.v1";
    private static readonly Guid Warehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AssignedWhileDisconnectedSendsOnePushToEachDeviceOfTheMember()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.AddDeviceAsync(member, "token-b");
        var taskId = await rig.NoticeAsync(member, "Assigned");

        await rig.RunAsync();

        Assert.Equal(["token-a", "token-b"], rig.Sender.Sent.Select(sent => sent.Token).Order().ToArray());
        var entry = Assert.Single(await EntriesAsync(rig.ConnectionString, rig.TenantId));
        foreach (var (message, _) in rig.Sender.Sent)
        {
            Assert.Equal("WmsTaskAssigned", message.Kind);
            Assert.Equal(rig.TenantId, message.TenantId);
            Assert.Equal(taskId, message.TaskId);
            Assert.Equal(Warehouse, message.WarehouseId);
            Assert.Equal(entry.Id, message.NotificationId);
        }

        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal("Sent", delivery.Status);
        Assert.Equal(1, delivery.Attempts);
        Assert.Null(delivery.ClaimedUntil);
    }

    [Theory]
    [InlineData("Unassigned", "WmsTaskUnassigned")]
    [InlineData("Urgent", "WmsTaskUrgent")]
    public async Task EveryTaskNoticeKindIsPushedWithTheBellKind(string kind, string expected)
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, kind);

        await rig.RunAsync();

        Assert.Equal(expected, Assert.Single(rig.Sender.Sent).Message.Kind);
    }

    // Trello card 6WesunL9 (owner's decision 2026-11-28): a phone that just left the app still looks connected until the hub times it out
    // (up to 30 s), so a connected member is looked at once more, 45 s after the delivery was written, before it is skipped.
    [Fact]
    public async Task AMemberConnectedAtFirstIsLookedAtAgainAndPushedOnceGone()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        var now = DateTimeOffset.UtcNow;

        await rig.RunAsync(now);

        Assert.Empty(rig.Sender.Sent);
        var waiting = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Pending", null, 0), (waiting.Status, waiting.SkipReason, waiting.Attempts));
        Assert.True(waiting.ClaimedUntil > now.AddSeconds(30));

        // The wait holds: a lap before the 45 s claims nothing.
        Assert.Equal(0, await rig.RunAsync(now.AddSeconds(20)));

        rig.Presence.Connected = false;
        Assert.Equal(1, await rig.RunAsync(now.AddSeconds(46)));

        Assert.Single(rig.Sender.Sent);
        var done = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Sent", 1), (done.Status, done.Attempts));
    }

    // Spec 2026-12-07 A17: the same gate serves the bell push; a connected-but-inactive member (hidden tab) is pushed on the first look.
    [Fact]
    public async Task AConnectedButInactiveMemberGetsTheBellPush()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        rig.Presence.Active = false;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        var now = DateTimeOffset.UtcNow;

        await rig.RunAsync(now);

        Assert.Single(rig.Sender.Sent);
        var done = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Sent", null), (done.Status, done.SkipReason));
    }

    [Fact]
    public async Task AMemberStillConnectedAtTheSecondLookIsSkippedForGood()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        var now = DateTimeOffset.UtcNow;

        await rig.RunAsync(now);
        await rig.RunAsync(now.AddSeconds(46));

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "connected"), (delivery.Status, delivery.SkipReason));

        // One wait only: nothing is left to claim later.
        Assert.Equal(0, await rig.RunAsync(now.AddMinutes(10)));
    }

    [Fact]
    public async Task AnEntryReadDuringTheWaitIsSkippedAsRead()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        var now = DateTimeOffset.UtcNow;

        await rig.RunAsync(now);
        await rig.ExecuteAsync("UPDATE notifications.in_app_notifications SET read_at = now()");
        await rig.RunAsync(now.AddSeconds(46));

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "read"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task AMemberDisconnectedAtFirstIsPushedWithoutWaiting()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");

        Assert.Equal(1, await rig.RunAsync(DateTimeOffset.UtcNow));

        Assert.Single(rig.Sender.Sent);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task PresenceFailureCountsAsDisconnected()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Throws = true;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");

        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task ReadEntryIsNotPushed()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        await rig.ExecuteAsync("UPDATE notifications.in_app_notifications SET read_at = now()");

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "read"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task MemberWithoutDevicesIsSkippedAsNoDevice()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.NoticeAsync(member, "Assigned");

        await rig.RunAsync();

        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "no_device"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task UnregisteredTokenIsDeleted()
    {
        await using var rig = await Rig.StartAsync();
        rig.Sender.ResultOf = token => token == "token-dead" ? PushTokenResult.DeleteDevice : PushTokenResult.Accepted;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-dead");
        await rig.AddDeviceAsync(member, "token-live");
        await rig.NoticeAsync(member, "Assigned");

        await rig.RunAsync();

        Assert.Equal(["token-live"], await rig.TokensAsync());
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task OnlyDeadDevicesEndTheDeliveryAsSkipped()
    {
        await using var rig = await Rig.StartAsync();
        rig.Sender.ResultOf = _ => PushTokenResult.DeleteDevice;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-dead");
        await rig.NoticeAsync(member, "Assigned");

        await rig.RunAsync();

        Assert.Empty(await rig.TokensAsync());
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "all_devices_dead"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task TransientFailureIsRetriedThroughTheClaim()
    {
        await using var rig = await Rig.StartAsync();
        rig.Sender.ResultOf = _ => PushTokenResult.Retry;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        var now = DateTimeOffset.UtcNow;

        await rig.RunAsync(now);

        var waiting = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal("Pending", waiting.Status);
        Assert.Equal(1, waiting.Attempts);
        Assert.True(waiting.ClaimedUntil > now);
        Assert.Single(rig.Sender.Sent);

        // The wait holds: the same instant claims nothing.
        Assert.Equal(0, await rig.RunAsync(now));
        Assert.Single(rig.Sender.Sent);

        rig.Sender.ResultOf = _ => PushTokenResult.Accepted;
        Assert.Equal(1, await rig.RunAsync(now.AddMinutes(5)));

        var done = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Sent", 2), (done.Status, done.Attempts));
        Assert.Equal(2, rig.Sender.Sent.Count);
    }

    [Fact]
    public async Task ATransientFailureThatNeverRecoversEndsAtTheAttemptCap()
    {
        await using var rig = await Rig.StartAsync();
        rig.Sender.ResultOf = _ => PushTokenResult.Retry;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        var now = DateTimeOffset.UtcNow;

        for (var pass = 1; pass <= PushDeliveryProcessor.MaxAttempts + 1; pass++)
        {
            await rig.RunAsync(now.AddMinutes(10 * pass));
        }

        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Failed", "attempts_exhausted"), (delivery.Status, delivery.SkipReason));
        Assert.Equal(PushDeliveryProcessor.MaxAttempts, rig.Sender.Sent.Count);
    }

    [Fact]
    public async Task ARejectedConfigurationFailsWithoutRetry()
    {
        await using var rig = await Rig.StartAsync();
        rig.Sender.ResultOf = _ => PushTokenResult.Failed;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");

        await rig.RunAsync();

        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Failed", "provider_rejected"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task TwoPodsNeverClaimTheSameDelivery()
    {
        await using var rig = await Rig.StartAsync();
        const int deliveries = 12;
        for (var index = 0; index < deliveries; index++)
        {
            var (member, _) = await rig.NewMemberAsync();
            await rig.AddDeviceAsync(member, $"token-{index}");
            await rig.NoticeAsync(member, "Assigned");
        }

        var now = DateTimeOffset.UtcNow;
        await Task.WhenAll(rig.RunAsync(now), rig.RunAsync(now), rig.RunAsync(now));
        await rig.RunAsync(now);

        Assert.Equal(deliveries, rig.Sender.Sent.Count);
        Assert.Equal(deliveries, rig.Sender.Sent.Select(sent => sent.Token).Distinct().Count());
        Assert.All(await rig.DeliveriesAsync(), delivery => Assert.Equal(("Sent", 1), (delivery.Status, delivery.Attempts)));
    }

    [Fact]
    public async Task NeverSendsToADeviceOfAnotherMember()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        var (colleague, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-mine");
        await rig.AddDeviceAsync(colleague, "token-colleague");
        await rig.NoticeAsync(member, "Assigned");

        await rig.RunAsync();

        Assert.Equal("token-mine", Assert.Single(rig.Sender.Sent).Token);
    }

    [Fact]
    public async Task SuspendedMemberIsSkipped()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        await rig.ExecuteAsync($"UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = '{member}'");

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "member_inactive"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task WmsModuleOffIsSkipped()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        await rig.ExecuteAsync($"UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = '{rig.TenantId}' AND module_key = 'wms'");

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "module_off"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task ARepublishedNoticeWritesNoSecondDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var eventId = Guid.CreateVersion7();
        var taskId = Guid.CreateVersion7();
        await rig.NoticeAsync(member, "Assigned", taskId, eventId);
        await rig.NoticeAsync(member, "Assigned", taskId, eventId);

        await rig.RunAsync();

        Assert.Single(await rig.DeliveriesAsync());
        Assert.Single(rig.Sender.Sent);
    }

    // Spec §4.7: a free urgent task has no bell entry; the delivery is written from the message itself and the app dedupes by taskId:kind.
    [Fact]
    public async Task APushOnlyUrgentMessageCreatesADeliveryWithoutAnEntryAndIsPushed()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");

        var taskId = await rig.UrgentFreeAsync(member);

        Assert.Empty(await EntriesAsync(rig.ConnectionString, rig.TenantId));
        var written = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal("Pending", written.Status);
        Assert.StartsWith("wms-urgent-free:", written.DedupeKey, StringComparison.Ordinal);

        await rig.RunAsync();

        var (message, token) = Assert.Single(rig.Sender.Sent);
        Assert.Equal("token-a", token);
        Assert.Equal(("WmsTaskUrgent", rig.TenantId, taskId, Warehouse, null), (message.Kind, message.TenantId, message.TaskId, message.WarehouseId, message.NotificationId));
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    // Decisión del owner (2026-11-28, tarjeta B2w1bi9b): la urgente libre no tiene campana ni wmsTaskChanged que la reemplacen,
    // así que la presencia no la descarta; un aviso con campana sí se salta por «conectado» tras la segunda revisión
    // (AMemberStillConnectedAtTheSecondLookIsSkippedForGood).
    [Fact]
    public async Task APushOnlyUrgentMessageIsPushedEvenToAConnectedMember()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.UrgentFreeAsync(member);

        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task APushOnlyUrgentMessageIsPushedOnlyToTheMemberItNames()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        var (colleague, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-mine");
        await rig.AddDeviceAsync(colleague, "token-colleague");
        await rig.UrgentFreeAsync(member);

        await rig.RunAsync();

        Assert.Equal("token-mine", Assert.Single(rig.Sender.Sent).Token);
    }

    [Fact]
    public async Task ARepublishedPushOnlyUrgentMessageWritesNoSecondDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        var taskId = Guid.CreateVersion7();
        var eventId = Guid.CreateVersion7();
        await rig.UrgentFreeAsync(member, taskId, eventId);
        await rig.UrgentFreeAsync(member, taskId, eventId);

        Assert.Single(await rig.DeliveriesAsync());
    }

    [Fact]
    public async Task APushOnlyUrgentMessageWritesNothingWhenThePushProviderIsOff()
    {
        await using var rig = await Rig.StartAsync(provider: "off");
        var (member, _) = await rig.NewMemberAsync();

        await rig.UrgentFreeAsync(member);

        Assert.Empty(await rig.DeliveriesAsync());
    }

    [Fact]
    public async Task OffProviderWritesNoDeliveryAndTheProcessorDoesNothing()
    {
        await using var rig = await Rig.StartAsync(provider: "off");
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");

        Assert.Single(await EntriesAsync(rig.ConnectionString, rig.TenantId));
        Assert.Empty(await rig.DeliveriesAsync());
        Assert.Equal(0, await rig.RunAsync());
        Assert.Empty(rig.Sender.Sent);
    }

    [Fact]
    public async Task DeletingTheBellEntryDeletesItsDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.NoticeAsync(member, "Assigned");
        Assert.Single(await rig.DeliveriesAsync());

        await rig.ExecuteAsync("DELETE FROM notifications.in_app_notifications");

        Assert.Empty(await rig.DeliveriesAsync());
    }

    [Fact]
    public async Task RetentionDeletesDeliveriesPastTheWindow()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.InsertPushOnlyDeliveryAsync(member, DateTimeOffset.UtcNow.AddDays(-100), "old");
        await rig.InsertPushOnlyDeliveryAsync(member, DateTimeOffset.UtcNow.AddDays(-1), "fresh");
        var worker = new InAppNotificationRetentionWorker(
            rig.Factory.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<InAppNotificationRetentionWorker>.Instance);

        var deleted = await worker.PurgeDeliveriesAsync(DateTimeOffset.UtcNow, Ct);

        Assert.Equal(1, deleted);
        Assert.Equal("fresh", Assert.Single(await rig.DeliveriesAsync()).DedupeKey);
    }

    // Spec 2026-12-22 §6 step 1 (card 621): nothing goes out for a tenant being deleted and its row is not closed either. One more run than
    // MaxAttempts, each past the previous lease, so the waiting does not end in Failed.
    [Fact]
    public async Task ATenantBeingDeletedGetsNoPushAndItsDeliveryStaysPending()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(rig.Factory.Services, rig.TenantId);
        var now = DateTimeOffset.UtcNow;

        for (var run = 0; run <= PushDeliveryProcessor.MaxAttempts; run++)
        {
            await rig.RunAsync(now.AddMinutes(run * 10));
        }

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Pending", null), (delivery.Status, delivery.SkipReason));
        Assert.Equal(["token-a"], await rig.TokensAsync());
    }

    // Card 621 (CA-4): the rows of a tenant being deleted keep their place at the head of the queue (they are the oldest), so without the
    // exclusion in the claim a full batch of them would be claimed again and again and the others would never get a turn.
    [Fact]
    public async Task ManyDeliveriesOfATenantBeingDeletedDoNotHoldBackTheOthers()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.NoticeAsync(member, "Assigned");
        var deleting = Guid.CreateVersion7();
        await rig.ExecuteAsync(
            $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, task_id, warehouse_id, in_app_notification_id, dedupe_key, status, attempts, created_at)
            SELECT gen_random_uuid(), '{deleting}', gen_random_uuid(), 'WmsTaskUrgent', gen_random_uuid(), gen_random_uuid(), NULL,
                   'old-' || n, 'Pending', 0, now() - interval '1 day' - n * interval '1 second'
            FROM generate_series(1, {PushDeliveryProcessor.BatchSize}) AS n
            """);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(rig.Factory.Services, deleting);

        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
        var rows = await rig.DeliveriesAsync();
        Assert.Equal(PushDeliveryProcessor.BatchSize + 1, rows.Count);
        Assert.Equal("Sent", Assert.Single(rows, row => !row.DedupeKey.StartsWith("old-", StringComparison.Ordinal)).Status);
        Assert.All(rows.Where(row => row.DedupeKey.StartsWith("old-", StringComparison.Ordinal)), row => Assert.Equal("Pending", row.Status));
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly PostgreSqlContainer _database;

        private Rig(PostgreSqlContainer database, NotificationsApiFactory factory, Guid tenantId, FakePushSender sender, FakePresence presence)
        {
            _database = database;
            Factory = factory;
            TenantId = tenantId;
            Sender = sender;
            Presence = presence;
        }

        public NotificationsApiFactory Factory { get; }

        public Guid TenantId { get; }

        public FakePushSender Sender { get; }

        public FakePresence Presence { get; }

        public string ConnectionString => _database.GetConnectionString();

        public static async Task<Rig> StartAsync(string provider = "log")
        {
            var database = await StartDatabaseAsync();
            var sender = new FakePushSender();
            var presence = new FakePresence();
            var factory = new NotificationsApiFactory(
                database.GetConnectionString(),
                settings: new Dictionary<string, string> { ["Notifications:Push:Provider"] = provider },
                configureServices: services =>
                {
                    TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                    services.RemoveAll<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>();
                    services.AddSingleton<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>(new RecordingMemberPublisher());
                    services.RemoveAll<IPushSender>();
                    services.AddSingleton<IPushSender>(sender);
                    services.RemoveAll<ITaskNoticePresence>();
                    services.AddSingleton<ITaskNoticePresence>(presence);
                });
            var (tenantId, _, _) = await RegisterOwnerAsync(factory);
            // A tenant that registered has rows in tenant_modules, and wms is not a default module: the gate sees it off until it is on.
            await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
            {
                await connection.OpenAsync(Ct);
                await using var command = new NpgsqlCommand(
                    """
                    INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                    VALUES (@tenant, 'wms', now(), 'seed') ON CONFLICT (tenant_id, module_key) DO NOTHING
                    """,
                    connection);
                command.Parameters.AddWithValue("tenant", tenantId);
                await command.ExecuteNonQueryAsync(Ct);
            }

            return new Rig(database, factory, tenantId, sender, presence);
        }

        public async Task<(Guid MemberId, Guid UserId)> NewMemberAsync() =>
            await SeedMemberAsync(ConnectionString, TenantId, "Operario " + Guid.NewGuid().ToString("N")[..6]);

        public async Task AddDeviceAsync(Guid memberId, string token)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO notifications.push_devices (id, tenant_id, member_id, installation_id, platform, token, registered_at, renewed_at)
                VALUES (@id, @tenant, @member, @installation, 'android', @token, now(), now())
                """,
                connection);
            command.Parameters.AddWithValue("id", Guid.CreateVersion7());
            command.Parameters.AddWithValue("tenant", TenantId);
            command.Parameters.AddWithValue("member", memberId);
            command.Parameters.AddWithValue("installation", Guid.NewGuid());
            command.Parameters.AddWithValue("token", token);
            await command.ExecuteNonQueryAsync(Ct);
        }

        /// <summary>Wms's outbox message and one drain of the bell's consumer: what writes the entry and, in the same transaction, the delivery.</summary>
        public async Task<Guid> NoticeAsync(Guid memberId, string kind, Guid? taskId = null, Guid? eventId = null)
        {
            var task = taskId ?? Guid.CreateVersion7();
            await InsertOutboxAsync(
                ConnectionString,
                NoticeEvent,
                JsonSerializer.Serialize(new
                {
                    tenantId = TenantId,
                    memberId,
                    taskId = task,
                    taskNumber = "TSK-20261128-0001",
                    warehouseId = Warehouse,
                    kind,
                    eventId = eventId ?? Guid.CreateVersion7(),
                }));
            await DrainAsync(Factory, WmsConsumer);
            return task;
        }

        /// <summary>The push-only message Wms writes for each operator of a free urgent task, and one drain of the bell's consumer.</summary>
        public async Task<Guid> UrgentFreeAsync(Guid memberId, Guid? taskId = null, Guid? eventId = null)
        {
            var task = taskId ?? Guid.CreateVersion7();
            await InsertOutboxAsync(
                ConnectionString,
                "wms.task.urgent-free.v1",
                JsonSerializer.Serialize(new
                {
                    tenantId = TenantId,
                    memberId,
                    taskId = task,
                    warehouseId = Warehouse,
                    eventId = eventId ?? Guid.CreateVersion7(),
                }));
            await DrainAsync(Factory, WmsConsumer);
            return task;
        }

        public async Task<int> RunAsync(DateTimeOffset? now = null) =>
            await Factory.Services.GetRequiredService<PushDeliveryProcessor>().RunAsync(now ?? DateTimeOffset.UtcNow, Ct);

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        public async Task<string[]> TokensAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("SELECT token FROM notifications.push_devices ORDER BY token", connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var tokens = new List<string>();
            while (await reader.ReadAsync(Ct))
            {
                tokens.Add(reader.GetString(0));
            }

            return [.. tokens];
        }

        public async Task InsertPushOnlyDeliveryAsync(Guid memberId, DateTimeOffset createdAt, string dedupeKey)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO notifications.push_deliveries
                    (id, tenant_id, member_id, kind, task_id, warehouse_id, in_app_notification_id, dedupe_key, status, attempts, created_at)
                VALUES (@id, @tenant, @member, 'WmsTaskUrgent', @task, @warehouse, NULL, @key, 'Pending', 0, @created)
                """,
                connection);
            command.Parameters.AddWithValue("id", Guid.CreateVersion7());
            command.Parameters.AddWithValue("tenant", TenantId);
            command.Parameters.AddWithValue("member", memberId);
            command.Parameters.AddWithValue("task", Guid.CreateVersion7());
            command.Parameters.AddWithValue("warehouse", Warehouse);
            command.Parameters.AddWithValue("key", dedupeKey);
            command.Parameters.AddWithValue("created", createdAt);
            await command.ExecuteNonQueryAsync(Ct);
        }

        public async Task<List<DeliveryRow>> DeliveriesAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                "SELECT status, skip_reason, attempts, claimed_until, dedupe_key FROM notifications.push_deliveries ORDER BY created_at, id",
                connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var rows = new List<DeliveryRow>();
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(new DeliveryRow(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
                    reader.GetString(4)));
            }

            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            Factory.Dispose();
            await _database.DisposeAsync();
        }
    }

    private sealed record DeliveryRow(string Status, string? SkipReason, int Attempts, DateTimeOffset? ClaimedUntil, string DedupeKey);

    private sealed class FakePresence : ITaskNoticePresence
    {
        public bool Connected { get; set; }

        public bool Throws { get; set; }

        public Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Throws ? throw new InvalidOperationException("Presence is down.") : Task.FromResult(Connected);

        // Spec 2026-12-07 §2.6: «active» defaults to «connected», so the tests that never say otherwise keep their meaning.
        public bool? Active { get; set; }

        public Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Throws ? throw new InvalidOperationException("Presence is down.") : Task.FromResult(Active ?? Connected);
    }

    /// <summary>Records every send; the provider is faked because there is no FCM in the tests (that one is checked by hand).</summary>
    private sealed class FakePushSender : IPushSender
    {
        private readonly ConcurrentQueue<(PushMessage Message, string Token)> _sent = new();

        public ConcurrentQueue<(PushMessage Message, string Token)> Sent => _sent;

        public Func<string, PushTokenResult> ResultOf { get; set; } = _ => PushTokenResult.Accepted;

        public Task<PushTokenResult> SendAsync(PushMessage message, string token, CancellationToken cancellationToken)
        {
            _sent.Enqueue((message, token));
            return Task.FromResult(ResultOf(token));
        }
    }
}
