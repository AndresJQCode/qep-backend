using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Shopify.Application;
using Modules.Shopify.Infrastructure.Messaging;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Shopify.IntegrationTests.ShopifyApiHarness;
using Flow = Modules.Shopify.IntegrationTests.ShopifyEditSyncFlowTests.Flow;

namespace Modules.Shopify.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.6, criterio 2 (W3, Q1 y Q2): con la eliminación de la empresa pedida, un webhook de su tienda no crea filas,
/// su conexión deja de ser operativa para los trabajos en cola, y los eventos de ciudades y de pedidos no le siembran trabajos ni
/// envíos. La eliminación entra por el agregado <c>TenantDeletion</c>, y el host no corre el worker de la eliminación: la tomaría por
/// detrás y purgaría lo que la prueba compara.
/// </summary>
public sealed class ShopifyTenantDeletionIntakeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnOrderWebhookOfATenantBeingDeletedCreatesNoMirrorRow()
    {
        await using var flow = await StartAsync();
        await RequestDeletionAsync(flow.Factory, flow.World.TenantId);
        var before = await FingerprintAsync(flow);

        await flow.DeliverAsync("orders/create", "wh-1", (JsonObject)JsonNode.Parse(OrderFixture("taxes-included"))!);

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(flow)));
        Assert.Equal(0L, await ScalarAsync<long>(
            flow.ConnectionString, "SELECT count(*) FROM shopify.orders WHERE tenant_id = @t", ("t", flow.World.TenantId)));
        Assert.Equal("tenant_deleted", await ScalarAsync<string>(
            flow.ConnectionString, "SELECT ignored_reason FROM shopify.webhook_deliveries WHERE processed_at IS NOT NULL"));
    }

    [Fact]
    public async Task AnOperationalConnectionOfATenantBeingDeletedIsNotOperational()
    {
        await using var flow = await StartAsync();
        Assert.Contains(await ListOperationalAsync(flow), connection => connection.ConnectionId == flow.World.ConnectionId);

        await RequestDeletionAsync(flow.Factory, flow.World.TenantId);

        Assert.DoesNotContain(await ListOperationalAsync(flow), connection => connection.ConnectionId == flow.World.ConnectionId);
    }

    /// <summary>Un sinónimo abarca ocurrencias de muchas empresas: sólo la que se elimina se queda sin trabajo. El evento se escribe a
    /// mano con el literal del contrato, como <c>ShopifyCityCorrectionFlowTests</c>.</summary>
    [Fact]
    public async Task ACitySynonymCreatesNoCorrectionJobForATenantBeingDeleted()
    {
        await using var flow = await StartAsync();
        var deleted = flow.World.TenantId;
        var witness = Guid.CreateVersion7();
        await RequestDeletionAsync(flow.Factory, deleted);
        var witnessOrder = Guid.CreateVersion7();
        await InsertOutboxAsync(
            flow.ConnectionString,
            ShopifyCitySynonymEventNames.Resolved,
            $$"""
            {"synonymId":"{{Guid.CreateVersion7()}}","departmentId":"{{Guid.CreateVersion7()}}","cityId":"{{Guid.CreateVersion7()}}","normalizedText":"CALLI","operatorSubjectId":"{{Guid.CreateVersion7()}}","operatorTenantId":"{{Guid.CreateVersion7()}}",
             "occurredAt":"2026-12-09T15:00:00+00:00",
             "occurrences":[{{Occurrence(deleted, Guid.CreateVersion7())}},{{Occurrence(witness, witnessOrder)}}]}
            """);

        await flow.Factory.Services.GetRequiredService<CitySynonymEventsProcessor>().ProcessBatchAsync(Ct);

        Assert.Equal(
            $"{witness}|{witnessOrder}",
            await ScalarAsync<string>(flow.ConnectionString, "SELECT string_agg(tenant_id || '|' || target_id, ',') FROM shopify.city_correction_jobs"));
    }

    /// <summary>Un cambio de dirección que publicó Quotations antes de la solicitud y seguía en el outbox: el mensaje se consume y no
    /// encola el envío a Shopify.</summary>
    [Fact]
    public async Task AShippingPartyChangeOfATenantBeingDeletedQueuesNoPush()
    {
        await using var flow = await StartAsync();
        await flow.DeliverAsync("orders/create", "wh-1", (JsonObject)JsonNode.Parse(OrderFixture("taxes-included"))!);
        var orderId = Guid.Parse(await ShopifyOrderDelivery.OrderIdAsync(flow));
        await RequestDeletionAsync(flow.Factory, flow.World.TenantId);
        var messageId = await InsertOutboxAsync(
            flow.ConnectionString,
            ShopifyQuotationOrderEventNames.ShippingPartyChanged,
            $$"""{"tenantId":"{{flow.World.TenantId}}","orderId":"{{orderId}}","source":"Shopify","occurredAt":"2026-12-09T15:00:00+00:00"}""");
        var before = await FingerprintAsync(flow);

        await flow.Factory.Services.GetRequiredService<QuotationOrderEventsProcessor>().ProcessBatchAsync(Ct);

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(flow)));
        Assert.Equal(0L, await ScalarAsync<long>(flow.ConnectionString, "SELECT count(*) FROM shopify.order_pushes"));
        Assert.Equal(1L, await ScalarAsync<long>(
            flow.ConnectionString,
            "SELECT count(*) FROM shopify.inbox_messages WHERE consumer = 'shopify.quotation-order-events' AND message_id = @id AND processed_at IS NOT NULL",
            ("id", messageId)));
    }

    /// <summary>La tienda enlazada y configurada de <see cref="Flow"/>, en un host sin el worker de la eliminación.</summary>
    private static Task<Flow> StartAsync() =>
        Flow.StartAsync(services =>
        {
            var workers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType?.Name == "TenantDeletionWorker")
                .ToList();
            Assert.Single(workers);
            foreach (var descriptor in workers)
            {
                services.Remove(descriptor);
            }
        });

    private static async Task<IReadOnlyList<ShopifyConnectionRef>> ListOperationalAsync(Flow flow)
    {
        using var scope = flow.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IShopifyConnectionDirectory>().ListOperationalAsync(Ct);
    }

    /// <summary>La eliminación pedida por el agregado y la unidad de trabajo de Tenancy del host.</summary>
    private static async Task RequestDeletionAsync(QepApiFactory factory, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(TenantDeletion.Request(
            new TenantId(tenantId), "empresa-eliminada", "Empresa eliminada", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Las filas de la empresa en todas las columnas de todos los purgadores del host.</summary>
    private static async Task<Dictionary<string, string>> FingerprintAsync(Flow flow)
    {
        using var scope = flow.Factory.Services.CreateScope();
        return await TenantDataPurgerRows.FingerprintAsync(
            flow.ConnectionString, scope.ServiceProvider.GetServices<ITenantDataPurger>(), flow.World.TenantId);
    }

    private static string Occurrence(Guid tenantId, Guid orderId) =>
        $$"""
        {"occurrenceId":"{{Guid.CreateVersion7()}}","tenantId":"{{tenantId}}","source":"shopify","sourceRef":"{{Guid.CreateVersion7()}}","orderId":"{{orderId}}","customerId":null,
         "partyCityOnly":true,"customerCityOnly":false}
        """;

    private static async Task<Guid> InsertOutboxAsync(string connectionString, string eventName, string payload)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, processed_at, attempts, last_error)
            VALUES (@id, @name, CAST(@payload AS jsonb), @correlation, now(), NULL, 0, NULL)
            """,
            ("id", id),
            ("name", eventName),
            ("payload", payload),
            ("correlation", id.ToString()));
        return id;
    }
}
