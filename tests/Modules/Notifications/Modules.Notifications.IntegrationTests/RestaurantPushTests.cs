using System.Collections.Concurrent;
using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Push;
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

        /// <summary>La membresía del dueño: abre las cuentas, para que el destinatario no sea quien abrió la mesa.</summary>
        public Guid OwnerMemberId { get; }

        public FakePushSender Sender { get; }

        public FakePresence Presence { get; }

        public string ConnectionString => _database.GetConnectionString();

        public static async Task<Rig> StartAsync(string provider = "log", Action<IServiceCollection>? configure = null)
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
                    services.RemoveAll<IPushSender>();
                    services.AddSingleton<IPushSender>(sender);
                    services.RemoveAll<ITaskNoticePresence>();
                    services.AddSingleton<ITaskNoticePresence>(presence);
                    TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                    configure?.Invoke(services);
                });
            var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
            var ownerMemberId = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
            var rig = new Rig(database, factory, tenantId, ownerMemberId, sender, presence);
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
