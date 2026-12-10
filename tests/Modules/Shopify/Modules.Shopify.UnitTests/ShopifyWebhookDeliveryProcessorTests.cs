using System.Text.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Audit.Domain;
using Modules.Shopify.Application;
using Modules.Shopify.Domain;
using Modules.Shopify.Infrastructure.Parsing;
using Modules.Shopify.Infrastructure.Workers;

namespace Modules.Shopify.UnitTests;

/// <summary>Spec 2026-10-15 §5.2, §5.4 y §5.5: qué hace el worker con cada entrega. Lo que no se puede reintentar con provecho (un
/// payload que el parser no lee o una cabecera que el dominio no guarda) termina procesado con <c>last_error</c>;
/// perder la carrera con la conciliación o el reintento manual relee la fila y vuelve a aplicar, sin marcar nada como fallido.</summary>
public sealed class ShopifyWebhookDeliveryProcessorTests
{
    private const string Shop = "mi-tienda.myshopify.com";
    private const long DeliveryId = 42L;

    private static readonly DateTimeOffset Now = new(2026, 10, 18, 16, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid ConnectionId = Guid.Parse("01900000-0000-7000-8000-0000000000a2");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-09 §2.6 (W3): con la eliminación de la empresa pedida, ni el espejo ni la tienda nacen, y el pedido no se importa.
    [Fact]
    public async Task AnOrderOfATenantBeingDeletedIsIgnored()
    {
        var world = new World().WithConnection(operational: true).BeingDeleted();

        var result = await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Ignored("tenant_deleted"), result);
        Assert.Empty(world.Database.Orders);
        Assert.Empty(world.Database.Stores);
        Assert.Empty(world.Importer.Calls);
        Assert.Equal(0, world.UnitOfWork.Saves);
    }

    // La auditoría de cumplimiento también es una fila de la empresa (audit.entries con su tenant_id): no se escribe.
    [Fact]
    public async Task AComplianceRequestOfATenantBeingDeletedIsNotAudited()
    {
        var world = new World().WithConnection(operational: true).BeingDeleted();
        var body = """
            {"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com","orders_requested":[299938],
             "customer":{"id":191167,"email":"john@example.com","phone":"555-625-1199"},"data_request":{"id":9999}}
            """;

        var result = await world.Processor.ProcessAsync(Delivery("customers/data_request", body), Ct);

        Assert.Equal(ShopifyDeliveryResult.Ignored("tenant_deleted"), result);
        Assert.Empty(world.Database.Audit);
        Assert.Equal(0, world.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AnUninstallOfATenantBeingDeletedIsNotReported()
    {
        var world = new World().WithConnection(operational: true).BeingDeleted();

        var result = await world.Processor.ProcessAsync(Delivery("app/uninstalled", """{"id":1,"domain":"mi-tienda.myshopify.com"}"""), Ct);

        Assert.Equal(ShopifyDeliveryResult.Ignored("tenant_deleted"), result);
        Assert.Empty(world.Health.Uninstalled);
        Assert.Empty(world.Health.Rejected);
    }

    [Fact]
    public async Task AnOrderOfAnotherTenantIsStillIngestedWhileOneIsBeingDeleted()
    {
        var world = new World().WithConnection(operational: true);
        world.Deletions.Deleted.Add(Guid.CreateVersion7());

        var result = await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Single(world.Database.Orders);
    }

    [Fact]
    public async Task UnknownShopMarksIgnoredUnknownShop()
    {
        var world = new World();

        var result = await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);

        Assert.Equal(ShopifyIgnoredReasons.UnknownShop, result.IgnoredReason);
        Assert.Null(result.LastError);
        Assert.Empty(world.Database.Orders);
        Assert.Empty(world.Importer.Calls);
    }

    [Fact]
    public async Task AppUninstalledReportsCredentialsRejectedWithAppUninstalled()
    {
        var world = new World().WithConnection(operational: true);

        var result = await world.Processor.ProcessAsync(Delivery("app/uninstalled", """{"id":1,"domain":"mi-tienda.myshopify.com"}"""), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal([(TenantId, ConnectionId)], world.Health.Uninstalled);
        Assert.Empty(world.Health.Rejected);
        Assert.Empty(world.Database.Orders);
    }

    [Fact]
    public async Task OrdersTopicPausedConnectionUpsertsMirrorWithoutImport()
    {
        var world = new World().WithConnection(operational: false);

        var result = await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        var row = Assert.Single(world.Database.Orders.Values);
        Assert.Equal(5550000000001L, row.ShopifyOrderId);
        Assert.Equal("#1001", row.OrderName);
        Assert.Equal(ShopifyImportState.Waiting, row.ImportState);
        Assert.Empty(world.Importer.Calls);
        // §6.1: la tienda nace vacía en el primer contacto, aunque la conexión esté en pausa.
        Assert.True(world.Database.Stores.ContainsKey(ConnectionId));
    }

    [Fact]
    public async Task OrdersTopicOperationalUpsertsAndImports()
    {
        var world = new World().WithConnection(operational: true);

        var result = await world.Processor.ProcessAsync(Delivery("orders/paid", RestFixture("taxes-included")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        var row = Assert.Single(world.Database.Orders.Values);
        var call = Assert.Single(world.Importer.Calls);
        Assert.Same(row, call.Row);
        Assert.Equal(ConnectionId, call.Store.ConnectionId);
        Assert.Equal(TenantId, call.Store.TenantId);
        Assert.Equal(5550000000001L, call.Snapshot.OrderId);
        // D-S23: la clave externa del pedido lleva el shopId de la conexión, que la tienda no guarda.
        var connection = Assert.Single(world.Importer.Connections);
        Assert.Equal((TenantId, ConnectionId, "954889"), (connection.TenantId, connection.ConnectionId, connection.ShopId));
        // §5.4: el payload del espejo es el snapshot normalizado, no el cuerpo crudo del webhook.
        using var payload = JsonDocument.Parse(row.Payload);
        Assert.Equal("#1001", payload.RootElement.GetProperty("name").GetString());
    }

    // Spec 2026-11-12 §6.4 (D7): un token vencido mientras el worker de Integrations va tarde no detiene la ingesta. El directorio
    // entrega la conexión operativa y sin token, y el webhook importa igual: importar no llama a la Admin API.
    [Fact]
    public async Task OrdersTopicWithAnExpiredTokenStillImports()
    {
        var world = new World().WithExpiredTokenConnection();

        var result = await world.Processor.ProcessAsync(Delivery("orders/paid", RestFixture("taxes-included")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        var row = Assert.Single(world.Database.Orders.Values);
        var call = Assert.Single(world.Importer.Calls);
        Assert.Same(row, call.Row);
        Assert.Null(Assert.Single(world.Importer.Connections).AccessToken);
    }

    [Fact]
    public async Task OrdersTopicImportedRowIsNotImportedAgain()
    {
        var world = new World().WithConnection(operational: true);
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        var row = Assert.Single(world.Database.Orders.Values);
        row.MarkImported(Guid.CreateVersion7(), Guid.CreateVersion7(), 0m, null, Now);

        var result = await world.Processor.ProcessAsync(Delivery("orders/updated", RestFixture("taxes-included", updatedAt: "2026-10-01T11:00:00-05:00")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Single(world.Importer.Calls);
        Assert.Equal(ShopifyImportState.Imported, row.ImportState);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 16, 0, 0, TimeSpan.Zero), row.ShopifyUpdatedAt);
    }

    // La auditoría de la solicitud no cambia de forma con el borrado de la IP (spec 2026-12-05 §6): ya guarda qué se pidió borrar.
    [Fact]
    public async Task CustomersRedactAuditsTheRequestWithoutPersonalData()
    {
        var world = new World().WithConnection(operational: true);
        var body = """
            {"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com",
             "customer":{"id":191167,"email":"john@example.com","phone":"555-625-1199"},
             "orders_to_redact":[299938,280263]}
            """;

        var result = await world.Processor.ProcessAsync(Delivery("customers/redact", body), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        var entry = Assert.Single(world.Database.Audit);
        Assert.Equal(ShopifyAuditActions.ComplianceCustomersRedact, entry.Action);
        Assert.Equal(TenantId, entry.TenantId);
        Assert.Equal(ConnectionId, entry.ActorId);
        Assert.Equal(AuditActorType.Integration, entry.ActorType);
        using var fields = JsonDocument.Parse(entry.Fields);
        Assert.Equal(Shop, fields.RootElement.GetProperty("shopDomain").GetString());
        Assert.Equal(191167L, fields.RootElement.GetProperty("shopifyCustomerId").GetInt64());
        Assert.Equal([299938L, 280263L], fields.RootElement.GetProperty("shopifyOrderIds").EnumerateArray().Select(id => id.GetInt64()));
        // QEP no guarda en la auditoría el dato personal que la solicitud pide borrar.
        Assert.DoesNotContain("john@example.com", entry.Fields, StringComparison.Ordinal);
        Assert.DoesNotContain("555-625-1199", entry.Fields, StringComparison.Ordinal);
        Assert.Empty(world.Database.DeletedOrdersOf);
        Assert.Empty(world.Database.DeletedDeliveriesOf);
    }

    // Spec 2026-12-05 §6 (CA-13): customers/redact borra la IP de los pedidos de QEP que nombra, con la clave "{shopId}:{id}" y el
    // tenant de la conexión, y lo hace antes de auditar: si el borrado falla, nada quedó auditado.
    [Fact]
    public async Task CustomersRedactClearsTheBrowserIpOfTheNamedOrdersBeforeAuditing()
    {
        var world = new World().WithConnection(operational: true);
        var auditsAtRedact = -1;
        world.Writer.BeforeRedact = () => auditsAtRedact = world.Database.Audit.Count + world.Database.PendingAudit.Count;
        var body = """{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com","customer":{"id":191167},"orders_to_redact":[1,2]}""";

        var result = await world.Processor.ProcessAsync(Delivery("customers/redact", body), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        var redaction = Assert.Single(world.Writer.Redactions);
        Assert.Equal(TenantId, redaction.TenantId);
        Assert.Equal(["954889:1", "954889:2"], redaction.Keys);
        Assert.Equal((0, 0), (auditsAtRedact, redaction.SavesSoFar));
        Assert.Equal(ShopifyAuditActions.ComplianceCustomersRedact, Assert.Single(world.Database.Audit).Action);
    }

    // Sin orders_to_redact (o vacío) no hay pedidos que borrar: no llama al escritor y audita igual.
    [Theory]
    [InlineData("""{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com","customer":{"id":191167}}""")]
    [InlineData("""{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com","customer":{"id":191167},"orders_to_redact":[]}""")]
    public async Task CustomersRedactWithoutOrdersAuditsWithoutCallingTheWriter(string body)
    {
        var world = new World().WithConnection(operational: true);

        var result = await world.Processor.ProcessAsync(Delivery("customers/redact", body), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Empty(world.Writer.Redactions);
        Assert.Equal(ShopifyAuditActions.ComplianceCustomersRedact, Assert.Single(world.Database.Audit).Action);
    }

    // Si el borrado falla, la excepción sale (la entrega vuelve con su lease) y no queda auditoría: el reintento audita una sola vez.
    [Fact]
    public async Task CustomersRedactThatFailsToClearDoesNotAudit()
    {
        var world = new World().WithConnection(operational: true);
        world.Writer.OnRedact = () => new InvalidOperationException("Quotations is down.");
        var body = """{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com","customer":{"id":191167},"orders_to_redact":[1]}""";

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => world.Processor.ProcessAsync(Delivery("customers/redact", body), Ct));

        Assert.Single(world.Writer.Redactions);
        Assert.Empty(world.Database.Audit);
        Assert.Empty(world.Database.PendingAudit);
        Assert.Equal(0, world.UnitOfWork.Saves);
    }

    [Fact]
    public async Task CustomersDataRequestAuditsWithTheRequestedOrders()
    {
        var world = new World().WithConnection(operational: true);
        var body = """
            {"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com","orders_requested":[299938],
             "customer":{"id":191167,"email":"john@example.com","phone":"555-625-1199"},"data_request":{"id":9999}}
            """;

        var result = await world.Processor.ProcessAsync(Delivery("customers/data_request", body), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        var entry = Assert.Single(world.Database.Audit);
        Assert.Equal("shopify.compliance.data_request", entry.Action);
        using var fields = JsonDocument.Parse(entry.Fields);
        Assert.Equal([299938L], fields.RootElement.GetProperty("shopifyOrderIds").EnumerateArray().Select(id => id.GetInt64()));
    }

    [Fact]
    public async Task ShopRedactDeletesMirrorAndDeliveriesOfThatShop()
    {
        var world = new World().WithConnection(operational: false);
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        Assert.Single(world.Database.Orders);

        var result = await world.Processor.ProcessAsync(Delivery("shop/redact", """{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com"}"""), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal([(TenantId, ConnectionId)], world.Database.DeletedOrdersOf);
        Assert.Empty(world.Database.Orders);
        // La entrega en curso no se borra: el worker la cierra como procesada.
        Assert.Equal([(Shop, DeliveryId)], world.Database.DeletedDeliveriesOf);
        // §5.5: la tienda y la conexión quedan como estén.
        Assert.True(world.Database.Stores.ContainsKey(ConnectionId));
        Assert.Empty(world.Health.Uninstalled);
    }

    // Spec 2026-11-12 §6.4 (D7): con el token vencido la tienda sigue instalada. El redact no la da por desinstalada: no borra el
    // espejo de la conexión vigente ni las entregas, que podrían ser suyas.
    [Fact]
    public async Task ShopRedactWithAnExpiredTokenDeletesNothingOfTheCurrentConnection()
    {
        var world = new World().WithExpiredTokenConnection();
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        Assert.Single(world.Database.Orders);

        var result = await world.Processor.ProcessAsync(Delivery("shop/redact", """{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com"}"""), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Empty(world.Database.DeletedOrdersOf);
        Assert.Single(world.Database.Orders);
        Assert.Empty(world.Database.DeletedDeliveriesOf);
        Assert.Empty(world.Health.Uninstalled);
    }

    [Fact]
    public async Task OrdersTopicMalformedPayloadFailsPermanently()
    {
        var world = new World().WithConnection(operational: true);

        var result = await world.Processor.ProcessAsync(Delivery("orders/create", """{"id":5550000000001,"name":"#1001"}"""), Ct);

        Assert.Null(result.IgnoredReason);
        Assert.NotNull(result.LastError);
        Assert.StartsWith(ShopifyDeliveryResult.InvalidPayloadPrefix, result.LastError, StringComparison.Ordinal);
        Assert.Contains("created_at", result.LastError, StringComparison.Ordinal);
        Assert.Empty(world.Database.Orders);
        Assert.Empty(world.Importer.Calls);
    }

    [Theory]
    [InlineData("name", "#12345678901234567890123456789012345678901234567890123456789012345")]
    [InlineData("currency", "PESOS")]
    public async Task OrdersTopicHeaderTheDomainRejectsFailsPermanently(string field, string value)
    {
        var world = new World().WithConnection(operational: true);
        var body = JsonNode.Parse(RestFixture("taxes-included"))!;
        body[field] = value;

        var result = await world.Processor.ProcessAsync(Delivery("orders/create", body.ToJsonString()), Ct);

        Assert.NotNull(result.LastError);
        Assert.StartsWith(ShopifyDeliveryResult.InvalidPayloadPrefix, result.LastError, StringComparison.Ordinal);
        Assert.Empty(world.Database.Orders);
        Assert.Empty(world.Database.PendingOrders);
        Assert.Empty(world.Importer.Calls);
    }

    [Fact]
    public async Task OrdersTopicHeaderTheDomainRejectsOnAnExistingRowFailsPermanentlyAndKeepsTheRow()
    {
        var world = new World().WithConnection(operational: false);
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        var body = JsonNode.Parse(RestFixture("taxes-included", updatedAt: "2026-10-01T11:00:00-05:00"))!;
        body["currency"] = "PESOS";

        var result = await world.Processor.ProcessAsync(Delivery("orders/updated", body.ToJsonString()), Ct);

        Assert.StartsWith(ShopifyDeliveryResult.InvalidPayloadPrefix, result.LastError, StringComparison.Ordinal);
        var row = Assert.Single(world.Database.Orders.Values);
        Assert.Equal("COP", row.Currency);
    }

    // Dos guardados sobre la misma fila: mientras el worker aplicaba el webhook, la conciliación guardó la fila (sube su versión) y
    // el guardado del worker choca con concurrency.conflict. El worker relee la fila del ganador y vuelve a aplicar su snapshot.
    [Fact]
    public async Task OrdersTopicConcurrencyConflictReloadsTheRowAndReapplies()
    {
        var world = new World().WithConnection(operational: false);
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        var original = Assert.Single(world.Database.Orders.Values);
        var savesBefore = world.UnitOfWork.Saves;
        world.UnitOfWork.BeforeSave = save =>
        {
            if (save == savesBefore + 1)
            {
                // La otra escritura: la misma fila, leída por la conciliación y guardada primero con un motivo de espera.
                var winner = ShopifyOrderMirror.Create(
                    TenantId, ConnectionId, original.ShopifyOrderId, original.Payload, original.ShopifyUpdatedAt,
                    new ShopifyOrderHeader(original.OrderName, original.ShopifyCustomerId, original.ShopifyCreatedAt, original.CancelledAt,
                        original.FinancialStatus, original.Currency, original.TotalPrice, original.TaxesIncluded));
                winner.MarkWaiting(ShopifyWaitReasons.StoreNotConfigured, null, Now);
                world.Database.Orders[(ConnectionId, original.ShopifyOrderId)] = winner;
                throw new RequestConcurrencyException("concurrency.conflict", "The Shopify order changed meanwhile.");
            }

            return Task.CompletedTask;
        };

        var result = await world.Processor.ProcessAsync(
            Delivery("orders/updated", RestFixture("taxes-included", updatedAt: "2026-10-01T11:00:00-05:00")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal(1, world.UnitOfWork.Discards);
        var row = Assert.Single(world.Database.Orders.Values);
        Assert.NotSame(original, row);
        // El snapshot del webhook quedó aplicado sobre la fila del ganador, sin pisar lo que el ganador escribió.
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 16, 0, 0, TimeSpan.Zero), row.ShopifyUpdatedAt);
        Assert.Equal(ShopifyWaitReasons.StoreNotConfigured, row.WaitReason);
    }

    [Fact]
    public async Task OrdersTopicConflictThatNeverClearsPropagatesForTheLeaseRetry()
    {
        var world = new World().WithConnection(operational: false);
        world.UnitOfWork.BeforeSave = _ => throw new RequestConcurrencyException("concurrency.conflict", "Still racing.");

        await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct));

        Assert.Equal(ShopifyOrderIngestion.MaxConcurrencyAttempts, world.UnitOfWork.Saves);
    }

    // La reacción de §6.3 ve el estado anterior (ApplySnapshot pisa FinancialStatus y CancelledAt) y corre antes del
    // guardado que persiste el snapshot: snapshot y reacción entran juntos o no entra ninguno.
    [Fact]
    public async Task OrdersTopicExistingRowReactsWithThePreviousStateBeforeSaving()
    {
        var world = new World().WithConnection(operational: true);
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        var row = Assert.Single(world.Database.Orders.Values);
        row.MarkImported(Guid.CreateVersion7(), Guid.CreateVersion7(), 0m, null, Now);
        var savesBefore = world.UnitOfWork.Saves;
        Assert.Empty(world.Reaction.Calls);

        var result = await world.Processor.ProcessAsync(
            Delivery("orders/cancelled", RestFixture("taxes-included", updatedAt: "2026-10-01T11:00:00-05:00", financialStatus: "refunded",
                cancelledAt: "2026-10-01T10:59:00-05:00")), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        var (change, current, savesSoFar) = Assert.Single(world.Reaction.Calls);
        Assert.Same(row, change.Row);
        Assert.Equal(new ShopifyMirrorState(ShopifyImportState.Imported, "paid", null), change.Previous);
        Assert.Equal(
            new ShopifyMirrorState(ShopifyImportState.Imported, "refunded", new DateTimeOffset(2026, 10, 1, 15, 59, 0, TimeSpan.Zero)),
            current);
        Assert.Equal(savesBefore, savesSoFar);
        Assert.Equal(ConnectionId, change.Store.ConnectionId);
        Assert.Equal("refunded", change.Snapshot.FinancialStatus);
    }

    [Fact]
    public async Task OrdersTopicReactionFailureSavesNothingSoTheRetrySeesTheChangeAgain()
    {
        var world = new World().WithConnection(operational: true);
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        Assert.Single(world.Database.Orders.Values).MarkImported(Guid.CreateVersion7(), Guid.CreateVersion7(), 0m, null, Now);
        var savesBefore = world.UnitOfWork.Saves;
        world.Reaction.FailuresLeft = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Processor.ProcessAsync(
            Delivery("orders/paid", RestFixture("taxes-included", updatedAt: "2026-10-01T11:00:00-05:00", financialStatus: "refunded")), Ct));

        Assert.Equal(savesBefore, world.UnitOfWork.Saves);
    }

    [Fact]
    public async Task OrdersTopicNewRowDoesNotReact()
    {
        var world = new World().WithConnection(operational: true);

        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);

        Assert.Empty(world.Reaction.Calls);
    }

    [Fact]
    public async Task OrdersTopicNewStoreRecordsTheShopDomain()
    {
        var world = new World().WithConnection(operational: false);

        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);

        Assert.Equal(Shop, world.Database.Stores[ConnectionId].ShopDomain);
    }

    // §5.5: shop/redact llega 48 horas después de desinstalar. Si la conexión se borró, la ruta de Integrations cayó
    // con ella; el módulo encuentra la tienda por su dominio y borra igual.
    [Fact]
    public async Task ShopRedactWithTheConnectionDeletedStillDeletesByDomain()
    {
        var world = new World().WithConnection(operational: false);
        await world.Processor.ProcessAsync(Delivery("orders/create", RestFixture("taxes-included")), Ct);
        world.Directory.Connections.Clear();

        var result = await world.Processor.ProcessAsync(Delivery("shop/redact", """{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com"}"""), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal([(TenantId, ConnectionId)], world.Database.DeletedOrdersOf);
        Assert.Empty(world.Database.Orders);
        Assert.Equal([(Shop, DeliveryId)], world.Database.DeletedDeliveriesOf);
    }

    [Fact]
    public async Task ShopRedactOfAShopQepNeverSawStillDeletesItsDeliveries()
    {
        var world = new World();

        var result = await world.Processor.ProcessAsync(Delivery("shop/redact", """{"shop_id":954889,"shop_domain":"mi-tienda.myshopify.com"}"""), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Empty(world.Database.DeletedOrdersOf);
        Assert.Equal([(Shop, DeliveryId)], world.Database.DeletedDeliveriesOf);
    }

    [Fact]
    public async Task UnhandledTopicIsIgnoredWithItsReason()
    {
        var world = new World().WithConnection(operational: true);

        // products/update dejó de servir de ejemplo: desde el spec 2026-11-17 el worker sí lo atiende.
        var result = await world.Processor.ProcessAsync(Delivery("inventory_levels/update", "{}"), Ct);

        Assert.Equal(ShopifyIgnoredReasons.UnsupportedTopic, result.IgnoredReason);
    }

    // Firma válida y JSON inesperado. El worker no la deja reintentando: la cierra en el primer intento con
    // last_error, y el resto de la cola sigue.
    [Fact]
    public async Task WorkerMalformedPayloadMarksProcessedWithError()
    {
        var world = new World().WithConnection(operational: true);
        var queue = new FakeDeliveryQueue();
        queue.Enqueue(new ShopifyWebhookDelivery(1L, "orders/create", Shop, """{"id":"not-a-number","name":"#1001"}"""));
        queue.Enqueue(new ShopifyWebhookDelivery(2L, "orders/create", Shop, RestFixture("taxes-included")));
        var worker = world.Worker(queue);

        await worker.DrainAsync(Ct);

        var malformed = queue.Processed[1L];
        Assert.Equal(1, malformed.Attempts);
        Assert.Null(malformed.IgnoredReason);
        Assert.StartsWith(ShopifyDeliveryResult.InvalidPayloadPrefix, malformed.LastError, StringComparison.Ordinal);
        Assert.Equal((null, null, 1), queue.Processed[2L]);
        Assert.Empty(queue.Pending);
        Assert.Single(world.Database.Orders);
    }

    // Review de bloque B (spec 2026-11-13, D-7): la pasada que se cortó en el tope de lotes llenos avisa que quedan más, y el bucle repite
    // sin esperar la red de seguridad; la que vació la cola, no.
    [Fact]
    public async Task ADrainStoppedAtTheCapReportsMoreAndOneThatEmptiedTheQueueDoesNot()
    {
        var world = new World();
        var queue = new FakeDeliveryQueue();
        var total = (ShopifyWebhookDeliveryWorker.MaxFullBatchesPerTick * ShopifyWebhookDeliveryWorker.BatchSize) + 1;
        for (var id = 1L; id <= total; id++)
        {
            queue.Enqueue(new ShopifyWebhookDelivery(id, "orders/create", Shop, RestFixture("taxes-included")));
        }

        var worker = world.Worker(queue);

        Assert.True(await worker.DrainAsync(Ct));
        Assert.False(await worker.DrainAsync(Ct));
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public async Task WorkerUnknownShopClosesTheDeliveryWithItsReason()
    {
        var world = new World();
        var queue = new FakeDeliveryQueue();
        queue.Enqueue(new ShopifyWebhookDelivery(1L, "orders/create", Shop, RestFixture("taxes-included")));

        await world.Worker(queue).DrainAsync(Ct);

        Assert.Equal((ShopifyIgnoredReasons.UnknownShop, null, 1), queue.Processed[1L]);
    }

    // Una falla que no es del payload (la base, la red del adaptador) vuelve con el lease, y sólo al octavo intento se cierra.
    [Fact]
    public async Task WorkerTransientFailureRetriesUntilTheEighthAttempt()
    {
        var world = new World().WithConnection(operational: false);
        world.UnitOfWork.BeforeSave = _ => throw new InvalidOperationException("database is down");
        var queue = new FakeDeliveryQueue();
        queue.Enqueue(new ShopifyWebhookDelivery(1L, "orders/create", Shop, RestFixture("taxes-included")));
        var worker = world.Worker(queue);

        for (var attempt = 1; attempt < ShopifyWebhookDeliveryWorker.MaxAttempts; attempt++)
        {
            await worker.DrainAsync(Ct);
            Assert.Empty(queue.Processed);
            world.Clock.UtcNow += ShopifyWebhookDeliveryWorker.LeaseFor(attempt) + TimeSpan.FromSeconds(1);
        }

        await worker.DrainAsync(Ct);

        var closed = queue.Processed[1L];
        Assert.Equal(ShopifyWebhookDeliveryWorker.MaxAttempts, closed.Attempts);
        Assert.Contains("database is down", closed.LastError, StringComparison.Ordinal);
    }

    // Spec 2026-11-17 §6: hasta que el comercio importa por primera vez, los products/* no hacen nada.
    [Fact]
    public async Task ProductWebhooksAreIgnoredBeforeTheFirstImport()
    {
        var world = new World().WithConnection(operational: true).WithStore(productsSynced: false);

        var result = await world.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct);

        Assert.Equal(ShopifyIgnoredReasons.ProductsNotSynced, result.IgnoredReason);
        Assert.Equal(0, world.Source.ShopRequests + world.Source.ProductRequests);
        Assert.Empty(world.Sync.Applied);
    }

    [Fact]
    public async Task ProductWebhooksOfANonOperationalConnectionAreIgnored()
    {
        var world = new World().WithConnection(operational: false).WithStore(productsSynced: true);

        var result = await world.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct);

        Assert.Equal(ShopifyIgnoredReasons.ConnectionNotOperational, result.IgnoredReason);
        Assert.Empty(world.Sync.Applied);
    }

    // §6, orden: un update que no es más nuevo que lo aplicado no vuelve a leer Shopify.
    [Fact]
    public async Task AnOlderUpdateDoesNotReadShopify()
    {
        var world = new World().WithConnection(operational: true).WithStore(productsSynced: true);
        world.Links.Link(TenantId, ConnectionId, 7001L, 70011L, Guid.CreateVersion7(), Guid.CreateVersion7(), shopifyUpdatedAt: Now);

        var result = await world.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now.AddMinutes(-1))), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal(0, world.Source.ShopRequests + world.Source.ProductRequests);
        Assert.Empty(world.Sync.Applied);
    }

    [Fact]
    public async Task ANewerUpdateRereadsTheProductAndAppliesItAsTheSystem()
    {
        var world = new World().WithConnection(operational: true).WithStore(productsSynced: true);
        world.Source.Products[7001L] = ProductSnapshot();

        var result = await world.Processor.ProcessAsync(Delivery("products/create", ProductPayload(Now)), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal(7001L, Assert.Single(world.Sync.Applied).Id);
        var context = Assert.Single(world.Sync.Contexts);
        Assert.Equal((Guid.Empty, ShopifySyncTrigger.Webhook), (context.ActorId, context.Trigger));
        Assert.Empty(world.Metrics.Reasons);
    }

    // P8: un producto que Catalog rechaza no tiene importación a la que anotarse: se loguea con su id y su código (nunca el cuerpo)
    // y suma en el contador.
    [Fact]
    public async Task ARejectedProductIsLoggedAndCountedWithoutPayload()
    {
        var world = new World().WithConnection(operational: true).WithStore(productsSynced: true);
        world.Source.Products[7001L] = ProductSnapshot();
        world.Sync.Outcomes[7001L] = new ShopifyProductOutcome(
            ShopifyProductOutcomeKind.Skipped, new ShopifyProductTally(1, 0, 0, 0, 1), ["catalog.product.name_too_long"]);

        var result = await world.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal(["catalog.product.name_too_long"], world.Metrics.Reasons);
        var entry = Assert.Single(world.ProductLog.Entries).Message;
        Assert.Contains("7001", entry, StringComparison.Ordinal);
        Assert.Contains("catalog.product.name_too_long", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETO", entry, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnsupportedCurrencyIsProcessedAndCounted()
    {
        var world = new World().WithConnection(operational: true).WithStore(productsSynced: true);
        world.Source.Shop = new ShopifyShopInfo("ARS", true, 1);

        var result = await world.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal([ShopifyProductCodes.CurrencyUnsupported], world.Metrics.Reasons);
        Assert.Empty(world.Sync.Applied);
    }

    // D9: un THROTTLED o una caída de Shopify no cierra la entrega: lanza y vuelve con el lease.
    [Fact]
    public async Task AThrottledReadIsRetried()
    {
        var world = new World().WithConnection(operational: true).WithStore(productsSynced: true);
        world.Source.Failure = new ShopifyProductsSourceException(ShopifyProductsSourceFailure.Throttled, TimeSpan.FromSeconds(2));

        await Assert.ThrowsAsync<ShopifyProductsSourceException>(
            () => world.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct));
    }

    [Fact]
    public async Task AnOperationalConnectionWithoutTokenIsRetried()
    {
        var world = new World().WithExpiredTokenConnection().WithStore(productsSynced: true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => world.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct));
    }

    [Fact]
    public async Task RejectedAndAccessDeniedAreIgnoredWithTheirCodes()
    {
        var rejected = new World().WithConnection(operational: true).WithStore(productsSynced: true);
        rejected.Source.Failure = new ShopifyProductsSourceException(ShopifyProductsSourceFailure.Rejected, null);
        var denied = new World().WithConnection(operational: true).WithStore(productsSynced: true);
        denied.Source.Failure = new ShopifyProductsSourceException(ShopifyProductsSourceFailure.AccessDenied, null);
        denied.Source.ShopFailure = denied.Source.Failure;
        rejected.Source.ShopFailure = rejected.Source.Failure;

        var first = await rejected.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct);
        var second = await denied.Processor.ProcessAsync(Delivery("products/update", ProductPayload(Now)), Ct);

        Assert.Equal(ShopifyIgnoredReasons.TokenExpired, first.IgnoredReason);
        Assert.Equal(ShopifyIgnoredReasons.ScopeMissing, second.IgnoredReason);
    }

    [Fact]
    public async Task DeleteGoesToTheSyncWithoutReadingShopify()
    {
        var world = new World().WithConnection(operational: true).WithStore(productsSynced: true);

        var result = await world.Processor.ProcessAsync(Delivery("products/delete", """{"id":7001}"""), Ct);

        Assert.Equal(ShopifyDeliveryResult.Processed, result);
        Assert.Equal([7001L], world.Sync.Deleted);
        Assert.Equal(0, world.Source.ShopRequests + world.Source.ProductRequests);
    }

    private static string ProductPayload(DateTimeOffset updatedAt) =>
        new JsonObject { ["id"] = 7001L, ["title"] = "SECRETO del comercio", ["updated_at"] = updatedAt.ToString("O") }.ToJsonString();

    private static ShopifyProductSnapshot ProductSnapshot() =>
        new(7001L, "Termo", ShopifyProductStatus.Active, Now, [], [new ShopifyVariantSnapshot(70011L, "TERMO-1", null, 40_000m, true, [])], null);

    private static ShopifyWebhookDelivery Delivery(string topic, string payload) => new(DeliveryId, topic, Shop, payload);

    private static string RestFixture(string name, string? updatedAt = null, string? financialStatus = null, string? cancelledAt = null)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "rest", name + ".json"));
        if (updatedAt is null && financialStatus is null && cancelledAt is null)
        {
            return text;
        }

        var node = JsonNode.Parse(text)!;
        if (updatedAt is not null)
        {
            node["updated_at"] = updatedAt;
        }

        if (financialStatus is not null)
        {
            node["financial_status"] = financialStatus;
        }

        if (cancelledAt is not null)
        {
            node["cancelled_at"] = cancelledAt;
            node["cancel_reason"] = "customer";
        }

        return node.ToJsonString();
    }

    private sealed class World
    {
        public World()
        {
            UnitOfWork = new FakeUnitOfWork(Database);
            Reaction = new FakeOrderChangeReaction(UnitOfWork);
            Ingestion = new ShopifyOrderIngestion(
                new FakeStoreRepository(Database), new FakeOrderMirrorRepository(Database), Importer, Reaction, new NoShopifyOrderEditDetector(), UnitOfWork, Clock);
            Writer = new FakeOrderWriter(UnitOfWork);
        }

        public FakeShopifyDatabase Database { get; } = new();

        /// <summary>El escritor de pedidos de QEP que ve <c>customers/redact</c> (spec 2026-12-05 §6).</summary>
        public FakeOrderWriter Writer { get; }

        public FakeConnectionDirectory Directory { get; } = new();

        public FakeConnectionHealth Health { get; } = new();

        public FakeOrderImporter Importer { get; } = new();

        public FakeClock Clock { get; } = new(Now);

        public FakeUnitOfWork UnitOfWork { get; }

        public ShopifyOrderIngestion Ingestion { get; }

        public FakeOrderChangeReaction Reaction { get; }

        public FakeProductLinks Links { get; } = new();

        public FakeProductsSource Source { get; } = new();

        public FakeProductSyncScope Sync { get; } = new();

        public FakeProductSyncMetrics Metrics { get; } = new();

        public RecordingLogger<ShopifyProductWebhooks> ProductLog { get; } = new();

        public FakeTenantDeletionState Deletions { get; } = new();

        public ShopifyWebhookDeliveryProcessor Processor => new(
            Directory,
            Health,
            Deletions,
            new ShopifyOrderPayloadParser(),
            Ingestion,
            new FakeStoreRepository(Database),
            new FakeOrderMirrorRepository(Database),
            Writer,
            new FakeWebhookDeliveries(Database),
            new FakeAuditRecorder(Database),
            UnitOfWork,
            Clock,
            new ShopifyProductWebhooks(
                new FakeStoreRepository(Database),
                new ShopifyProductPayloadParser(),
                Links,
                new ShopifyProductPricingResolver(
                    new FakeStoreRepository(Database), new FakeBillingAccounts(), Source, new FakeCatalogWriter(new FakeProductLookup()), new FakePriceRounding()),
                Source,
                Sync,
                Metrics,
                ProductLog));

        /// <summary>La tienda configurada con la empresa de <see cref="ImporterWorld.CompanyId"/>; <paramref name="productsSynced"/>
        /// es si ya terminó una importación de productos.</summary>
        public World WithStore(bool productsSynced)
        {
            var store = ShopifyStore.Create(ConnectionId, TenantId, Now.AddDays(-1));
            store.Configure(
                ImporterWorld.AdvisorId,
                new ShopifyBillingAccount(ImporterWorld.CompanyId, "Bancolombia", "123-456", "COP"),
                null,
                ShopifyStore.DefaultDocumentAttributeKey,
                ShopifyStore.DefaultDocumentTypeAttributeKey,
                ShopifyStore.DefaultIdentificationTypeCode,
                null,
                ShopifyEditSync.Manual,
                ShopifyPaymentStatuses.All,
                ImporterWorld.AdvisorId,
                Now.AddDays(-1));
            if (productsSynced)
            {
                store.MarkProductsSynced(Now.AddHours(-1));
            }

            Database.Stores[ConnectionId] = store;
            return this;
        }

        public World WithConnection(bool operational)
        {
            Directory.Connections[Shop] = new ShopifyConnectionRef(
                TenantId, ConnectionId, "954889", Shop, operational, operational ? "shpat_sentinel" : null);
            return this;
        }

        /// <summary>La empresa de la conexión con la eliminación pedida (spec 2026-12-09 §2.5).</summary>
        public World BeingDeleted()
        {
            Deletions.Deleted.Add(TenantId);
            return this;
        }

        /// <summary>Lo que entrega el directorio con el token vencido (spec 2026-11-12, D7): operativa y sin token.</summary>
        public World WithExpiredTokenConnection()
        {
            Directory.Connections[Shop] = new ShopifyConnectionRef(TenantId, ConnectionId, "954889", Shop, IsOperational: true, AccessToken: null);
            return this;
        }

        /// <summary>El worker real sobre un contenedor con estos dobles: cada entrega en su scope, como en el host.</summary>
        public ShopifyWebhookDeliveryWorker Worker(FakeDeliveryQueue queue)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IClock>(Clock);
            services.AddSingleton<IShopifyWebhookDeliveryQueue>(queue);
            services.AddScoped(_ => Processor);
            var provider = services.BuildServiceProvider();
            return new ShopifyWebhookDeliveryWorker(
                new SilentDoorbell(),
                provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new ShopifyWebhookOptions()),
                NullLogger<ShopifyWebhookDeliveryWorker>.Instance);
        }
    }
}

/// <summary>El puerto de la guarda de eliminación de Tenancy (spec 2026-12-09 §2.5): las empresas con la eliminación pedida.</summary>
internal sealed class FakeTenantDeletionState : Modules.Tenancy.Application.ITenantDeletionState
{
    public HashSet<Guid> Deleted { get; } = [];

    public Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Deleted.Contains(tenantId));
}

internal sealed class FakeProductSyncMetrics : IShopifyProductSyncMetrics
{
    public List<string> Reasons { get; } = [];

    public void RecordFailure(string reason) => Reasons.Add(reason);
}

/// <summary>Sólo DrainAsync corre en estas pruebas: el timbre no se usa.</summary>
internal sealed class SilentDoorbell : IQueueDoorbell
{
    public void Ring(string queue)
    {
    }

    public IDoorbellListener Listen(string queue) => throw new NotSupportedException();
}
