using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure;
using Modules.Purchases.Infrastructure.Messaging;
using Modules.Purchases.Infrastructure.Persistence;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Compras consume <c>wms.inbound.closed.v1</c> (spec T3a §5.5, §10b.9, §12 Q3): una orden <c>Confirmed</c> pasa a <c>Received</c> con
/// quien cerró como autor y <c>origin = WmsReceipt</c>; una ya recibida o cancelada se deja como está (el consumidor nunca deshace
/// lo que hizo el WMS). Host propio: la prueba de la falla cambia el publicador de auditoría. El worker no corre (lo saca el
/// arnés): cada prueba vacía el lote a mano.
/// </summary>
public sealed class WmsInboundClosedConsumerTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PostgreSqlContainer? _database;
    private QepApiFactory? _factory;

    private QepApiFactory Factory => _factory ?? throw new InvalidOperationException("The host has not been initialized.");

    public async ValueTask InitializeAsync()
    {
        _database = await StartDatabaseAsync();
        _factory = new QepApiFactory(
            _database.GetConnectionString(),
            services =>
            {
                services.RemoveAll<IPurchasesAuditPublisher>();
                services.AddSingleton<ThrowOnceSwitch>();
                services.AddScoped<IPurchasesAuditPublisher>(provider => new ThrowOnceAuditPublisher(
                    provider.GetRequiredService<ThrowOnceSwitch>(),
                    ActivatorUtilities.CreateInstance<PurchasesAuditPublisher>(provider)));
            });
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    private static async Task<PurchaseOrderDetailDto> ConfirmedOrderAsync(PurchasesScenario scenario)
    {
        var draft = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m), (scenario.VariantB, 3m, 50m)));
        var sent = await TransitionAsync(scenario.Manager, scenario.TenantId, draft, "send");
        return await ConfirmAsIsAsync(scenario.Manager, scenario.TenantId, sent);
    }

    // El payload lo arma el record real del WMS, como lo escribe PublishInboundClosed.
    private async Task PublishClosedAsync(Guid tenantId, Guid orderId, Guid closedBy, Guid? messageId = null)
    {
        var json = JsonSerializer.Serialize(new InboundClosedEvent(
            tenantId, Guid.CreateVersion7(), orderId, Guid.CreateVersion7(), DateTimeOffset.UtcNow, closedBy, false, []));
        await ExecuteAsync(
            Factory,
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({messageId ?? Guid.CreateVersion7()}, 'wms.inbound.closed.v1', CAST({json} AS jsonb), {orderId.ToString("D")}, now(), 0)
            """);
    }

    private async Task DrainAsync()
    {
        var processor = Factory.Services.GetRequiredService<WmsInboundEventsProcessor>();
        while (await processor.ProcessBatchAsync(Ct))
        {
        }
    }

    // Sólo el instrumento de este host: el Meter es el de su PurchasesMetrics (una instancia por host de prueba), no cualquiera que se
    // llame igual en el proceso. El contador no lleva etiqueta de tenant a propósito (cardinalidad), así que el host es el aislamiento.
    private MeterListener ListenToFailures(Action<long> add)
    {
        var meter = Factory.Services.GetRequiredService<PurchasesMetrics>().Meter;
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == "qep.purchases.inbound_closed.failures")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => add(value));
        listener.Start();
        return listener;
    }

    private Task<int> ReceivedEventsAsync(Guid orderId) =>
        ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'purchases.order.received.v1' AND correlation_id = {orderId.ToString("D")}
            """);

    [Fact]
    public async Task AClosedDocumentReceivesAConfirmedOrderWithTheCloser()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var confirmed = await ConfirmedOrderAsync(scenario);

        await PublishClosedAsync(scenario.TenantId, confirmed.Id, scenario.Tenant.MemberId);
        await DrainAsync();

        var order = await GetOrderAsync(scenario.Manager, scenario.TenantId, confirmed.Id);
        Assert.Equal("Received", order.Status);
        Assert.Equal(("Received", MemberName), (order.History[^1].Status, order.History[^1].ActorName));
        var origin = await ScalarAsync<string>(
            Factory,
            $"""
            SELECT payload ->> 'origin' AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'purchases.order.received.v1' AND correlation_id = {confirmed.Id.ToString("D")}
            """);
        Assert.Equal(PurchaseOrderEventOrigins.WmsReceipt, origin);
    }

    [Fact]
    public async Task ALinkedOrderShowsTheCloserNotTheWholesaler()
    {
        using var world = await Linked.LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();

        await PublishClosedAsync(world.BuyerTenant.TenantId, sent.Id, world.BuyerTenant.MemberId);
        await DrainAsync();

        var order = await GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);
        Assert.Equal("Received", order.History[^1].Status);
        Assert.NotEqual("El mayorista", order.History[^1].ActorName);
        Assert.Equal(MemberName, order.History[^1].ActorName);
    }

    // Tarjeta 613, CA-5: contar en la bodega ya pasó, así que el cierre recibe la orden aunque una línea siga sin vincular. Esa línea
    // viaja con variante nula y el inventario no le suma stock.
    [Fact]
    public async Task AClosedDocumentReceivesAnUnlinkedOrderWithoutVariant()
    {
        using var world = await Linked.LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        var confirmed = await GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);
        Assert.Equal(1, confirmed.UnlinkedLineCount);

        await PublishClosedAsync(world.BuyerTenant.TenantId, sent.Id, world.BuyerTenant.MemberId);
        await DrainAsync();

        var order = await GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);
        Assert.Equal("Received", order.Status);
        var payload = await ScalarAsync<string>(
            Factory,
            $"""
            SELECT payload::text AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'purchases.order.received.v1' AND correlation_id = {sent.Id.ToString("D")}
            """);
        var line = Assert.Single(JsonSerializer.Deserialize<PurchaseOrderReceivedEvent>(payload)!.lines);
        Assert.Null(line.variantId);
    }

    [Fact]
    public async Task AnAlreadyReceivedOrderIsLeftAlone()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var received = await TransitionAsync(scenario.Manager, scenario.TenantId, await ConfirmedOrderAsync(scenario), "receive");

        await PublishClosedAsync(scenario.TenantId, received.Id, scenario.Tenant.MemberId);
        await DrainAsync();

        var order = await GetOrderAsync(scenario.Manager, scenario.TenantId, received.Id);
        Assert.Equal(("Received", received.Version), (order.Status, order.Version));
        Assert.Equal(1, await ReceivedEventsAsync(received.Id));
    }

    // Spec §12 Q3: el cierre de un documento de una orden cancelada también publica el evento; Compras no resucita la orden.
    [Fact]
    public async Task ACancelledOrderIsLeftAlone()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var cancelled = await TransitionAsync(scenario.Manager, scenario.TenantId, await ConfirmedOrderAsync(scenario), "cancel");

        await PublishClosedAsync(scenario.TenantId, cancelled.Id, scenario.Tenant.MemberId);
        await DrainAsync();

        var order = await GetOrderAsync(scenario.Manager, scenario.TenantId, cancelled.Id);
        Assert.Equal(("Cancelled", cancelled.Version), (order.Status, order.Version));
        Assert.Equal(0, await ReceivedEventsAsync(cancelled.Id));
    }

    [Fact]
    public async Task TheSameMessageTwiceReceivesOnce()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var confirmed = await ConfirmedOrderAsync(scenario);
        var messageId = Guid.CreateVersion7();

        await PublishClosedAsync(scenario.TenantId, confirmed.Id, scenario.Tenant.MemberId, messageId);
        await DrainAsync();
        await DrainAsync();
        // Un segundo mensaje del mismo cierre (otro id de outbox): la orden ya está recibida y no cambia.
        await PublishClosedAsync(scenario.TenantId, confirmed.Id, scenario.Tenant.MemberId);
        await DrainAsync();

        var order = await GetOrderAsync(scenario.Manager, scenario.TenantId, confirmed.Id);
        Assert.Equal(1, order.History.Count(entry => entry.Status == "Received"));
        Assert.Equal(1, await ReceivedEventsAsync(confirmed.Id));
    }

    [Fact]
    public async Task AFailingAttemptCountsInTheFailureMetric()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var confirmed = await ConfirmedOrderAsync(scenario);
        await PublishClosedAsync(scenario.TenantId, confirmed.Id, scenario.Tenant.MemberId);
        var failures = 0L;
        using var listener = ListenToFailures(value => Interlocked.Add(ref failures, value));

        Factory.Services.GetRequiredService<ThrowOnceSwitch>().Armed = true;
        await DrainAsync();
        var afterFailure = await GetOrderAsync(scenario.Manager, scenario.TenantId, confirmed.Id);

        Assert.Equal(1, Interlocked.Read(ref failures));
        Assert.Equal("Confirmed", afterFailure.Status);

        // El reclamo vence con la curva (5 s): se adelanta para que el reintento sea inmediato.
        await ExecuteAsync(
            Factory,
            $"UPDATE purchases.inbox_messages SET claimed_until = now() - interval '1 second' WHERE consumer = 'purchases.wms-inbound-events'");
        await DrainAsync();

        var applied = await GetOrderAsync(scenario.Manager, scenario.TenantId, confirmed.Id);
        Assert.Equal("Received", applied.Status);
        Assert.Equal(1, Interlocked.Read(ref failures));
    }

    // Revisión final: un payload que no se puede leer se marca procesado (reintentarlo no lo arregla) pero cuenta en la métrica de fallas,
    // para que alguien lo vea.
    [Fact]
    public async Task AMalformedPayloadIsMarkedProcessedAndCountsInTheFailureMetric()
    {
        var messageId = Guid.CreateVersion7();
        var bad = "{\"tenantId\":\"x\"}";
        await ExecuteAsync(
            Factory,
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({messageId}, 'wms.inbound.closed.v1', CAST({bad} AS jsonb), {Guid.CreateVersion7().ToString("D")}, now(), 0)
            """);
        var failures = 0L;
        using var listener = ListenToFailures(value => Interlocked.Add(ref failures, value));

        await DrainAsync();

        Assert.Equal(1, Interlocked.Read(ref failures));
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                Factory,
                $"""
                SELECT count(*)::int AS "Value" FROM purchases.inbox_messages
                WHERE consumer = 'purchases.wms-inbound-events' AND message_id = {messageId} AND processed_at IS NOT NULL
                """));
    }

    // Revisión final, I2: el reclamo de un intento venció a mitad de camino y otra réplica terminó el mensaje. El primero no puede marcarlo
    // otra vez: lanza, su transacción se deshace, y el efecto (la orden recibida y su evento) queda una sola vez.
    [Fact]
    public async Task TwoScopesProcessingTheSameMessageReceiveOnceAndTheLoserFailsOnce()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var confirmed = await ConfirmedOrderAsync(scenario);
        await PublishClosedAsync(scenario.TenantId, confirmed.Id, scenario.Tenant.MemberId);
        var failures = 0L;
        using var listener = ListenToFailures(value => Interlocked.Add(ref failures, value));
        var processor = Factory.Services.GetRequiredService<WmsInboundEventsProcessor>();

        await processor.Claims.ProcessBatchAsync(
            async (first, ct) =>
            {
                // Mientras el primero sigue vivo, su reclamo vence y otra réplica procesa el mensaje completo.
                await ExecuteAsync(
                    Factory,
                    $"UPDATE purchases.inbox_messages SET claimed_until = now() - interval '1 second' WHERE consumer = 'purchases.wms-inbound-events'");
                await processor.ProcessBatchAsync(ct);
                await processor.ProcessAsync(first, ct);
            },
            processor.LogFailure,
            Ct);

        var order = await GetOrderAsync(scenario.Manager, scenario.TenantId, confirmed.Id);
        Assert.Equal(1, order.History.Count(entry => entry.Status == "Received"));
        Assert.Equal(1, await ReceivedEventsAsync(confirmed.Id));
        Assert.Equal(1, Interlocked.Read(ref failures));
    }

    [Fact]
    public async Task WhileAMessageIsProcessedItsClaimLastsTwoMinutes()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var confirmed = await ConfirmedOrderAsync(scenario);
        var messageId = Guid.CreateVersion7();
        await PublishClosedAsync(scenario.TenantId, confirmed.Id, scenario.Tenant.MemberId, messageId);
        var processor = Factory.Services.GetRequiredService<WmsInboundEventsProcessor>();
        InboxRow? claimed = null;
        var before = DateTimeOffset.UtcNow;

        await processor.Claims.ProcessBatchAsync(
            async (_, _) => claimed = await InboxRowAsync(Factory, "purchases.wms-inbound-events", messageId),
            processor.LogFailure,
            Ct);

        Assert.NotNull(claimed);
        Assert.Equal(1, claimed.Attempts);
        Assert.Null(claimed.ProcessedAt);
        Assert.InRange(claimed.ClaimedUntil!.Value, before.AddSeconds(119), DateTimeOffset.UtcNow.AddSeconds(121));
    }

    [Fact]
    public async Task AFailedAttemptReturnsAfterFiveSecondsNotAfterTheClaim()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var confirmed = await ConfirmedOrderAsync(scenario);
        var messageId = Guid.CreateVersion7();
        await PublishClosedAsync(scenario.TenantId, confirmed.Id, scenario.Tenant.MemberId, messageId);
        Factory.Services.GetRequiredService<ThrowOnceSwitch>().Armed = true;
        var before = DateTimeOffset.UtcNow;

        await DrainAsync();

        var row = await InboxRowAsync(Factory, "purchases.wms-inbound-events", messageId);
        Assert.Equal(1, row.Attempts);
        Assert.Null(row.ProcessedAt);
        Assert.InRange(row.ClaimedUntil!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
        Assert.Equal("Confirmed", (await GetOrderAsync(scenario.Manager, scenario.TenantId, confirmed.Id)).Status);
    }

    internal sealed class InboxRow
    {
        public int Attempts { get; init; }

        public DateTimeOffset? ProcessedAt { get; init; }

        public DateTimeOffset? ClaimedUntil { get; init; }
    }

    /// <summary>La fila del inbox de un consumidor de Compras; lo que distingue al reclamo fijo sólo se ve ahí.</summary>
    internal static async Task<InboxRow> InboxRowAsync(QepApiFactory factory, string consumer, Guid messageId) =>
        Assert.Single(await RowsAsync<InboxRow>(
            factory,
            $"""
            SELECT attempts AS "Attempts", processed_at AS "ProcessedAt", claimed_until AS "ClaimedUntil"
            FROM purchases.inbox_messages
            WHERE consumer = {consumer} AND message_id = {messageId}
            """));

    /// <summary>Interruptor de la prueba: con <see cref="Armed"/>, la próxima auditoría lanza una vez.</summary>
    internal sealed class ThrowOnceSwitch
    {
        public volatile bool Armed;
    }

    private sealed class ThrowOnceAuditPublisher(ThrowOnceSwitch toggle, IPurchasesAuditPublisher inner) : IPurchasesAuditPublisher
    {
        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceType, string resourceId, string outcome,
            IReadOnlyCollection<string> changedFields, DateTimeOffset occurredAt)
        {
            if (toggle.Armed)
            {
                toggle.Armed = false;
                throw new InvalidOperationException("Simulated failure while auditing the received order.");
            }

            inner.Publish(tenantId, actorId, action, resourceType, resourceId, outcome, changedFields, occurredAt);
        }
    }
}
