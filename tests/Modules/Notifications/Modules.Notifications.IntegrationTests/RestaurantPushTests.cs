using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Push;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Pos.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 982: el aviso «platos listos» al celular del mesero, desde <c>pos.check-item.ready.v1</c> hasta el proveedor, contra una base
/// real. Salón, cuenta y comandas se siembran con el dominio de Pos; el consumidor, el procesador, la compuerta y el lector son los
/// reales. Sólo son dobles el proveedor (nada llama a FCM) y la presencia.
/// </summary>
public sealed class RestaurantPushTests
{
    private const string WaiterRole = "mesero";

    private const string Consumer = "notifications.push.restaurant";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("suspended", "member_inactive")]
    [InlineData("module", "module_off")]
    [InlineData("role", "forbidden")]
    public async Task AWaiterWhoCannotServeAnymoreIsSkipped(string change, string reason)
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.InsertDeliveryAsync(waiter, check.Id.Value, DateTimeOffset.UtcNow);
        await rig.ExecuteAsync(change switch
        {
            "suspended" => $"UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = '{waiter}'",
            "module" => $"UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = '{rig.TenantId}' AND module_key = 'restaurant'",
            _ => $"UPDATE tenancy.memberships SET roles = ARRAY['sin-mesas']::text[] WHERE id = '{waiter}'",
        });

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", reason), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task AReadyItemCreatesOneDeliveryForItsWaiter()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await rig.NewWaiterAsync();
        var check = await rig.SeedCheckAsync(waiter);

        var message = await rig.ReadyEventAsync(check.Id.Value, check.ItemId.Value, waiter);

        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(
            (waiter, (Guid?)check.Id.Value, "RestaurantItemsReady", "restaurant-item-ready:" + check.ItemId.Value, "Pending",
                (DateTimeOffset?)null),
            (delivery.MemberId, delivery.CheckId, delivery.Kind, delivery.DedupeKey, delivery.Status, delivery.ClaimedUntil));
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, message))!.ProcessedAt);
    }

    [Fact]
    public async Task ARepublishedEventWritesNoSecondDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.ReadyEventAsync(check.Id.Value, check.ItemId.Value, waiter);
        await rig.RunAsync();

        await rig.ReadyEventAsync(check.Id.Value, check.ItemId.Value, waiter);

        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task ItemsReadyWhileOneWaitsShareItsDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        var check = await rig.SeedCheckAsync(waiter);

        await rig.ReadyEventAsync(check.Id.Value, check.ItemId.Value, waiter);
        await rig.ReadyEventAsync(check.Id.Value, Guid.CreateVersion7(), waiter);

        Assert.Single(await rig.DeliveriesAsync());
    }

    [Fact]
    public async Task ASecondItemAfterASentOneWaits()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.ReadyEventAsync(check.Id.Value, check.ItemId.Value, waiter);
        await rig.RunAsync();
        var sentAt = await rig.AgeDeliveryAsync(waiter, createdSecondsAgo: 2, sentSecondsAgo: 2);

        await rig.ReadyEventAsync(check.Id.Value, Guid.CreateVersion7(), waiter);

        var second = (await rig.DeliveriesAsync())[1];
        Assert.Equal(("Pending", (DateTimeOffset?)sentAt.AddSeconds(15)), (second.Status, second.ClaimedUntil));
        Assert.Equal(0, await rig.RunAsync(sentAt.AddSeconds(5)));
        Assert.Single(rig.Sender.Sent);
        Assert.Equal(1, await rig.RunAsync(sentAt.AddSeconds(16)));
        Assert.Equal(2, rig.Sender.Sent.Count);
    }

    // The window counts from when the previous notice went out, or two could ring almost together.
    [Fact]
    public async Task TheWindowCountsFromWhenThePreviousOneWasSent()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.ReadyEventAsync(check.Id.Value, check.ItemId.Value, waiter);
        await rig.RunAsync();
        var sentAt = await rig.AgeDeliveryAsync(waiter, createdSecondsAgo: 20, sentSecondsAgo: 1);

        await rig.ReadyEventAsync(check.Id.Value, Guid.CreateVersion7(), waiter);

        Assert.Equal((DateTimeOffset?)sentAt.AddSeconds(15), (await rig.DeliveriesAsync())[1].ClaimedUntil);
    }

    // Two replicas, two plates of the same waiter and check at once: without a lock neither sees the other's row. The trigger holds each
    // insert open long enough for the two to overlap.
    [Fact]
    public async Task TwoConsumersAtOnceQueueASingleNotice()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        var checkId = Guid.CreateVersion7();
        await rig.ExecuteAsync(
            """
            CREATE FUNCTION notifications.slow_push_insert() RETURNS trigger LANGUAGE plpgsql
                AS 'BEGIN PERFORM pg_sleep(2); RETURN NEW; END';
            CREATE TRIGGER slow_push_insert BEFORE INSERT ON notifications.push_deliveries
                FOR EACH ROW EXECUTE FUNCTION notifications.slow_push_insert();
            """);
        var first = await rig.InsertReadyEventAsync(checkId, Guid.CreateVersion7(), waiter);
        var second = await rig.InsertReadyEventAsync(checkId, Guid.CreateVersion7(), waiter);

        await Task.WhenAll(
            Task.Run(() => DrainAsync(rig.Factory, Consumer), Ct), Task.Run(() => DrainAsync(rig.Factory, Consumer), Ct));

        Assert.Single(await rig.DeliveriesAsync());
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, first))!.ProcessedAt);
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, second))!.ProcessedAt);
    }

    // A claimed row may already have asked what is ready, so it must not hide a new plate.
    [Fact]
    public async Task AClaimedDeliveryDoesNotHideANewItem()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        var check = await rig.SeedCheckAsync(waiter);
        await rig.ReadyEventAsync(check.Id.Value, check.ItemId.Value, waiter);
        await rig.ExecuteAsync(
            "UPDATE notifications.push_deliveries SET attempts = 1, claimed_until = now() + interval '2 minutes' "
            + $"WHERE member_id = '{waiter}'");

        await rig.ReadyEventAsync(check.Id.Value, Guid.CreateVersion7(), waiter);

        Assert.Equal(2, (await rig.DeliveriesAsync()).Count);
    }

    [Fact]
    public async Task EachWaiterAndEachCheckHasItsOwnDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var laura = await rig.NewWaiterAsync();
        var andres = await rig.NewWaiterAsync();
        var checkId = Guid.CreateVersion7();
        var otherCheckId = Guid.CreateVersion7();

        await rig.ReadyEventAsync(checkId, Guid.CreateVersion7(), laura);
        await rig.ReadyEventAsync(checkId, Guid.CreateVersion7(), andres);
        await rig.ReadyEventAsync(otherCheckId, Guid.CreateVersion7(), laura);

        var deliveries = await rig.DeliveriesAsync();
        Assert.Equal(3, deliveries.Count);
        Assert.All(deliveries, delivery => Assert.Null(delivery.ClaimedUntil));
    }

    [Fact]
    public async Task OffProviderWritesNoRestaurantDelivery()
    {
        await using var rig = await Rig.StartAsync(provider: "off");
        var waiter = await rig.NewWaiterAsync();

        var message = await rig.ReadyEventAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), waiter);

        Assert.Empty(await rig.DeliveriesAsync());
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, message))!.ProcessedAt);
    }

    [Fact]
    public async Task ATenantBeingDeletedGetsNoRestaurantDelivery()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(rig.Factory.Services, rig.TenantId);

        var message = await rig.ReadyEventAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), waiter);

        Assert.Empty(await rig.DeliveriesAsync());
        Assert.NotNull((await FindInboxAsync(rig.ConnectionString, Consumer, message))!.ProcessedAt);
    }

    [Fact]
    public async Task ABrokenEventDoesNotHoldBackTheNext()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        var broken = await InsertOutboxAsync(
            rig.ConnectionString,
            "pos.check-item.ready.v1",
            JsonSerializer.Serialize(new { tenantId = rig.TenantId, checkId = Guid.CreateVersion7(), itemId = Guid.CreateVersion7() }),
            DateTimeOffset.UtcNow.AddSeconds(-1));
        var checkId = Guid.CreateVersion7();

        await rig.ReadyEventAsync(checkId, Guid.CreateVersion7(), waiter);

        Assert.Equal(checkId, Assert.Single(await rig.DeliveriesAsync()).CheckId);
        Assert.Null((await FindInboxAsync(rig.ConnectionString, Consumer, broken))!.ProcessedAt);
    }

    [Fact]
    public async Task TheWaiterGetsTheCheckAndTheCurrentTableName()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        var other = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        await rig.AddDeviceAsync(waiter, "token-b");
        await rig.AddDeviceAsync(other, "token-other");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.InsertDeliveryAsync(waiter, check.Id.Value, DateTimeOffset.UtcNow);
        await rig.ChangeAsync(check.Id, loaded => loaded.MoveTo(check.OtherTable));

        await rig.RunAsync();

        Assert.Equal(["token-a", "token-b"], rig.Sender.Sent.Select(sent => sent.Token).Order(StringComparer.Ordinal));
        Assert.All(rig.Sender.Sent, sent => Assert.Equal(
            ("RestaurantItemsReady", rig.TenantId, (Guid?)check.Id.Value, "Mesa 2", (Guid?)null, (Guid?)null, (Guid?)null),
            (sent.Message.Kind, sent.Message.TenantId, sent.Message.CheckId, sent.Message.TableName, sent.Message.TaskId,
                sent.Message.ConversationId, sent.Message.NotificationId)));
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NothingReadyIsSkippedWithItsReason(bool served)
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.InsertDeliveryAsync(waiter, check.Id.Value, DateTimeOffset.UtcNow);
        await rig.ChangeAsync(check.Id, loaded =>
        {
            if (served)
            {
                loaded.MarkItemServed(check.ItemId, new MemberId(waiter), DateTimeOffset.UtcNow);
            }
            else
            {
                loaded.CancelItem(check.ItemId, "cambió", new MemberId(waiter), DateTimeOffset.UtcNow);
            }
        });

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "nothing_ready"), (delivery.Status, delivery.SkipReason));
    }

    [Fact]
    public async Task ATenantWithoutWmsStillGetsRestaurantPushes()
    {
        await using var rig = await Rig.StartAsync();
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.ExecuteAsync(
            $"UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = '{rig.TenantId}' AND module_key = 'wms'");
        await rig.InsertDeliveryAsync(waiter, check.Id.Value, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
    }

    [Fact]
    public async Task AnotherWaitersReadyItemDoesNotCount()
    {
        await using var rig = await Rig.StartAsync();
        var laura = await rig.NewWaiterAsync();
        var andres = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(laura, "token-laura");
        var check = await rig.SeedCheckAsync(laura);
        await rig.ChangeAsync(check.Id, loaded =>
        {
            loaded.MarkItemServed(check.ItemId, new MemberId(laura), DateTimeOffset.UtcNow);
            var round = Rig.Send(loaded, andres);
            loaded.MarkItemReady(round.Items[0].Id, new MemberId(andres), DateTimeOffset.UtcNow);
        });
        await rig.InsertDeliveryAsync(laura, check.Id.Value, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        Assert.Equal("nothing_ready", Assert.Single(await rig.DeliveriesAsync()).SkipReason);
    }

    [Fact]
    public async Task AnActiveWaiterIsPushedAnyway()
    {
        await using var rig = await Rig.StartAsync();
        rig.Presence.Connected = true;
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        await rig.InsertDeliveryAsync(waiter, check.Id.Value, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task ALateRetryAsksAgain()
    {
        await using var rig = await Rig.StartAsync();
        rig.Sender.Result = PushTokenResult.Retry;
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        var now = DateTimeOffset.UtcNow;
        await rig.InsertDeliveryAsync(waiter, check.Id.Value, now);
        await rig.RunAsync(now);
        await rig.ChangeAsync(
            check.Id, loaded => loaded.MarkItemServed(check.ItemId, new MemberId(waiter), DateTimeOffset.UtcNow));

        await rig.RunAsync(now.AddSeconds(31));

        Assert.Single(rig.Sender.Sent);
        var delivery = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal(("Skipped", "nothing_ready"), (delivery.Status, delivery.SkipReason));
    }

    // Without the read nobody knows whether the notice is still true: nothing goes out and the row waits for its lease.
    [Fact]
    public async Task AFailedReadIsRetriedAndNotSent()
    {
        var failure = new PortFailure { Fails = true };
        await using var rig = await Rig.StartAsync(configure: services =>
        {
            var real = services.Single(descriptor => descriptor.ServiceType == typeof(IReadyItemsReader));
            services.Remove(real);
            services.AddScoped(provider => SwitchablePort.Around(
                (IReadyItemsReader)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), failure));
        });
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, "token-a");
        var check = await rig.SeedCheckAsync(waiter);
        var now = DateTimeOffset.UtcNow;
        await rig.InsertDeliveryAsync(waiter, check.Id.Value, now);

        await rig.RunAsync(now);

        Assert.Empty(rig.Sender.Sent);
        Assert.Equal("Pending", Assert.Single(await rig.DeliveriesAsync()).Status);

        failure.Fails = false;
        await rig.RunAsync(now.AddMinutes(3));

        Assert.Single(rig.Sender.Sent);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
    }

    [Fact]
    public async Task TheKitchenMarkReachesOnlyTheWaiterWhoSentIt()
    {
        await using var rig = await Rig.StartAsync();
        var laura = await rig.NewWaiterAsync();
        var andres = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(laura, "token-laura");
        await rig.AddDeviceAsync(andres, "token-andres");
        var check = await rig.SeedCheckAsync(laura, ready: false);
        using var kitchen = rig.KitchenClient();

        var first = await rig.MarkReadyAsync(kitchen, check.ItemId.Value);
        var second = await rig.MarkReadyAsync(kitchen, check.ItemId.Value);
        await DrainAsync(rig.Factory, Consumer);
        await rig.RunAsync();

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        Assert.Equal(laura, Assert.Single(await rig.DeliveriesAsync()).MemberId);
        Assert.Equal("token-laura", Assert.Single(rig.Sender.Sent).Token);
    }

    // CA-5: with the host in Trace and the real log sender, neither the device token nor the table's name is logged or stored.
    [Fact]
    public async Task NeitherTheTokenNorTheTableNameReachTheLogs()
    {
        const string table = "SENTINEL-MESA";
        const string token = "SENTINEL-TOKEN";
        var logs = new CapturingLoggerProvider();
        await using var rig = await Rig.StartAsync(fakeSender: false, configure: services =>
        {
            services.PostConfigure<LoggerFilterOptions>(options =>
            {
                options.Rules.Clear();
                options.MinLevel = LogLevel.Trace;
            });
            services.AddSingleton<ILoggerProvider>(logs);
        });
        var waiter = await rig.NewWaiterAsync();
        await rig.AddDeviceAsync(waiter, token);
        var check = await rig.SeedCheckAsync(waiter, table, ready: false);
        using var kitchen = rig.KitchenClient();
        logs.Entries.Clear();

        var marked = await rig.MarkReadyAsync(kitchen, check.ItemId.Value);
        await DrainAsync(rig.Factory, Consumer);
        await rig.RunAsync();

        // Sanity: the mark went through, the push went out and the log was really captured.
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        Assert.Equal("Sent", Assert.Single(await rig.DeliveriesAsync()).Status);
        Assert.Contains(logs.Entries, entry =>
            entry.Contains("would be sent (log provider)", StringComparison.Ordinal)
            && entry.Contains(check.Id.Value.ToString(), StringComparison.Ordinal));
        foreach (var needle in new[] { table, token })
        {
            Assert.False(
                logs.Entries.Any(entry => entry.Contains(needle, StringComparison.Ordinal)), $"A log line carries {needle}.");
        }

        Assert.Equal(0L, await rig.ScalarAsync<long>(
            $"SELECT count(*) FROM notifications.push_deliveries AS entry WHERE entry::text LIKE '%{table}%'"));
        Assert.Equal(0L, await rig.ScalarAsync<long>(
            $"SELECT count(*) FROM platform.outbox_messages AS entry WHERE entry::text LIKE '%{table}%'"));
    }

    /// <summary>Un plato de una comanda: su id y la cuenta.</summary>
    private sealed record Seeded(TableCheck Check, DiningTable OtherTable)
    {
        public TableCheckId Id => Check.Id;

        public CheckItemId ItemId => Check.Rounds[0].Items[0].Id;
    }

    private sealed record DeliveryRow(
        Guid MemberId,
        Guid? CheckId,
        string Kind,
        string Status,
        string? SkipReason,
        int Attempts,
        string DedupeKey,
        DateTimeOffset? ClaimedUntil,
        DateTimeOffset CreatedAt);

    private sealed class Rig : IAsyncDisposable
    {
        private readonly PostgreSqlContainer _database;

        private Rig(
            PostgreSqlContainer database,
            NotificationsApiFactory factory,
            Guid tenantId,
            Guid ownerMemberId,
            Guid ownerUserId,
            FakePushSender sender,
            FakePresence presence)
        {
            _database = database;
            Factory = factory;
            TenantId = tenantId;
            OwnerMemberId = ownerMemberId;
            OwnerUserId = ownerUserId;
            Sender = sender;
            Presence = presence;
        }

        public NotificationsApiFactory Factory { get; }

        public Guid TenantId { get; }

        /// <summary>La membresía del dueño: abre las cuentas, para que el destinatario no sea quien abrió la mesa.</summary>
        public Guid OwnerMemberId { get; }

        public Guid OwnerUserId { get; }

        public FakePushSender Sender { get; }

        public FakePresence Presence { get; }

        public string ConnectionString => _database.GetConnectionString();

        /// <summary><paramref name="fakeSender"/> in <c>false</c> leaves the real log sender of the <c>log</c> provider.</summary>
        public static async Task<Rig> StartAsync(
            string provider = "log", bool fakeSender = true, Action<IServiceCollection>? configure = null)
        {
            var database = await StartDatabaseAsync();
            var sender = new FakePushSender();
            var presence = new FakePresence();
            var factory = new NotificationsApiFactory(
                database.GetConnectionString(),
                settings: new Dictionary<string, string>
                {
                    ["Notifications:Push:Provider"] = provider,
                    ["Entitlements:GrantDefaultModulesOnSignup"] = "true",
                },
                configureServices: services =>
                {
                    services.RemoveAll<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>();
                    services.AddSingleton<BuildingBlocks.Application.Realtime.IRealtimeMemberPublisher>(new RecordingMemberPublisher());
                    if (fakeSender)
                    {
                        services.RemoveAll<IPushSender>();
                        services.AddSingleton<IPushSender>(sender);
                    }

                    services.RemoveAll<ITaskNoticePresence>();
                    services.AddSingleton<ITaskNoticePresence>(presence);
                    TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                    configure?.Invoke(services);
                });
            var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
            var ownerMemberId = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
            var rig = new Rig(database, factory, tenantId, ownerMemberId, ownerUserId, sender, presence);
            await rig.ExecuteAsync(
                $"""
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES ('{tenantId}', 'pos', now(), 'seed'), ('{tenantId}', 'restaurant', now(), 'seed')
                ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
                """);
            await SeedRoleAsync(rig.ConnectionString, tenantId, WaiterRole, "restaurant.table.serve");
            return rig;
        }

        public async Task<Guid> NewWaiterAsync()
        {
            var (memberId, _) = await SeedMemberAsync(ConnectionString, TenantId, "Mesero " + Guid.NewGuid().ToString("N")[..6]);
            await SetMembershipAsync(ConnectionString, memberId, WaiterRole, "Active");
            return memberId;
        }

        /// <summary>Un salón con «Mesa 1» y «Mesa 2», y en la primera una cuenta con un plato de <paramref name="waiter"/>.</summary>
        public async Task<Seeded> SeedCheckAsync(Guid waiter, string tableName = "Mesa 1", bool ready = true)
        {
            var now = DateTimeOffset.UtcNow;
            var floor = Floor.CreateDefault(TenantId);
            floor.Replace(
                new FloorLayoutInput(
                    18.5m, 12.25m, [],
                    [
                        new(Guid.CreateVersion7(), tableName, 2, TableShape.Rectangular, 3m, 3m, 1.5m, 0.75m, 0m),
                        new(Guid.CreateVersion7(), "Mesa 2", 2, TableShape.Rectangular, 8m, 3m, 1.5m, 0.75m, 0m),
                    ],
                    []),
                new HashSet<Guid>(), now);
            var first = floor.Tables.Single(table => table.Name == tableName);
            var check = TableCheck.Open(
                new TableCheckId(Guid.CreateVersion7()), TenantId, first, 2, new MemberId(OwnerMemberId), "Dueño", now);
            var round = Send(check, waiter);
            if (ready)
            {
                check.MarkItemReady(round.Items[0].Id, new MemberId(OwnerMemberId), now);
            }

            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            db.Floors.Add(floor);
            db.TableChecks.Add(check);
            await db.SaveChangesAsync(Ct);
            return new Seeded(check, floor.Tables.Single(table => table.Name == "Mesa 2"));
        }

        /// <summary>Como un caso de uso: transacción, cuenta con candado y platos, cambio y guardado.</summary>
        public async Task ChangeAsync(TableCheckId id, Action<TableCheck> change)
        {
            using var scope = Factory.Services.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            var loaded = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
                .FindWithRoundsAsync(TenantId, id, forUpdate: true, Ct);
            Assert.NotNull(loaded);
            change(loaded);
            await unitOfWork.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        public static KitchenRound Send(TableCheck check, Guid waiter) =>
            check.SendRound(
                new KitchenRoundId(Guid.CreateVersion7()),
                [new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", "Hamburguesa", 1m, 18_500m, 8, null, false)],
                "COP", PriceRounding.LegacyFor("COP"), new MemberId(waiter), "Mesero", DateTimeOffset.UtcNow);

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

        /// <summary>La fila que el consumidor escribe para un mesero y una cuenta.</summary>
        public async Task InsertDeliveryAsync(Guid memberId, Guid checkId, DateTimeOffset createdAt)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO notifications.push_deliveries
                    (id, tenant_id, member_id, kind, restaurant_check_id, dedupe_key, status, attempts, created_at)
                VALUES (@id, @tenant, @member, 'RestaurantItemsReady', @check, @key, 'Pending', 0, @created)
                """,
                connection);
            command.Parameters.AddWithValue("id", Guid.CreateVersion7());
            command.Parameters.AddWithValue("tenant", TenantId);
            command.Parameters.AddWithValue("member", memberId);
            command.Parameters.AddWithValue("check", checkId);
            command.Parameters.AddWithValue("key", "restaurant-item-ready:" + Guid.CreateVersion7());
            command.Parameters.AddWithValue("created", createdAt);
            await command.ExecuteNonQueryAsync(Ct);
        }

        /// <summary><c>pos.check-item.ready.v1</c> as Pos writes it (camelCase, ids only), and one drain of the restaurant's push consumer.
        /// Returns the outbox message's id.</summary>
        public async Task<Guid> ReadyEventAsync(Guid checkId, Guid itemId, Guid waiterId)
        {
            var id = await InsertReadyEventAsync(checkId, itemId, waiterId);
            await DrainAsync(Factory, Consumer);
            return id;
        }

        /// <summary>The event alone, without draining it.</summary>
        public Task<Guid> InsertReadyEventAsync(Guid checkId, Guid itemId, Guid waiterId) =>
            InsertOutboxAsync(
                ConnectionString,
                "pos.check-item.ready.v1",
                JsonSerializer.Serialize(new { tenantId = TenantId, checkId, itemId, waiterId, occurredAt = DateTimeOffset.UtcNow }));

        /// <summary>Moves a member's sent delivery back in time, against the database's clock. Returns when it was sent.</summary>
        public async Task<DateTimeOffset> AgeDeliveryAsync(Guid memberId, int createdSecondsAgo, int sentSecondsAgo)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                UPDATE notifications.push_deliveries
                SET created_at = now() - make_interval(secs => @created), completed_at = now() - make_interval(secs => @sent)
                WHERE member_id = @member AND status = 'Sent'
                RETURNING completed_at
                """,
                connection);
            command.Parameters.AddWithValue("created", (double)createdSecondsAgo);
            command.Parameters.AddWithValue("sent", (double)sentSecondsAgo);
            command.Parameters.AddWithValue("member", memberId);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            return reader.GetFieldValue<DateTimeOffset>(0);
        }

        /// <summary>Quien marca listo en cocina: el dueño, con el stub de desarrollo y sólo el permiso de cocina.</summary>
        public HttpClient KitchenClient()
        {
            var client = ClientFor(Factory, TenantId, OwnerUserId);
            client.DefaultRequestHeaders.Add("X-Permissions", "restaurant.kitchen.operate");
            return client;
        }

        public Task<HttpResponseMessage> MarkReadyAsync(HttpClient client, Guid itemId) =>
            client.PostAsync(
                new Uri($"/api/v1/tenants/{TenantId}/restaurant/items/{itemId}/ready", UriKind.Relative), content: null, Ct);

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync(Ct))!;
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

        public async Task<List<DeliveryRow>> DeliveriesAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                SELECT member_id, restaurant_check_id, kind, status, skip_reason, attempts, dedupe_key, claimed_until, created_at
                FROM notifications.push_deliveries ORDER BY created_at, id
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var rows = new List<DeliveryRow>();
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(new DeliveryRow(
                    reader.GetGuid(0),
                    reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetInt32(5),
                    reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                    reader.GetFieldValue<DateTimeOffset>(8)));
            }

            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            Factory.Dispose();
            await _database.DisposeAsync();
        }
    }

    private sealed class FakePresence : ITaskNoticePresence
    {
        public bool Connected { get; set; }

        public Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) => Task.FromResult(Connected);

        public Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) => Task.FromResult(Connected);
    }

    /// <summary>Records every send; there is no FCM in the tests.</summary>
    private sealed class FakePushSender : IPushSender
    {
        public ConcurrentQueue<(PushMessage Message, string Token)> Sent { get; } = new();

        public PushTokenResult Result { get; set; } = PushTokenResult.Accepted;

        public Task<PushTokenResult> SendAsync(PushMessage message, string token, CancellationToken cancellationToken)
        {
            Sent.Enqueue((message, token));
            return Task.FromResult(Result);
        }
    }
}
