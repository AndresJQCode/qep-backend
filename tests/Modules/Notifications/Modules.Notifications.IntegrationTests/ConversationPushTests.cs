using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Push;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 2026-12-04 (push de mensaje entrante): the push of an inbound message, from its <c>push_deliveries</c> row to the provider, against a
/// real database. These tests write the row by hand, as the consumer of the third block will; the real processor claims it and re-checks
/// (the real gate by kind: membership, the <c>messaging</c> module and <c>messaging.conversation.read</c>), with doubles only for the provider
/// and the member's presence. <c>RunAsync</c> takes an explicit <c>now</c>, so the presence wait is exercised without sleeping.
/// </summary>
public sealed class ConversationPushTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // D-4: a phone that just left the app still looks connected until the hub times it out, so a connected member is looked at once more,
    // 45 s after the row was written, like a task notice.
    [Fact]
    public async Task AConnectedMemberIsLookedAtAgainAndPushedOnceGone()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var now = DateTimeOffset.UtcNow;
        await rig.InsertDeliveryAsync(member, Guid.CreateVersion7(), now);

        await rig.RunAsync(now);

        Assert.Empty(rig.Sender.Sent);
        var waiting = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Pending", null, 0), (waiting.Status, waiting.SkipReason, waiting.Attempts));
        Assert.Equal(0, await rig.RunAsync(now.AddSeconds(20)));

        rig.Presence.Connected = false;
        Assert.Equal(1, await rig.RunAsync(now.AddSeconds(46)));

        Assert.Single(rig.Sender.Sent);
        var done = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Sent", 1), (done.Status, done.Attempts));
    }

    [Fact]
    public async Task AMemberStillConnectedAtTheSecondLookIsSkippedForGood()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var now = DateTimeOffset.UtcNow;
        await rig.InsertDeliveryAsync(member, Guid.CreateVersion7(), now);

        await rig.RunAsync(now);
        await rig.RunAsync(now.AddSeconds(46));

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "connected"), (delivery.Status, delivery.SkipReason));
        Assert.Equal(0, await rig.RunAsync(now.AddMinutes(10)));
    }

    [Fact]
    public async Task MessagingModuleOffIsSkipped()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.InsertDeliveryAsync(member, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        await rig.ExecuteAsync(
            $"UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = '{rig.TenantId}' AND module_key = 'messaging'");

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "module_off"), (delivery.Status, delivery.SkipReason));
    }

    // The permission is checked when sending: between the row and the send there can be 45 s or more, and a role removed meanwhile ends the
    // push.
    [Fact]
    public async Task APermissionRemovedBeforeSendingIsSkippedAsForbidden()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.InsertDeliveryAsync(member, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        await rig.ExecuteAsync($"UPDATE tenancy.memberships SET roles = ARRAY['sin-bandeja']::text[] WHERE id = '{member}'");

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "forbidden"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task SuspendedMemberIsSkipped()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.InsertDeliveryAsync(member, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        await rig.ExecuteAsync($"UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = '{member}'");

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "member_inactive"), (delivery.Status, delivery.SkipReason));
    }

    // D-3: the contact's name is the notice's title, resolved when sending; the push names the conversation and never a task or a bell entry.
    [Fact]
    public async Task TheContactNameTravelsAsTheTitle()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var conversation = await rig.SeedConversationAsync(rig.TenantId, "Laura Pérez");
        await rig.InsertDeliveryAsync(member, conversation, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        var (message, token) = Assert.Single(rig.Sender.Sent);
        Assert.Equal("token-a", token);
        Assert.Equal(("ConversationMessageReceived", rig.TenantId, conversation), (message.Kind, message.TenantId, message.ConversationId));
        Assert.Equal("Laura Pérez", message.ContactName);
        Assert.Null(message.TaskId);
        Assert.Null(message.WarehouseId);
        Assert.Null(message.NotificationId);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task AConversationWithoutNameIsPushedWithoutContactName()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var unnamed = await rig.SeedConversationAsync(rig.TenantId, profileName: null);
        await rig.InsertDeliveryAsync(member, unnamed, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        var (message, _) = Assert.Single(rig.Sender.Sent);
        Assert.Equal(unnamed, message.ConversationId);
        Assert.Null(message.ContactName);
    }

    // The labels are read by tenant: the name of another tenant's conversation never travels.
    [Fact]
    public async Task AConversationOfAnotherTenantIsPushedWithoutItsName()
    {
        await using var rig = await Rig.StartAsync();
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var foreign = await rig.SeedConversationAsync(Guid.CreateVersion7(), "Laura Pérez");
        await rig.InsertDeliveryAsync(member, foreign, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        Assert.Null(Assert.Single(rig.Sender.Sent).Message.ContactName);
    }

    // A push without a title is worth more than none: a failed lookup is logged and the push goes without the name.
    [Fact]
    public async Task ANameLookupFailureStillPushesWithoutName()
    {
        await using var rig = await Rig.StartAsync(namesThrow: true);
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var conversation = Guid.CreateVersion7();
        await rig.InsertDeliveryAsync(member, conversation, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        var (message, _) = Assert.Single(rig.Sender.Sent);
        Assert.Equal(conversation, message.ConversationId);
        Assert.Null(message.ContactName);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    // The gate looks at the module of the push's kind: a tenant with the inbox and without WMS gets the chat's pushes.
    [Fact]
    public async Task ATenantWithoutWmsStillGetsConversationPushes()
    {
        await using var rig = await Rig.StartAsync();
        Assert.Equal(0L, await rig.ScalarAsync<long>(
            $"SELECT count(*) FROM tenancy.tenant_modules WHERE tenant_id = '{rig.TenantId}' AND module_key = 'wms' AND status = 'active'"));
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        await rig.InsertDeliveryAsync(member, Guid.CreateVersion7(), DateTimeOffset.UtcNow);

        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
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

        public static async Task<Rig> StartAsync(bool namesThrow = false)
        {
            var database = await StartDatabaseAsync();
            var sender = new FakePushSender();
            var presence = new FakePresence();
            var factory = new NotificationsApiFactory(
                database.GetConnectionString(),
                settings: new Dictionary<string, string> { ["Notifications:Push:Provider"] = "log" },
                configureServices: services =>
                {
                    services.RemoveAll<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>();
                    services.AddSingleton<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>(new RecordingMemberPublisher());
                    services.RemoveAll<IPushSender>();
                    services.AddSingleton<IPushSender>(sender);
                    services.RemoveAll<ITaskNoticePresence>();
                    services.AddSingleton<ITaskNoticePresence>(presence);
                    if (namesThrow)
                    {
                        services.RemoveAll<IInAppNotificationNames>();
                        services.AddScoped<IInAppNotificationNames, ThrowingNames>();
                    }
                });
            var (tenantId, _, _) = await RegisterOwnerAsync(factory);
            // A tenant that registered has rows in tenant_modules, and messaging is not a default module: the gate sees it off until it is on.
            await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
            {
                await connection.OpenAsync(Ct);
                await using var command = new NpgsqlCommand(
                    """
                    INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                    VALUES (@tenant, 'messaging', now(), 'seed') ON CONFLICT (tenant_id, module_key) DO NOTHING
                    """,
                    connection);
                command.Parameters.AddWithValue("tenant", tenantId);
                await command.ExecuteNonQueryAsync(Ct);
            }

            return new Rig(database, factory, tenantId, sender, presence);
        }

        /// <summary>A member with the factory role <c>advisor</c>, which reads the inbox (<c>messaging.conversation.read</c>).</summary>
        public async Task<(Guid MemberId, Guid UserId)> NewMemberAsync() =>
            await SeedMemberAsync(ConnectionString, TenantId, "Asesora " + Guid.NewGuid().ToString("N")[..6]);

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

        /// <summary>The row the conversation consumer writes for one recipient of an inbound message: no task, no bell entry.</summary>
        public async Task InsertDeliveryAsync(Guid memberId, Guid conversationId, DateTimeOffset createdAt)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO notifications.push_deliveries
                    (id, tenant_id, member_id, kind, task_id, warehouse_id, conversation_id, in_app_notification_id, dedupe_key, status,
                     attempts, created_at)
                VALUES (@id, @tenant, @member, 'ConversationMessageReceived', NULL, NULL, @conversation, NULL, @key, 'Pending', 0, @created)
                """,
                connection);
            command.Parameters.AddWithValue("id", Guid.CreateVersion7());
            command.Parameters.AddWithValue("tenant", TenantId);
            command.Parameters.AddWithValue("member", memberId);
            command.Parameters.AddWithValue("conversation", conversationId);
            command.Parameters.AddWithValue("key", "messaging-inbound:" + Guid.CreateVersion7());
            command.Parameters.AddWithValue("created", createdAt);
            await command.ExecuteNonQueryAsync(Ct);
        }

        /// <summary>A conversation written by the Messaging context of the host, as the ingestion would leave it.</summary>
        public async Task<Guid> SeedConversationAsync(Guid tenantId, string? profileName)
        {
            using var scope = Factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
            var conversation = Conversation.Start(
                Guid.CreateVersion7(), tenantId, Guid.CreateVersion7(), "5730012" + Random.Shared.Next(10000, 99999), profileName,
                DateTimeOffset.UtcNow);
            dbContext.Conversations.Add(conversation);
            await dbContext.SaveChangesAsync(Ct);
            return conversation.Id;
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

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync(Ct))!;
        }

        public async Task<List<DeliveryRow>> DeliveriesAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                "SELECT status, skip_reason, attempts FROM notifications.push_deliveries ORDER BY created_at, id", connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var rows = new List<DeliveryRow>();
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(new DeliveryRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2)));
            }

            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            Factory.Dispose();
            await _database.DisposeAsync();
        }
    }

    private sealed record DeliveryRow(string Status, string? SkipReason, int Attempts);

    private sealed class FakePresence : ITaskNoticePresence
    {
        public bool Connected { get; set; }

        public Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) => Task.FromResult(Connected);
    }

    private sealed class ThrowingNames : IInAppNotificationNames
    {
        public Task<IReadOnlyDictionary<Guid, string>> MemberNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Names are down.");

        public Task<IReadOnlyDictionary<Guid, string>> ConversationContactNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Names are down.");
    }

    /// <summary>Records every send; there is no FCM in the tests.</summary>
    private sealed class FakePushSender : IPushSender
    {
        public ConcurrentQueue<(PushMessage Message, string Token)> Sent { get; } = new();

        public Task<PushTokenResult> SendAsync(PushMessage message, string token, CancellationToken cancellationToken)
        {
            Sent.Enqueue((message, token));
            return Task.FromResult(PushTokenResult.Accepted);
        }
    }
}
