using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Tenancy.Application;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure;
using Modules.Wms.Infrastructure.Messaging;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec inventario básico §5.2: el consumidor <c>wms.inventory-events</c> con un aplicador grabador. Prueba el orden por
/// documento, la marca de arranque, la idempotencia, el payload malformado y la detención de un mensaje que no pasa.</summary>
public sealed class InventoryEventsConsumerTests
{
    private const string Created = "quotations.order.created.v1";

    private static readonly Guid Tenant = Guid.Parse(TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(PostgreSqlContainer Database, QepApiFactory Factory, RecordingApplier Applier, CapturedLogs Logs)> OpenWithRecorderAsync(
        IWmsMemberDirectory? members = null)
    {
        var applier = new RecordingApplier();
        var logs = new CapturedLogs();
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.AddScoped<IInventoryEventApplier>(_ => applier);
            services.AddLogging(builder => builder.AddProvider(logs));
            if (members is not null)
            {
                services.AddScoped(_ => members);
            }
        });
        return (database, factory, applier, logs);
    }

    private static async Task<Guid> PublishAsync(
        PostgreSqlContainer database,
        Guid documentId,
        long version,
        DateTimeOffset occurredAt,
        string eventName = Created,
        string? payloadOverride = null,
        Guid? tenantId = null)
    {
        var id = Guid.CreateVersion7();
        var payload = payloadOverride
            ?? string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"tenantId":"{{tenantId ?? Tenant}}","orderId":"{{documentId}}","version":{{version}},"occurredAt":"{{occurredAt:O}}","awaitingWholesaleApproval":false,"lines":[]}""");
        await ExecuteAsync(
            database,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES (@id, @event, @payload::jsonb, @correlation, @occurredAt, 0)
            """,
            ("id", id),
            ("event", eventName),
            ("payload", payload),
            ("correlation", documentId.ToString("D", CultureInfo.InvariantCulture)),
            ("occurredAt", occurredAt));
        return id;
    }

    private static Task<int> ExpireClaimsAsync(PostgreSqlContainer database) =>
        ExecuteAsync(database, "UPDATE wms.inbox_messages SET claimed_until = now() - interval '1 second' WHERE processed_at IS NULL AND claimed_until < '9000-01-01'");

    private static WmsInventoryEventsProcessor Processor(QepApiFactory factory) =>
        factory.Services.GetRequiredService<WmsInventoryEventsProcessor>();

    private static DateTimeOffset Recent(int seconds = 0) => DateTimeOffset.UtcNow.AddMinutes(-5).AddSeconds(seconds);

    [Fact]
    public async Task ALaterMessageOfTheSameDocumentWaitsForTheOlderOne()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var document = Guid.CreateVersion7();
        var first = await PublishAsync(database, document, 1, Recent());
        var second = await PublishAsync(database, document, 2, Recent(1));
        applier.FailOnce(first);
        var processor = Processor(factory);

        await processor.ProcessBatchAsync(Ct);
        Assert.Empty(applier.Applied);

        // El viejo sigue esperando su reintento: el nuevo no pasa por encima.
        await processor.ProcessBatchAsync(Ct);
        Assert.Empty(applier.Applied);

        await ExpireClaimsAsync(database);
        await processor.ProcessBatchAsync(Ct);
        Assert.Equal([first], applier.Applied.Select(message => message.MessageId));

        await processor.ProcessBatchAsync(Ct);
        Assert.Equal([first, second], applier.Applied.Select(message => message.MessageId));
    }

    [Fact]
    public async Task DifferentDocumentsAdvanceIndependently()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        var free = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(1));
        applier.FailAlways(stuck);

        await Processor(factory).ProcessBatchAsync(Ct);

        Assert.Equal([free], applier.Applied.Select(message => message.MessageId));
    }

    [Fact]
    public async Task MessagesBeforeTheStartMarkAreIgnored()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        await PublishAsync(database, Guid.CreateVersion7(), 1, InventoryStartAt.AddDays(-1));

        var more = await Processor(factory).ProcessBatchAsync(Ct);

        Assert.False(more);
        Assert.Empty(applier.Applied);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.inbox_messages"));
    }

    [Fact]
    public async Task SameOccurredAtIsOrderedByVersion()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var document = Guid.CreateVersion7();
        var at = Recent();
        // Se escribe primero la versión 2: su Id de outbox es menor, y sólo la versión del payload desempata.
        var second = await PublishAsync(database, document, 2, at);
        var first = await PublishAsync(database, document, 1, at);
        var processor = Processor(factory);

        for (var pass = 0; pass < 3; pass++)
        {
            await processor.ProcessBatchAsync(Ct);
        }

        Assert.Equal([first, second], applier.Applied.Select(message => message.MessageId));
    }

    [Fact]
    public async Task WithinADocumentTheVersionOrdersBeforeTheClock()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var document = Guid.CreateVersion7();
        // La versión 1 quedó con una hora posterior a la de la 2 (reloj atrasado): la versión manda.
        var second = await PublishAsync(database, document, 2, Recent());
        var first = await PublishAsync(database, document, 1, Recent(30));
        var processor = Processor(factory);

        for (var pass = 0; pass < 3; pass++)
        {
            await processor.ProcessBatchAsync(Ct);
        }

        Assert.Equal([first, second], applier.Applied.Select(message => message.MessageId));
    }

    [Fact]
    public async Task AClaimHoldsForMinutesAndAFailureRetriesSoonerThanThat()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var failing = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        var passing = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(1));
        applier.FailAlways(failing);
        double heldSeconds = 0;
        applier.OnApply = async message =>
        {
            if (message.MessageId == passing)
            {
                heldSeconds = await ScalarAsync<double>(
                    database,
                    "SELECT extract(epoch FROM (claimed_until - now()))::float8 FROM wms.inbox_messages WHERE message_id = @id",
                    ("id", passing)) - await ClockSkewSecondsAsync(database);
            }
        };

        await Processor(factory).ProcessBatchAsync(Ct);

        // Mientras corre, el reclamo dura más que cualquier espera de reintento (un asiento puede aprovisionar una bodega).
        Assert.InRange(heldSeconds, 100, 145);
        // Al fallar, el reintento vuelve a la curva de Purchases: 5 s el primero.
        var retryIn = await ScalarAsync<double>(
            database,
            "SELECT extract(epoch FROM (claimed_until - now()))::float8 FROM wms.inbox_messages WHERE message_id = @id",
            ("id", failing)) - await ClockSkewSecondsAsync(database);
        Assert.InRange(retryIn, 0, 20);
    }

    // claimed_until lo escribe el proceso con el reloj del PC y se compara con now() de Postgres, que corre en un contenedor cuyo reloj
    // puede ir segundos atrás o adelante (Docker Desktop lo desfasó ~18 s el 2026-12-02). Se mide ese desfase y se descuenta, para que el
    // rango de la prueba hable del plazo del reintento y no del reloj de la máquina.
    private static async Task<double> ClockSkewSecondsAsync(PostgreSqlContainer database)
    {
        var databaseNow = await ScalarAsync<double>(database, "SELECT extract(epoch FROM clock_timestamp())::float8");
        return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 - databaseNow;
    }

    // El candado por documento de la consulta del lote busca, por correlation_id, mensajes más viejos del mismo documento. Esa búsqueda
    // (el predicado del NOT EXISTS interno) puede usar el índice; el plan de la consulta completa lo elige el planificador según el tamaño.
    [Fact]
    public async Task TheDocumentGateLookupCanUseTheOutboxCorrelationIndex()
    {
        var (database, factory, _, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var document = Guid.CreateVersion7();
        for (var version = 1; version <= 5; version++)
        {
            await PublishAsync(database, document, version, Recent(version));
        }

        await ExecuteAsync(database, "ANALYZE platform.outbox_messages");
        var plan = new System.Text.StringBuilder();
        await using (var connection = new Npgsql.NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(Ct);
            // Con tablas de juguete el planificador prefiere recorrer todo: se le quita esa opción para ver si el índice sirve a la búsqueda.
            await using (var off = new Npgsql.NpgsqlCommand("SET enable_seqscan = off; SET enable_bitmapscan = off", connection))
            {
                await off.ExecuteNonQueryAsync(Ct);
            }

            await using var explain = new Npgsql.NpgsqlCommand(
                "EXPLAIN SELECT 1 FROM platform.outbox_messages p WHERE p.correlation_id = @correlation AND p.occurred_at >= @startAt",
                connection);
            explain.Parameters.AddWithValue("correlation", document.ToString("D"));
            explain.Parameters.AddWithValue("startAt", InventoryStartAt);
            await using var reader = await explain.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                plan.AppendLine(reader.GetString(0));
            }
        }

        Assert.Contains("IX_outbox_messages_correlation_occurred", plan.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProcessedMessageIsNotAppliedTwice()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var message = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        var processor = Processor(factory);

        await processor.ProcessBatchAsync(Ct);
        await processor.ProcessBatchAsync(Ct);

        Assert.Equal([message], applier.Applied.Select(applied => applied.MessageId));
        Assert.NotNull(await ScalarAsync<DateTime?>(
            database, "SELECT processed_at FROM wms.inbox_messages WHERE message_id = @id", ("id", message)));
    }

    [Fact]
    public async Task AMalformedPayloadIsMarkedProcessedAndLogged()
    {
        var (database, factory, applier, logs) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var message = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(), payloadOverride: """{"unexpected":true}""");

        await Processor(factory).ProcessBatchAsync(Ct);

        Assert.Empty(applier.Applied);
        Assert.NotNull(await ScalarAsync<DateTime?>(
            database, "SELECT processed_at FROM wms.inbox_messages WHERE message_id = @id", ("id", message)));
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("malformed", StringComparison.Ordinal));
    }

    // Spec 2026-12-10 §2.6: un evento de una empresa con su eliminación pedida se marca procesado sin escribir nada de ella (ni
    // reserva, ni ledger, ni estado, ni detención); el mismo evento de otra empresa sí se aplica, con el aplicador real.
    [Fact]
    public async Task AnInventoryEventOfATenantBeingDeletedPostsNothing()
    {
        var logs = new CapturedLogs();
        var (database, factory) = await OpenAsync(configureServices: services => services.AddLogging(builder => builder.AddProvider(logs)));
        await using var _db = database;
        using var _f = factory;
        var witness = Guid.Parse(OtherTenantId);
        await SeedTenantAsync(factory, OtherTenantId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(Modules.Tenancy.Domain.TenantDeletion.Request(
                new Modules.Tenancy.Domain.TenantId(Tenant), "wms-api-tests", "Wms API Tests", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
            await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
        }

        var deleted = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        var other = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(1), tenantId: witness);

        await Processor(factory).ProcessBatchAsync(Ct);

        foreach (var message in new[] { deleted, other })
        {
            Assert.NotNull(await ScalarAsync<DateTime?>(
                database, "SELECT processed_at FROM wms.inbox_messages WHERE message_id = @id", ("id", message)));
        }

        foreach (var table in new[] { "stock_movements", "stock_balances", "reservations", "document_stock_states", "inventory_event_stops" })
        {
            Assert.True(
                await ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table} WHERE tenant_id = @t", ("t", Tenant)) == 0,
                $"wms.{table} has rows of the tenant being deleted");
        }

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.document_stock_states WHERE tenant_id = @t", ("t", witness)));
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(deleted.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WholesaleCancelledIsNotConsumed()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(), eventName: "quotations.order.wholesale-cancelled.v1");

        await Processor(factory).ProcessBatchAsync(Ct);

        Assert.Empty(applier.Applied);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.inbox_messages"));
    }

    [Fact]
    public async Task AMessageThatFailsTenTimesIsNoLongerClaimedAndStillBlocksItsDocument()
    {
        var (database, factory, applier, logs) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var documentId = Guid.CreateVersion7();
        var stuck = await PublishAsync(database, documentId, 1, Recent());
        var next = await PublishAsync(database, documentId, 2, Recent(1));
        var free = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(2));
        applier.FailAlways(stuck);
        var processor = Processor(factory);

        for (var attempt = 0; attempt < InventoryRetryCurve.MaxAttempts; attempt++)
        {
            await processor.ProcessBatchAsync(Ct);
            await ExpireClaimsAsync(database);
        }

        // Una pasada más: el detenido ya no se reclama, pero el siguiente del documento tampoco pasa por encima.
        await processor.ProcessBatchAsync(Ct);
        await ExpireClaimsAsync(database);
        await processor.ProcessBatchAsync(Ct);

        Assert.Equal(InventoryRetryCurve.MaxAttempts, applier.Attempts(stuck));
        Assert.Equal(
            InventoryRetryCurve.MaxAttempts,
            await ScalarAsync<int>(database, "SELECT attempts FROM wms.inbox_messages WHERE message_id = @id", ("id", stuck)));
        Assert.Null(await ScalarAsync<DateTime?>(
            database, "SELECT processed_at FROM wms.inbox_messages WHERE message_id = @id", ("id", stuck)));
        Assert.Equal([free], applier.Applied.Select(message => message.MessageId));
        Assert.DoesNotContain(next, applier.Applied.Select(message => message.MessageId));
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AStoppedMessageLeavesARecordWithTheDocumentTheEventAndTheError()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var documentId = Guid.CreateVersion7();
        var stuck = await PublishAsync(database, documentId, 1, Recent());
        applier.FailAlways(stuck);
        var processor = Processor(factory);

        for (var attempt = 0; attempt < InventoryRetryCurve.MaxAttempts; attempt++)
        {
            await processor.ProcessBatchAsync(Ct);
            await ExpireClaimsAsync(database);
        }

        // Una pasada de más no duplica la detención.
        await processor.ProcessBatchAsync(Ct);

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.inventory_event_stops WHERE message_id = @id", ("id", stuck)));
        Assert.Equal(
            "Stopped|Order|quotations.order.created.v1|10|System.InvalidOperationException|The applier failed on purpose.",
            await ScalarAsync<string>(
                database,
                """
                SELECT status || '|' || document_type || '|' || event_name || '|' || attempts || '|' || error_type || '|' || error_message
                FROM wms.inventory_event_stops WHERE message_id = @id
                """,
                ("id", stuck)));
        Assert.Equal(
            documentId,
            await ScalarAsync<Guid>(database, "SELECT document_id FROM wms.inventory_event_stops WHERE message_id = @id", ("id", stuck)));
        Assert.Equal(
            Tenant,
            await ScalarAsync<Guid>(database, "SELECT tenant_id FROM wms.inventory_event_stops WHERE message_id = @id", ("id", stuck)));
    }

    [Fact]
    public async Task AStopPublishesOneNoticePerMemberHoldingTheManagePermission()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var members = new FixedMembers([first, second]);
        var (database, factory, applier, _) = await OpenWithRecorderAsync(members);
        await using var _db = database;
        using var _f = factory;
        var documentId = Guid.CreateVersion7();
        var stuck = await PublishAsync(database, documentId, 1, Recent());
        applier.FailAlways(stuck);
        var processor = Processor(factory);

        for (var attempt = 0; attempt < InventoryRetryCurve.MaxAttempts; attempt++)
        {
            await processor.ProcessBatchAsync(Ct);
            await ExpireClaimsAsync(database);
        }

        await processor.ProcessBatchAsync(Ct);

        var stopId = await ScalarAsync<Guid>(database, "SELECT id FROM wms.inventory_event_stops WHERE message_id = @id", ("id", stuck));
        Assert.Equal([(Tenant, "wms.inventory_event.manage")], members.Asked);
        var recipients = await ScalarAsync<string>(
            database,
            """
            SELECT string_agg(payload->>'memberId', ',' ORDER BY payload->>'memberId')
            FROM platform.outbox_messages WHERE event_name = 'wms.inventory.event-stopped.v1'
            """);
        Assert.Equal(string.Join(',', new[] { first, second }.Select(id => id.ToString()).Order(StringComparer.Ordinal)), recipients);
        Assert.Equal(
            $"{Tenant}|{stopId}|Order|{documentId}",
            await ScalarAsync<string>(
                database,
                """
                SELECT (payload->>'tenantId') || '|' || (payload->>'stopId') || '|' || (payload->>'documentType') || '|' || (payload->>'documentId')
                FROM platform.outbox_messages WHERE event_name = 'wms.inventory.event-stopped.v1' LIMIT 1
                """));
    }

    [Fact]
    public async Task AStopWithNobodyToTellStillStopsTheMessage()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync(new FixedMembers([]));
        await using var _db = database;
        using var _f = factory;
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        applier.FailAlways(stuck);
        var processor = Processor(factory);

        for (var attempt = 0; attempt < InventoryRetryCurve.MaxAttempts; attempt++)
        {
            await processor.ProcessBatchAsync(Ct);
            await ExpireClaimsAsync(database);
        }

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.inventory_event_stops WHERE message_id = @id", ("id", stuck)));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'wms.inventory.event-stopped.v1'"));
    }

    [Fact]
    public async Task AttemptNineStillComesBackWithTheLongestWait()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        applier.FailAlways(stuck);
        var processor = Processor(factory);

        for (var attempt = 0; attempt < InventoryRetryCurve.MaxAttempts - 2; attempt++)
        {
            await processor.ProcessBatchAsync(Ct);
            await ExpireClaimsAsync(database);
        }

        // Tras el intento 9 queda esperando 8 horas, no detenido. La espera la fija el reloj de la aplicación, así que se mide contra el
        // mismo reloj: el `now()` del contenedor de Postgres puede ir unos segundos atrás del anfitrión.
        await processor.ProcessBatchAsync(Ct);
        var wait = await ScalarAsync<double>(
            database, "SELECT extract(epoch FROM (claimed_until - @now))::float8 FROM wms.inbox_messages WHERE message_id = @id", ("id", stuck), ("now", DateTimeOffset.UtcNow));
        Assert.Equal(InventoryRetryCurve.MaxAttempts - 1, applier.Attempts(stuck));
        Assert.InRange(wait, TimeSpan.FromHours(8).TotalSeconds - 60, TimeSpan.FromHours(8).TotalSeconds);
    }

    [Fact]
    public async Task AReclaimAfterAFailureHoldsForTheSameTwoMinutes()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var message = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        applier.FailOnce(message);
        double heldSeconds = 0;
        applier.OnApply = async applying =>
        {
            if (applier.Attempts(applying.MessageId) == 2)
            {
                heldSeconds = await ScalarAsync<double>(
                    database,
                    "SELECT extract(epoch FROM (claimed_until - now()))::float8 FROM wms.inbox_messages WHERE message_id = @id",
                    ("id", message)) - await ClockSkewSecondsAsync(database);
            }
        };
        var processor = Processor(factory);

        await processor.ProcessBatchAsync(Ct);
        await ExpireClaimsAsync(database);
        await processor.ProcessBatchAsync(Ct);

        // El reclamo del reintento dura lo mismo que el primero: la curva de reintento sólo fija la espera tras un fallo.
        Assert.InRange(heldSeconds, 100, 145);
        Assert.Equal(
            "2|true",
            await ScalarAsync<string>(
                database,
                "SELECT attempts || '|' || (processed_at IS NOT NULL)::text FROM wms.inbox_messages WHERE message_id = @id",
                ("id", message)));
    }

    [Fact]
    public async Task TwoReplicasDrainingTogetherApplyEachMessageOnce()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var messages = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            messages.Add(await PublishAsync(database, Guid.CreateVersion7(), 1, Recent(index)));
        }

        var scopes = factory.Services.GetRequiredService<IServiceScopeFactory>();
        var options = factory.Services.GetRequiredService<IOptions<WmsInventoryEventsOptions>>();
        var metrics = factory.Services.GetRequiredService<WmsMetrics>();
        var first = new WmsInventoryEventsProcessor(scopes, options, metrics, NullLogger<WmsInventoryEventsProcessor>.Instance);
        var second = new WmsInventoryEventsProcessor(scopes, options, metrics, NullLogger<WmsInventoryEventsProcessor>.Instance);

        await Task.WhenAll(first.ProcessBatchAsync(Ct), second.ProcessBatchAsync(Ct));

        Assert.Equal(messages.Order(), applier.Applied.Select(applied => applied.MessageId).Order());
        Assert.Equal(
            3L,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM wms.inbox_messages WHERE consumer = 'wms.inventory-events' AND processed_at IS NOT NULL AND attempts = 1"));
    }

    [Fact]
    public async Task AStoppedMessageIsParkedUntilTheYear9999WithItsTenAttempts()
    {
        var (database, factory, applier, _) = await OpenWithRecorderAsync();
        await using var _db = database;
        using var _f = factory;
        var stuck = await PublishAsync(database, Guid.CreateVersion7(), 1, Recent());
        applier.FailAlways(stuck);
        var processor = Processor(factory);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            await processor.ProcessBatchAsync(Ct);
            await ExpireClaimsAsync(database);
        }

        Assert.Equal(
            "true|10|true",
            await ScalarAsync<string>(
                database,
                """
                SELECT (claimed_until = '9999-12-31 00:00:00+00'::timestamptz)::text || '|' || attempts || '|' || (processed_at IS NULL)::text
                FROM wms.inbox_messages WHERE message_id = @id
                """,
                ("id", stuck)));
    }

    /// <summary>Un directorio de membresías fijo: a quién avisa un documento que se detiene.</summary>
    private sealed class FixedMembers(IReadOnlyList<Guid> allowed) : IWmsMemberDirectory
    {
        private readonly ConcurrentQueue<(Guid TenantId, string Permission)> _asked = [];

        public IReadOnlyList<(Guid TenantId, string Permission)> Asked => [.. _asked];

        public Task<IReadOnlySet<Guid>> FindActiveAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListWithPermissionAsync(Guid tenantId, string permission, CancellationToken ct)
        {
            _asked.Enqueue((tenantId, permission));
            return Task.FromResult(allowed);
        }

        public Task<bool> CanPerformAsync(Guid tenantId, Guid memberId, string permission, CancellationToken ct) =>
            Task.FromResult(allowed.Contains(memberId));

        public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    private sealed class RecordingApplier : IInventoryEventApplier
    {
        private readonly HashSet<Guid> _failOnce = [];
        private readonly HashSet<Guid> _failAlways = [];
        private readonly ConcurrentQueue<InventoryMessage> _applied = [];
        private readonly ConcurrentDictionary<Guid, int> _calls = [];

        public IReadOnlyList<InventoryMessage> Applied => [.. _applied];

        public void FailOnce(Guid messageId) => _failOnce.Add(messageId);

        public void FailAlways(Guid messageId) => _failAlways.Add(messageId);

        public void StopFailing(Guid messageId) => _failAlways.Remove(messageId);

        /// <summary>Cuántas veces se llamó al aplicador con ese mensaje, haya fallado o no.</summary>
        public int Attempts(Guid messageId) => _calls.TryGetValue(messageId, out var count) ? count : 0;

        public Func<InventoryMessage, Task>? OnApply { get; set; }

        public async Task ApplyAsync(InventoryMessage message, CancellationToken cancellationToken)
        {
            _calls.AddOrUpdate(message.MessageId, 1, (_, count) => count + 1);
            if (OnApply is not null)
            {
                await OnApply(message);
            }

            if (_failAlways.Contains(message.MessageId) || _failOnce.Remove(message.MessageId))
            {
                throw new InvalidOperationException("The applier failed on purpose.");
            }

            _applied.Enqueue(message);
        }
    }

    private sealed record CapturedEntry(LogLevel Level, string Message);

    private sealed class CapturedLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<CapturedEntry> _entries = [];

        public IReadOnlyList<CapturedEntry> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => new Capture(_entries, categoryName);

        public void Dispose()
        {
        }

        private sealed class Capture(ConcurrentQueue<CapturedEntry> entries, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => category.Contains("Wms", StringComparison.Ordinal);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    entries.Enqueue(new CapturedEntry(logLevel, formatter(state, exception)));
                }
            }
        }
    }
}
