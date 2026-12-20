using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure;
using Modules.Quotations.Infrastructure.Messaging;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Quotations consume <c>wms.outbound.packed.v1</c> (spec WMS T7 §5.6, D-13, D-15, D-16): un pedido abierto y sin preparar queda <c>Prepared</c>
/// firmado por quien terminó el empaque, con <c>origin = WmsPacking</c> (el inventario básico no descuenta otra vez) y el archivado automático
/// de la consola; uno ya preparado, anulado o archivado se deja como está. El worker no corre en el host de prueba: cada prueba vacía el lote
/// a mano.
/// </summary>
public sealed class WmsOrderPackedConsumerTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    private static readonly string[] AllPermissions =
    [
        .. ApproverPermissions, OrdersPermissions.OrderInvoice, OrdersPermissions.OrderCancel,
    ];

    private static async Task<OrderResponse> CreateOrderAsync(HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var variantId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, variantId);
        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/order", new ConvertQuotationToOrderRequest(null, []), Ct);
        response.EnsureSuccessStatusCode();
        var order = await response.Content.ReadConvertedOrderAsync(Ct);
        Assert.NotNull(order);
        return order;
    }

    private static async Task PostActionAsync(HttpClient client, Guid tenantId, Guid orderId, string action, object? body = null)
    {
        var url = $"/api/v1/tenants/{tenantId}/orders/{orderId}/{action}";
        var response = body is null ? await client.PostAsync(url, content: null, Ct) : await client.PostAsJsonAsync(url, body, Ct);
        Assert.True(response.IsSuccessStatusCode, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static async Task<OrderResponse> GetOrderAsync(HttpClient client, Guid tenantId, Guid orderId) =>
        (await client.GetFromJsonAsync<OrderDetailResponse>($"{OrdersUrl(tenantId)}/{orderId}", Ct))!.Order;

    // El payload lo arma el record real del WMS, como lo escribe PublishOutboundPacked.
    private static async Task PublishPackedAsync(QepApiFactory factory, Guid tenantId, Guid orderId, Guid packedBy, string? rawPayload = null)
    {
        var json = rawPayload ?? JsonSerializer.Serialize(new OutboundPackedEvent(
            tenantId, Guid.CreateVersion7(), orderId, "PED-1", Guid.CreateVersion7(), DateTimeOffset.UtcNow, packedBy, 3, false, 1,
            [new OutboundPackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 1m)]));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({Guid.CreateVersion7()}, 'wms.outbound.packed.v1', CAST({json} AS jsonb), {orderId.ToString("D")}, now(), 0)
            """,
            Ct);
    }

    private static async Task DrainAsync(QepApiFactory factory)
    {
        var processor = factory.Services.GetRequiredService<QuotationsWmsEventsProcessor>();
        while (await processor.ProcessBatchAsync(Ct))
        {
        }
    }

    private static async Task<IReadOnlyList<string?>> PreparedOriginsAsync(QepApiFactory factory, Guid orderId) =>
        [
            .. (await OutboxMessagesAsync(factory, "quotations.order.prepared.v1"))
                .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement)
                .Where(payload => payload.GetProperty("orderId").GetGuid() == orderId)
                .Select(payload => payload.GetProperty("origin").GetString()),
        ];

    [Fact]
    public async Task APackedEventPreparesTheOrderWithWmsPacking()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        var packer = Guid.CreateVersion7();

        await PublishPackedAsync(factory, tenantId, order.Id, packer);
        await DrainAsync(factory);

        var prepared = await GetOrderAsync(client, tenantId, order.Id);
        Assert.Equal(("Open", "Prepared"), (prepared.Status, prepared.FulfillmentStatus));
        Assert.Equal([OrderEventOrigins.WmsPacking], await PreparedOriginsAsync(factory, order.Id));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var history = await db.OrderHistoryEntries.AsNoTracking()
            .Where(entry => entry.OrderId == new Modules.Quotations.Domain.OrderId(order.Id))
            .ToListAsync(Ct);
        Assert.Contains(history, entry => entry.EventType == Modules.Quotations.Domain.OrderHistoryEventType.Prepared
            && entry.MemberId == new Modules.Quotations.Domain.MemberId(packer));
    }

    [Fact]
    public async Task AnAlreadyPreparedOrderIsLeftAlone()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await PostActionAsync(client, tenantId, order.Id, "prepare");
        var before = await GetOrderAsync(client, tenantId, order.Id);

        await PublishPackedAsync(factory, tenantId, order.Id, Guid.CreateVersion7());
        await DrainAsync(factory);

        Assert.Equal(before.Version, (await GetOrderAsync(client, tenantId, order.Id)).Version);
        Assert.Equal([OrderEventOrigins.Manual], await PreparedOriginsAsync(factory, order.Id));
    }

    [Fact]
    public async Task ACancelledOrArchivedOrderIsLeftAlone()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var cancelled = await CreateOrderAsync(client, factory, tenantId);
        await PostActionAsync(client, tenantId, cancelled.Id, "cancel", new { reason = "Sin stock" });
        var archived = await CreateOrderAsync(client, factory, tenantId);
        await PostActionAsync(client, tenantId, archived.Id, "archive");

        await PublishPackedAsync(factory, tenantId, cancelled.Id, Guid.CreateVersion7());
        await PublishPackedAsync(factory, tenantId, archived.Id, Guid.CreateVersion7());
        await DrainAsync(factory);

        Assert.Equal(("Cancelled", "NotPrepared"), ((await GetOrderAsync(client, tenantId, cancelled.Id)) is var c ? (c.Status, c.FulfillmentStatus) : default));
        Assert.Equal(("Archived", "NotPrepared"), ((await GetOrderAsync(client, tenantId, archived.Id)) is var a ? (a.Status, a.FulfillmentStatus) : default));
        Assert.Empty(await PreparedOriginsAsync(factory, cancelled.Id));
        Assert.Empty(await PreparedOriginsAsync(factory, archived.Id));
    }

    [Fact]
    public async Task AMalformedPackedEventIsMarkedProcessedAndCounted()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        long failures = 0;
        var meter = factory.Services.GetRequiredService<QuotationsMetrics>().Meter;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == "qep.quotations.wms_packed.failures")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref failures, value));
        listener.Start();

        await PublishPackedAsync(factory, tenantId, order.Id, Guid.Empty, rawPayload: """{"tenantId":"no-es-un-guid"}""");
        await DrainAsync(factory);

        Assert.True(Interlocked.Read(ref failures) >= 1);
        Assert.Equal(("Open", "NotPrepared"), ((await GetOrderAsync(client, tenantId, order.Id)) is var o ? (o.Status, o.FulfillmentStatus) : default));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var pending = await db.Database
            .SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages m
                WHERE m.event_name = 'wms.outbound.packed.v1' AND m.correlation_id = {order.Id.ToString("D")}
                  AND NOT EXISTS (SELECT 1 FROM quotations.inbox_messages i
                                  WHERE i.message_id = m.id AND i.consumer = 'quotations.wms-events' AND i.processed_at IS NOT NULL)
                """)
            .ToListAsync(Ct);
        Assert.Equal(0, pending.Single());
    }

    // Regla de eliminación de empresa: el evento de una empresa con su eliminación pedida se marca procesado sin efecto
    // (ni pedido preparado, ni historia, ni evento de salida) y no cuenta como falla. La eliminación se pide por el agregado.
    [Fact]
    public async Task APackedEventOfATenantBeingDeletedIsProcessedWithoutEffect()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await using (var deletionScope = factory.Services.CreateAsyncScope())
        {
            deletionScope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(TenantDeletion.Request(
                new Modules.Tenancy.Domain.TenantId(tenantId), "quotations-api-tests", "Quotations API Tests", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
            await deletionScope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
        }

        await PublishPackedAsync(factory, tenantId, order.Id, Guid.CreateVersion7());
        await DrainAsync(factory);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var orderId = new Modules.Quotations.Domain.OrderId(order.Id);
        var stored = await db.Orders.AsNoTracking().SingleAsync(candidate => candidate.Id == orderId, Ct);
        Assert.NotEqual(Modules.Quotations.Domain.OrderFulfillmentStatus.Prepared, stored.FulfillmentStatus);
        Assert.Empty(await PreparedOriginsAsync(factory, order.Id));
        Assert.DoesNotContain(
            await db.OrderHistoryEntries.AsNoTracking().Where(entry => entry.OrderId == orderId).ToListAsync(Ct),
            entry => entry.EventType == Modules.Quotations.Domain.OrderHistoryEventType.Prepared);
        // Procesado: no queda pendiente, así que el siguiente lote no lo vuelve a tomar.
        var pending = await db.Database
            .SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages m
                WHERE m.event_name = 'wms.outbound.packed.v1' AND m.correlation_id = {order.Id.ToString("D")}
                  AND NOT EXISTS (SELECT 1 FROM quotations.inbox_messages i
                                  WHERE i.message_id = m.id AND i.consumer = 'quotations.wms-events' AND i.processed_at IS NOT NULL)
                """)
            .ToListAsync(Ct);
        Assert.Equal(0, pending.Single());
    }

    private sealed record InboxRow(DateTimeOffset? ProcessedAt, DateTimeOffset? ClaimedUntil, int Attempts);

    private static async Task<InboxRow> InboxRowAsync(QepApiFactory factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var rows = await db.Database
            .SqlQuery<InboxRow>($"""
                SELECT i.processed_at AS "ProcessedAt", i.claimed_until AS "ClaimedUntil", i.attempts AS "Attempts"
                FROM quotations.inbox_messages i JOIN platform.outbox_messages m ON m.id = i.message_id
                WHERE i.consumer = 'quotations.wms-events' AND m.correlation_id = {orderId.ToString("D")}
                """)
            .ToListAsync(Ct);
        return Assert.Single(rows);
    }

    // Dos réplicas sobre el mismo mensaje: el reclamo del inbox deja que sólo una prepare el pedido.
    [Fact]
    public async Task TwoReplicasPrepareAnOrderOnce()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await PublishPackedAsync(factory, tenantId, order.Id, Guid.CreateVersion7());
        var scopes = factory.Services.GetRequiredService<IServiceScopeFactory>();
        var metrics = factory.Services.GetRequiredService<QuotationsMetrics>();
        var first = new QuotationsWmsEventsProcessor(scopes, metrics, NullLogger<QuotationsWmsEventsProcessor>.Instance);
        var second = new QuotationsWmsEventsProcessor(scopes, metrics, NullLogger<QuotationsWmsEventsProcessor>.Instance);

        await Task.WhenAll(first.ProcessBatchAsync(Ct), second.ProcessBatchAsync(Ct));

        Assert.Equal("Prepared", (await GetOrderAsync(client, tenantId, order.Id)).FulfillmentStatus);
        Assert.Equal([OrderEventOrigins.WmsPacking], await PreparedOriginsAsync(factory, order.Id));
        var row = await InboxRowAsync(factory, order.Id);
        Assert.NotNull(row.ProcessedAt);
        Assert.Equal(1, row.Attempts);
    }

    private enum InterferenceMode
    {
        FailFirstSave,
        FinishElsewhereOnBegin,
    }

    /// <summary>Lo que hace el decorador de la unidad de trabajo, una sola vez: hacer fallar el primer guardado (anotando hasta cuándo
    /// estaba reclamado el mensaje mientras se procesaba) o terminar el mensaje «desde otra réplica» justo después de abrir la
    /// transacción. Lee y escribe en un scope aparte, con su propia conexión.</summary>
    private sealed class Interference(InterferenceMode mode, QepApiFactory factory, Guid orderId)
    {
        private int fired;

        public DateTimeOffset? ClaimedUntilWhileProcessing { get; private set; }

        public async Task AfterBeginAsync()
        {
            if (mode != InterferenceMode.FinishElsewhereOnBegin || Interlocked.Exchange(ref fired, 1) != 0)
            {
                return;
            }

            await ExecuteOnInboxAsync(factory, orderId, "processed_at = now()");
        }

        public async Task BeforeSaveAsync()
        {
            if (mode != InterferenceMode.FailFirstSave || Interlocked.Exchange(ref fired, 1) != 0)
            {
                return;
            }

            ClaimedUntilWhileProcessing = (await InboxRowAsync(factory, orderId)).ClaimedUntil;
            throw new InvalidOperationException("Falla provocada en el primer guardado.");
        }
    }

    private sealed class InterferingUnitOfWork(IQuotationsUnitOfWork inner, Interference interference) : IQuotationsUnitOfWork
    {
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            await interference.BeforeSaveAsync();
            return await inner.SaveChangesAsync(cancellationToken);
        }

        public async Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            var transaction = await inner.BeginTransactionAsync(cancellationToken);
            await interference.AfterBeginAsync();
            return transaction;
        }

        public void DiscardPendingChanges() => inner.DiscardPendingChanges();
    }

    /// <summary>Hora de la app asignable. El reclamo y la espera de la curva se escriben con <c>IClock</c>: con la hora fija, lo que tarde
    /// el arranque del host derivado o la máquina cargada no entra en las cuentas de la prueba.</summary>
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private static WebApplicationFactory<Program> WithInterference(QepApiFactory factory, Interference interference, FakeClock? clock = null) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<IQuotationsUnitOfWork>(provider =>
                new InterferingUnitOfWork(new QuotationsUnitOfWork(provider.GetRequiredService<QuotationsDbContext>()), interference));
            if (clock is not null)
            {
                services.RemoveAll<IClock>();
                services.AddSingleton<IClock>(clock);
            }
        }));

    private static async Task ExecuteOnInboxAsync(QepApiFactory factory, Guid orderId, string assignment)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var sql = $$"""
            UPDATE quotations.inbox_messages SET {{assignment}}
            WHERE consumer = 'quotations.wms-events'
              AND message_id IN (SELECT id FROM platform.outbox_messages WHERE correlation_id = {0})
            """;
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(sql, [orderId.ToString("D")], Ct));
    }

    private static async Task<bool> ProcessOnceAsync(WebApplicationFactory<Program> host) =>
        await host.Services.GetRequiredService<QuotationsWmsEventsProcessor>().ProcessBatchAsync(Ct);

    [Fact]
    public async Task AFailedPackedEventWaitsForTheRetryCurveAndIsAppliedWhenItsClaimExpires()
    {
        // Host propio, fuera del pool: deriva el host con WithWebHostBuilder (WithInterference), y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await PublishPackedAsync(factory, tenantId, order.Id, Guid.CreateVersion7());
        var interference = new Interference(InterferenceMode.FailFirstSave, factory, order.Id);
        // Hora fija de la app en el host derivado (el que procesa): las cuentas del reclamo no dependen de cuánto tarde en arrancar ni de la
        // carga de la máquina. timestamptz guarda microsegundos: la hora fija va a segundos para que las igualdades cierren.
        var startedAt = DateTimeOffset.UtcNow;
        var t0 = startedAt.AddTicks(-(startedAt.Ticks % TimeSpan.TicksPerSecond));
        var clock = new FakeClock(t0);
        using var interfered = WithInterference(factory, interference, clock);

        await ProcessOnceAsync(interfered);

        // Reclamo fijo mientras procesa, espera de la curva después de la falla.
        Assert.Equal(t0 + TimeSpan.FromMinutes(2), interference.ClaimedUntilWhileProcessing);
        Assert.Equal("NotPrepared", (await GetOrderAsync(client, tenantId, order.Id)).FulfillmentStatus);
        var failed = await InboxRowAsync(factory, order.Id);
        Assert.Null(failed.ProcessedAt);
        Assert.Equal(1, failed.Attempts);
        Assert.Equal(t0 + TimeSpan.FromSeconds(5), failed.ClaimedUntil);

        // Con la hora quieta la espera de 5 s no vence: el segundo lote no lo vuelve a tomar.
        await ProcessOnceAsync(interfered);

        Assert.Equal(1, (await InboxRowAsync(factory, order.Id)).Attempts);

        // Vencida la espera, el tercer lote lo aplica.
        clock.UtcNow = t0 + TimeSpan.FromSeconds(6);
        await ProcessOnceAsync(interfered);

        Assert.Equal("Prepared", (await GetOrderAsync(client, tenantId, order.Id)).FulfillmentStatus);
        var applied = await InboxRowAsync(factory, order.Id);
        Assert.NotNull(applied.ProcessedAt);
        Assert.Equal(2, applied.Attempts);
    }

    [Fact]
    public async Task APackedEventFinishedByAnotherReplicaMidwayRollsBackItsEffect()
    {
        // Host propio, fuera del pool: deriva el host con WithWebHostBuilder (WithInterference), y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await PublishPackedAsync(factory, tenantId, order.Id, Guid.CreateVersion7());
        using var interfered = WithInterference(
            factory, new Interference(InterferenceMode.FinishElsewhereOnBegin, factory, order.Id));

        await ProcessOnceAsync(interfered);

        Assert.Equal("NotPrepared", (await GetOrderAsync(client, tenantId, order.Id)).FulfillmentStatus);
        Assert.Empty(await PreparedOriginsAsync(factory, order.Id));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            var orderId = new Modules.Quotations.Domain.OrderId(order.Id);
            Assert.DoesNotContain(
                await db.OrderHistoryEntries.AsNoTracking().Where(entry => entry.OrderId == orderId).ToListAsync(Ct),
                entry => entry.EventType == Modules.Quotations.Domain.OrderHistoryEventType.Prepared);
        }

        var finished = await InboxRowAsync(factory, order.Id);
        Assert.NotNull(finished.ProcessedAt);
        Assert.Equal(1, finished.Attempts);

        await ProcessOnceAsync(interfered);

        Assert.Equal(1, (await InboxRowAsync(factory, order.Id)).Attempts);
        Assert.Equal("NotPrepared", (await GetOrderAsync(client, tenantId, order.Id)).FulfillmentStatus);
    }

    [Fact]
    public async Task PreparingFromThePackedEventAppliesAutoArchive()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [.. AllPermissions, Modules.Tenancy.Application.TenancyPermissions.SettingsRead, Modules.Tenancy.Application.TenancyPermissions.SettingsUpdate]);
        using var _ = client;
        (await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders-settings",
            new { requirePaymentProofToMarkPaid = false, requireFullPaymentToInvoice = true, autoArchive = true },
            Ct)).EnsureSuccessStatusCode();
        var order = await CreateOrderAsync(client, factory, tenantId);
        await PostActionAsync(client, tenantId, order.Id, "mark-paid");

        await PublishPackedAsync(factory, tenantId, order.Id, Guid.CreateVersion7());
        await DrainAsync(factory);

        var archived = await GetOrderAsync(client, tenantId, order.Id);
        Assert.Equal(("Archived", "Prepared"), (archived.Status, archived.FulfillmentStatus));
        Assert.Single(await OutboxMessagesAsync(factory, "quotations.order.archived.v1"), message =>
            JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("orderId").GetGuid() == order.Id);
    }
}
