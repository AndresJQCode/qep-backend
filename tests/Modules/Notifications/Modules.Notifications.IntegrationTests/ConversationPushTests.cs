using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Push;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 2026-12-04 (push de mensaje entrante): the push of an inbound message, from its <c>push_deliveries</c> row to the provider, against a
/// real database. The recipients' tests seed <c>messaging.message.received.v1</c> in <c>platform.outbox_messages</c>, as the ingestion writes
/// it, and drain the real consumer (<c>ConversationsPushConsumer</c>, with the real readers of Tenancy); the sending tests write the row by
/// hand. The real processor claims it and re-checks (the real gate by kind: membership, the <c>messaging</c> module and
/// <c>messaging.conversation.read</c>), with doubles only for the provider and the member's presence. <c>RunAsync</c> takes an explicit
/// <c>now</c>, so the presence wait is exercised without sleeping.
/// </summary>
public sealed class ConversationPushTests
{
    private const string Consumer = "notifications.push.conversations";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // D-2: an assigned conversation is pushed to its assignee and nobody else; the row names the conversation, never a task or a bell entry,
    // and its key is the message, so the processor sends it to that member's devices only.
    [Fact]
    public async Task AnAssignedConversationPushesOnlyItsAssignee()
    {
        await using var rig = await Rig.StartAsync();
        var (assignee, _) = await rig.NewMemberAsync();
        var (other, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(assignee, "token-assignee");
        await rig.AddDeviceAsync(other, "token-other");
        var conversation = Guid.CreateVersion7();
        var message = Guid.CreateVersion7();

        await rig.InboundAsync(conversation, assignee, messageId: message);

        var delivery = Assert.Single(await rig.ConversationDeliveriesAsync());
        Assert.Equal(
            new PushRow(rig.TenantId, assignee, "ConversationMessageReceived", conversation, null, null, null, "messaging-inbound:" + message,
                "Pending"),
            delivery);
        await rig.RunAsync();
        Assert.Equal("token-assignee", Assert.Single(rig.Sender.Sent).Token);
    }

    // D-2 and P-2: without an assignee, every active member of the tenant who can read conversations (the owner's admin role included).
    // Spec 2026-12-09 §2.6 (Q8): el entrante de una empresa con la eliminación pedida no deja filas de push (el consumidor es sólo de push:
    // su gancho corre sin entradas).
    [Fact]
    public async Task AnInboundOfATenantBeingDeletedPushesNothing()
    {
        await using var rig = await Rig.StartAsync();
        await rig.NewMemberAsync();
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(rig.Factory.Services, rig.TenantId);

        var message = await rig.InboundAsync(Guid.CreateVersion7(), assignedMemberId: null);

        Assert.Empty(await rig.ConversationDeliveriesAsync());
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, message))!.ProcessedAt);
    }

    [Fact]
    public async Task AnUnassignedConversationPushesEveryReaderOfTheTenant()
    {
        await using var rig = await Rig.StartAsync();
        var (first, _) = await rig.NewMemberAsync();
        var (second, _) = await rig.NewMemberAsync();
        var conversation = Guid.CreateVersion7();

        await rig.InboundAsync(conversation, assignedMemberId: null);

        var deliveries = await rig.ConversationDeliveriesAsync();
        Assert.Equal(
            new[] { rig.OwnerMemberId, first, second }.Order(),
            deliveries.Select(row => row.MemberId).Order());
        Assert.All(deliveries, row => Assert.Equal((rig.TenantId, conversation), (row.TenantId, row.ConversationId)));
    }

    [Fact]
    public async Task AMemberWithoutConversationReadIsNotARecipient()
    {
        await using var rig = await Rig.StartAsync();
        var (reader, _) = await rig.NewMemberAsync();
        var (withoutInbox, _) = await rig.NewMemberAsync();
        var (suspended, _) = await rig.NewMemberAsync();
        await rig.ExecuteAsync($"UPDATE tenancy.memberships SET roles = ARRAY['sin-bandeja']::text[] WHERE id = '{withoutInbox}'");
        // Nor is a membership that is no longer active, whatever its roles.
        await rig.ExecuteAsync($"UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = '{suspended}'");

        await rig.InboundAsync(Guid.CreateVersion7(), assignedMemberId: null);

        Assert.Equal(
            new[] { rig.OwnerMemberId, reader }.Order(),
            (await rig.ConversationDeliveriesAsync()).Select(row => row.MemberId).Order());
    }

    // The readers are listed by the tenant of the event: another tenant's readers never get a row, and an assignee of another tenant gets a row
    // under this tenant that the gate stops (no active membership here), so nothing reaches their devices.
    [Fact]
    public async Task NeverPushesAMemberOfAnotherTenant()
    {
        await using var rig = await Rig.StartAsync();
        var (reader, _) = await rig.NewMemberAsync();
        var (otherTenant, otherOwnerUser, _) = await RegisterOwnerAsync(rig.Factory);
        var otherOwner = await MemberIdOfAsync(rig.ConnectionString, otherTenant, otherOwnerUser);
        var (stranger, _) = await SeedMemberAsync(rig.ConnectionString, otherTenant, "Asesora de otro tenant");
        await rig.AddDeviceAsync(reader, "token-reader");
        await rig.AddDeviceAsync(stranger, "token-stranger", otherTenant);

        await rig.InboundAsync(Guid.CreateVersion7(), assignedMemberId: null);
        await rig.InboundAsync(Guid.CreateVersion7(), assignedMemberId: stranger);

        var deliveries = await rig.ConversationDeliveriesAsync();
        Assert.All(deliveries, row => Assert.Equal(rig.TenantId, row.TenantId));
        Assert.DoesNotContain(deliveries, row => row.MemberId == otherOwner);
        Assert.Single(deliveries, row => row.MemberId == stranger);
        await rig.RunAsync();
        Assert.DoesNotContain(rig.Sender.Sent, sent => sent.Token == "token-stranger");
        Assert.Contains(rig.Sender.Sent, sent => sent.Token == "token-reader");
        Assert.Contains(await rig.DeliveriesAsync(), row => (row.Status, row.SkipReason) == ("Skipped", "member_inactive"));
    }

    // P-1: an inbound the bot is going to answer is not pushed; the message is still processed, never retried.
    [Fact]
    public async Task AnInboundTheBotTookIsNotPushed()
    {
        await using var rig = await Rig.StartAsync();
        await rig.NewMemberAsync();

        var outboxId = await rig.InboundAsync(Guid.CreateVersion7(), assignedMemberId: null, automationQueued: true);

        Assert.Empty(await rig.ConversationDeliveriesAsync());
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, outboxId))?.ProcessedAt);
    }

    // §2.7: the same message republished (another outbox row) writes nothing twice: the key is the message, per member.
    [Fact]
    public async Task ARepublishedEventWritesNoSecondDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var (assignee, _) = await rig.NewMemberAsync();
        var conversation = Guid.CreateVersion7();
        var message = Guid.CreateVersion7();

        await rig.InboundAsync(conversation, assignee, messageId: message);
        await rig.InboundAsync(conversation, assignee, messageId: message);
        await rig.InboundAsync(conversation, assignedMemberId: null, messageId: message);

        var deliveries = await rig.ConversationDeliveriesAsync();
        Assert.Equal(
            new[] { rig.OwnerMemberId, assignee }.Order(),
            deliveries.Select(row => row.MemberId).Order());
    }

    [Fact]
    public async Task OffProviderWritesNoConversationDelivery()
    {
        await using var rig = await Rig.StartAsync(provider: "off");
        var (assignee, _) = await rig.NewMemberAsync();

        var assigned = await rig.InboundAsync(Guid.CreateVersion7(), assignee);
        var unassigned = await rig.InboundAsync(Guid.CreateVersion7(), assignedMemberId: null);

        Assert.Empty(await rig.ConversationDeliveriesAsync());
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, assigned))?.ProcessedAt);
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, unassigned))?.ProcessedAt);
    }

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

    // Spec 2026-12-07 A16: a tab forgotten in the background keeps the member «connected» but not «active», and must not stop the push.
    [Fact]
    public async Task AConnectedButInactiveMemberGetsThePush()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        rig.Presence.Active = false;
        var (member, _) = await rig.NewMemberAsync();
        await rig.AddDeviceAsync(member, "token-a");
        var now = DateTimeOffset.UtcNow;
        await rig.InsertDeliveryAsync(member, Guid.CreateVersion7(), now);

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

        private Rig(
            PostgreSqlContainer database,
            NotificationsApiFactory factory,
            Guid tenantId,
            Guid ownerMemberId,
            FakePushSender sender,
            FakePresence presence)
        {
            _database = database;
            Factory = factory;
            TenantId = tenantId;
            OwnerMemberId = ownerMemberId;
            Sender = sender;
            Presence = presence;
        }

        public NotificationsApiFactory Factory { get; }

        public Guid TenantId { get; }

        /// <summary>The membership of the tenant's owner: its <c>admin</c> role reads the inbox, so it is a reader too.</summary>
        public Guid OwnerMemberId { get; }

        public FakePushSender Sender { get; }

        public FakePresence Presence { get; }

        public string ConnectionString => _database.GetConnectionString();

        public static async Task<Rig> StartAsync(bool namesThrow = false, string provider = "log")
        {
            var database = await StartDatabaseAsync();
            var sender = new FakePushSender();
            var presence = new FakePresence();
            var factory = new NotificationsApiFactory(
                database.GetConnectionString(),
                settings: new Dictionary<string, string> { ["Notifications:Push:Provider"] = provider },
                configureServices: services =>
                {
                    services.RemoveAll<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>();
                    services.AddSingleton<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>(new RecordingMemberPublisher());
                    services.RemoveAll<IPushSender>();
                    services.AddSingleton<IPushSender>(sender);
                    services.RemoveAll<ITaskNoticePresence>();
                    services.AddSingleton<ITaskNoticePresence>(presence);
                    TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                    if (namesThrow)
                    {
                        services.RemoveAll<IInAppNotificationNames>();
                        services.AddScoped<IInAppNotificationNames, ThrowingNames>();
                    }
                });
            var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
            var ownerMemberId = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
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

            return new Rig(database, factory, tenantId, ownerMemberId, sender, presence);
        }

        /// <summary>A member with the factory role <c>advisor</c>, which reads the inbox (<c>messaging.conversation.read</c>).</summary>
        public async Task<(Guid MemberId, Guid UserId)> NewMemberAsync() =>
            await SeedMemberAsync(ConnectionString, TenantId, "Asesora " + Guid.NewGuid().ToString("N")[..6]);

        /// <summary><c>messaging.message.received.v1</c> as <c>InboundMessageOutbox</c> writes it (camelCase, ids and flags only), and one
        /// drain of the conversations' push consumer. Returns the outbox message's id.</summary>
        public async Task<Guid> InboundAsync(
            Guid conversationId, Guid? assignedMemberId, bool automationQueued = false, Guid? messageId = null)
        {
            var outboxId = await InsertOutboxAsync(
                ConnectionString,
                "messaging.message.received.v1",
                JsonSerializer.Serialize(
                    new
                    {
                        tenantId = TenantId,
                        conversationId,
                        messageId = messageId ?? Guid.CreateVersion7(),
                        connectionId = Guid.CreateVersion7(),
                        assignedMemberId,
                        automationQueued,
                        occurredAt = DateTimeOffset.UtcNow,
                    },
                    JsonSerializerOptions.Web));
            await DrainAsync(Factory, Consumer);
            return outboxId;
        }

        public async Task<List<PushRow>> ConversationDeliveriesAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                SELECT tenant_id, member_id, kind, conversation_id, task_id, warehouse_id, in_app_notification_id, dedupe_key, status
                FROM notifications.push_deliveries ORDER BY created_at, id
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var rows = new List<PushRow>();
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(new PushRow(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetGuid(3),
                    reader.IsDBNull(4) ? null : reader.GetGuid(4),
                    reader.IsDBNull(5) ? null : reader.GetGuid(5),
                    reader.IsDBNull(6) ? null : reader.GetGuid(6),
                    reader.GetString(7),
                    reader.GetString(8)));
            }

            return rows;
        }

        public async Task AddDeviceAsync(Guid memberId, string token, Guid? tenantId = null)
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
            command.Parameters.AddWithValue("tenant", tenantId ?? TenantId);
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

    private sealed record PushRow(
        Guid TenantId,
        Guid MemberId,
        string Kind,
        Guid? ConversationId,
        Guid? TaskId,
        Guid? WarehouseId,
        Guid? InAppNotificationId,
        string DedupeKey,
        string Status);

    private sealed class FakePresence : ITaskNoticePresence
    {
        public bool Connected { get; set; }

        public Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) => Task.FromResult(Connected);

        // Spec 2026-12-07 §2.6: «active» defaults to «connected», so the tests that never say otherwise keep their meaning.
        public bool? Active { get; set; }

        public Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(Active ?? Connected);
    }

    private sealed class ThrowingNames : IInAppNotificationNames
    {
        public Task<IReadOnlyDictionary<Guid, string>> MemberNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Names are down.");

        public Task<IReadOnlyDictionary<Guid, string>> ConversationContactNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Names are down.");

        public Task<IReadOnlyDictionary<Guid, string>> SupplierNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken) =>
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
