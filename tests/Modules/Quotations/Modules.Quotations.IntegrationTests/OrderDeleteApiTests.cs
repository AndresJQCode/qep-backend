using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Ai.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Wms.Application;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>DELETE /orders/{orderId}</c> (tarjeta 606, spec 2026-12-22): el contrato HTTP —204, 428, 412, 409, 403, 404—, el borrado
/// lógico, la auditoría y el evento en la misma transacción y que anular y archivar sigan igual. Contra Postgres real, con datos
/// de seed del harness.
/// </summary>
public sealed class OrderDeleteApiTests(SharedQuotationsHost sharedHost) : OrderApiTests, IClassFixture<SharedQuotationsHost>
{
    private const string DeletedEvent = "quotations.order.deleted.v1";
    private const string DeletedAudit = "quotation.order.deleted";
    private const string NotDeletable = "quotations.order.not_deletable";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    private static Task<HttpResponseMessage> DeleteAsync(
        HttpClient client, Guid tenantId, Guid orderId, long? version, string? evidence = null) =>
        SendAsync(
            client, HttpMethod.Delete, OrderByIdUrl(tenantId, orderId), evidence: evidence,
            ifMatch: version?.ToString(CultureInfo.InvariantCulture));

    private static async Task<OrderResponse> GetAsync(HttpClient client, Guid tenantId, Guid orderId)
    {
        using var response = await SendAsync(client, HttpMethod.Get, OrderByIdUrl(tenantId, orderId));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<OrderDetailResponse>(text, JsonSerializerOptions.Web)!.Order;
    }

    private static async Task<IReadOnlyList<Guid>> ListIdsAsync(HttpClient client, Guid tenantId, string query = "")
    {
        var page = await client.GetFromJsonAsync<OrdersPageResponse>($"{OrdersUrl(tenantId)}{query}", Ct);
        return [.. page!.Items.Select(item => item.Id)];
    }

    // El pedido manual no tiene cotización ni comprobantes: lo eliminable más simple.
    private static async Task<OrderResponse> CreateManualAsync(HttpClient client, Guid tenantId, Guid? customerId = null)
    {
        var clientId = customerId ?? await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        using var response = await client.PostAsJsonAsync(
            OrdersUrl(tenantId),
            new CreateOrderRequest(
                clientId, "Transferencia", null, false, null, null,
                new QuotationBillingAccountRequest(
                    billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                [new OrderEditItemRequest(productId, 3m)], []),
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDetailResponse>(Ct))!.Order;
    }

    private async Task<(QepApiFactory Factory, Guid TenantId, Guid OwnerUserId, HttpClient Client, OrderResponse Order)>
        ManualAsync(params string[] permissions)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(
            factory, permissions.Length > 0 ? permissions : ManagerPermissions);
        return (factory, tenantId, ownerUserId, client, await CreateManualAsync(client, tenantId));
    }

    private static async Task<IReadOnlyList<(Guid ActorId, Guid? TenantId)>> AuditOfAsync(QepApiFactory factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var entries = await dbContext.AuditEntries
            .AsNoTracking()
            .Where(entry => entry.Action == DeletedAudit && entry.ResourceId == orderId.ToString())
            .ToListAsync(Ct);
        return [.. entries.Select(entry => (entry.ActorId, entry.TenantId))];
    }

    // El 409 no toca nada: el pedido sigue ahí, con la misma versión y sin auditoría ni evento.
    private static async Task AssertNotDeletableAsync(
        QepApiFactory factory, HttpClient client, Guid tenantId, Guid orderId, string? evidence = null)
    {
        var before = await GetAsync(client, tenantId, orderId);

        using var response = await DeleteAsync(client, tenantId, orderId, before.Version, evidence);

        await ProblemAsync(response, HttpStatusCode.Conflict, NotDeletable);
        Assert.Equal(before.Version, (await GetAsync(client, tenantId, orderId)).Version);
        Assert.Empty(await AuditOfAsync(factory, orderId));
        Assert.Empty(await OutboxMessagesAsync(factory, DeletedEvent));
    }

    private static async Task ActAsync(HttpClient client, Guid tenantId, Guid orderId, string action)
    {
        using var response = await client.PostAsync($"{OrderByIdUrl(tenantId, orderId)}/{action}", content: null, Ct);
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task DeletingAManualOrderAnswersNoContent()
    {
        var (_, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;
        Assert.Equal([order.Id], await ListIdsAsync(client, tenantId));

        using var response = await DeleteAsync(client, tenantId, order.Id, order.Version, "Orders_delete_manual_204.json");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync(Ct));
        using var gone = await SendAsync(client, HttpMethod.Get, OrderByIdUrl(tenantId, order.Id));
        await ProblemAsync(gone, HttpStatusCode.NotFound, "order.order.not_found");
        Assert.Empty(await ListIdsAsync(client, tenantId));
    }

    // DP-3: la cotización de origen sigue convertida; sólo deja de tener pedido.
    [Fact]
    public async Task DeletingAnOrderFromAQuotationAnswersNoContent()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        var quotationId = order.QuotationId!.Value;

        using var response = await DeleteAsync(
            client, tenantId, order.Id, order.Version, "Orders_delete_de_cotizacion_204.json");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var gone = await SendAsync(client, HttpMethod.Get, OrderUrl(tenantId, quotationId));
        await ProblemAsync(gone, HttpStatusCode.NotFound, "order.order.not_found");
        var quotation = await client.GetFromJsonAsync<QuotationResponse>($"{QuotationsUrl(tenantId)}/{quotationId}", Ct);
        Assert.Equal("Converted", quotation!.Status);
    }

    [Fact]
    public async Task DeletingWithoutIfMatchIsPreconditionRequired()
    {
        var (_, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;

        using var response = await DeleteAsync(
            client, tenantId, order.Id, version: null, "Orders_delete_sin_if_match_428.json");

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal(order.Version, (await GetAsync(client, tenantId, order.Id)).Version);
    }

    [Fact]
    public async Task DeletingWithAStaleVersionIsAConflict()
    {
        var (_, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;
        await ActAsync(client, tenantId, order.Id, "archive");
        await ActAsync(client, tenantId, order.Id, "unarchive");
        var edited = await GetAsync(client, tenantId, order.Id);
        Assert.True(edited.Version > order.Version);

        using var response = await DeleteAsync(
            client, tenantId, order.Id, order.Version, "Orders_delete_version_vieja_412.json");

        await ProblemAsync(response, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        Assert.Equal(edited.Version, (await GetAsync(client, tenantId, order.Id)).Version);
    }

    [Fact]
    public async Task DeletingAPaidOrderIsNotDeletable()
    {
        var (factory, tenantId, _, client, order) = await ManualAsync(ApproverPermissions);
        using var _ = client;
        await ActAsync(client, tenantId, order.Id, "mark-paid");

        await AssertNotDeletableAsync(factory, client, tenantId, order.Id, "Orders_delete_pagado_409.json");
    }

    [Fact]
    public async Task DeletingAPreparedOrderIsNotDeletable()
    {
        var (factory, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;
        await ActAsync(client, tenantId, order.Id, "prepare");

        await AssertNotDeletableAsync(factory, client, tenantId, order.Id, "Orders_delete_preparado_409.json");
    }

    // Sólo la marca de facturado, por SQL: facturar por la API exige el pago completo y taparía este motivo con el otro.
    [Fact]
    public async Task DeletingAnInvoicedOrderIsNotDeletable()
    {
        var (factory, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;
        await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.orders SET invoiced_at = now(), invoiced_by = '{Guid.CreateVersion7()}' WHERE id = '{order.Id}'");

        await AssertNotDeletableAsync(factory, client, tenantId, order.Id, "Orders_delete_facturado_409.json");
    }

    [Fact]
    public async Task DeletingAShopifyOrderIsNotDeletable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var advisorId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        ExternalOrderResult external;
        using (var scope = factory.Services.CreateScope())
        {
            external = await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CreateAsync(
                new ExternalOrderDraft(
                    tenantId, OrderSource.Shopify, "#6060", customerId, advisorId, null, null, null,
                    new QuotationBillingAccountRequest(
                        billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                    [new ExternalOrderLine(productId, productId, 1m, 11_900m, 0m, 19)],
                    OrderPaymentStatus.PaymentPending,
                    DateTimeOffset.UtcNow),
                Ct);
        }

        await AssertNotDeletableAsync(factory, client, tenantId, external.OrderId, "Orders_delete_shopify_409.json");
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("cancel")]
    public async Task DeletingAnArchivedOrCancelledOrderIsNotDeletable(string action)
    {
        var (factory, tenantId, _, client, order) = await ManualAsync(CancellerPermissions);
        using var _ = client;
        if (action == "cancel")
        {
            using var cancelled = await client.PostAsJsonAsync(
                OrderCancelUrl(tenantId, order.Id), new CancelOrderRequest("Duplicado"), Ct);
            cancelled.EnsureSuccessStatusCode();
        }
        else
        {
            await ActAsync(client, tenantId, order.Id, action);
        }

        await AssertNotDeletableAsync(factory, client, tenantId, order.Id);
    }

    [Fact]
    public async Task DeletingAnOrderWithAPaymentProofIsNotDeletable()
    {
        var (factory, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;
        var proof = await CreateAvailablePaymentProofFileAsync(client, factory, tenantId);
        using var added = await client.PostAsJsonAsync(
            OrderProofsUrl(tenantId, order.Id),
            new AddOrderPaymentProofsRequest([new OrderPaymentProofRequest(proof, 1_000m)]),
            Ct);
        added.EnsureSuccessStatusCode();

        await AssertNotDeletableAsync(factory, client, tenantId, order.Id);
    }

    // El adaptador real se prueba con sus módulos (Coordinadora y WMS); aquí un doble que dice que sí.
    [Fact]
    public async Task DeletingAnOrderHeldByAnotherModuleIsNotDeletable()
    {
        // Host propio, fuera del pool: la prueba sustituye un servicio con WithWebHostBuilder, y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (tenantId, ownerUserId, setupClient) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = setupClient;
        var order = await CreateManualAsync(setupClient, tenantId);
        using var held = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IOrderDeletionBlockers>();
            services.AddScoped<IOrderDeletionBlockers, AlwaysHeld>();
        }));
        using var client = held.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", ownerUserId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', ManagerPermissions));

        using var response = await DeleteAsync(client, tenantId, order.Id, order.Version);

        await ProblemAsync(response, HttpStatusCode.Conflict, NotDeletable);
        Assert.Equal(order.Version, (await GetAsync(setupClient, tenantId, order.Id)).Version);
    }

    [Fact]
    public async Task DeletingThroughAnotherTenantIsForbidden()
    {
        var (_, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;

        using var response = await DeleteAsync(
            client, Guid.CreateVersion7(), order.Id, order.Version, "Orders_delete_otro_tenant_403.json");

        await ProblemAsync(response, HttpStatusCode.Forbidden, "authorization.denied");
        Assert.Equal(order.Version, (await GetAsync(client, tenantId, order.Id)).Version);
    }

    [Fact]
    public async Task DeletingWithoutTheManagePermissionIsForbidden()
    {
        var (factory, tenantId, ownerUserId, client, order) = await ManualAsync();
        using var _ = client;
        using var reader = CreateClient(factory, ownerUserId.ToString(), tenantId.ToString(), OrdersPermissions.OrderRead);

        using var response = await DeleteAsync(
            reader, tenantId, order.Id, order.Version, "Orders_delete_sin_permiso_403.json");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(order.Version, (await GetAsync(client, tenantId, order.Id)).Version);
    }

    // La segunda respuesta es la de un id que ya no está (spec D-3) y no deja otra auditoría ni otro evento.
    [Fact]
    public async Task DeletingTwiceIsNotFound()
    {
        var (factory, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;
        using var first = await DeleteAsync(client, tenantId, order.Id, order.Version);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        using var second = await DeleteAsync(client, tenantId, order.Id, order.Version);

        await ProblemAsync(second, HttpStatusCode.NotFound, "order.order.not_found");
        Assert.Single(await AuditOfAsync(factory, order.Id));
        Assert.Single(await OutboxMessagesAsync(factory, DeletedEvent));
    }

    // Sin correr workers: la auditoría ya está en audit.entries (camino atómico) y el evento ya está en el outbox.
    [Fact]
    public async Task DeletingWritesTheAuditEntryAndTheDeletedEvent()
    {
        var (factory, tenantId, ownerUserId, client, order) = await ManualAsync();
        using var _ = client;

        using var response = await DeleteAsync(client, tenantId, order.Id, order.Version);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var audit = Assert.Single(await AuditOfAsync(factory, order.Id));
        Assert.Equal((ownerUserId, (Guid?)tenantId), audit);
        var message = Assert.Single(await OutboxMessagesAsync(factory, DeletedEvent));
        Assert.Equal(order.Id.ToString(), message.CorrelationId);
        using var payload = JsonDocument.Parse(message.PayloadJson);
        var root = payload.RootElement;
        Assert.Equal(
            ["occurredAt", "orderId", "quotationId", "tenantId", "version"],
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(tenantId, root.GetProperty("tenantId").GetGuid());
        Assert.Equal(order.Id, root.GetProperty("orderId").GetGuid());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("quotationId").ValueKind);
        Assert.Equal(order.Version + 1, root.GetProperty("version").GetInt64());
    }

    // Un guardado que falla no deja nada: ni la marca, ni la auditoría, ni el evento. El interceptor falla justo al guardar el evento.
    [Fact]
    public async Task ADeleteWhoseSaveFailsLeavesNothing()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateManualAsync(client, tenantId);
        factory.SaveFailure.FailWhenSaving = DeletedEvent;

        using var response = await DeleteAsync(client, tenantId, order.Id, order.Version);

        factory.SaveFailure.FailWhenSaving = null;
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(order.Version, (await GetAsync(client, tenantId, order.Id)).Version);
        Assert.Empty(await AuditOfAsync(factory, order.Id));
        Assert.Empty(await OutboxMessagesAsync(factory, DeletedEvent));
    }

    // Anular y archivar no cambian (CA-10): sin If-Match, 200, y se siguen viendo en la lista.
    [Fact]
    public async Task CancellingAndArchivingStayAsTheyWere()
    {
        var (_, tenantId, _, client, cancelled) = await ManualAsync(CancellerPermissions);
        using var _ = client;
        var archived = await CreateManualAsync(client, tenantId);

        using var cancel = await client.PostAsJsonAsync(
            OrderCancelUrl(tenantId, cancelled.Id), new CancelOrderRequest("Duplicado"), Ct);
        using var archive = await client.PostAsync($"{OrderByIdUrl(tenantId, archived.Id)}/archive", content: null, Ct);

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.Equal([cancelled.Id], await ListIdsAsync(client, tenantId));
        Assert.Equal([archived.Id], await ListIdsAsync(client, tenantId, "?status=Archived"));
    }

    // Tarjeta 606 §2.6: dos pedidos del mismo cliente y uno eliminado. Ninguna lectura del módulo vuelve a traerlo, ni preguntando
    // por su id. El eliminado se marca por SQL porque tiene comprobante, historial, IP y cuenta de comprador: con comprobante la API
    // no lo dejaría eliminar, y lo que se prueba aquí son las lecturas.
    [Fact]
    public async Task ADeletedOrderLeavesTheListTheHistoryAndTheExport()
    {
        var (factory, tenantId, _, client, clientId, alive, gone) = await TwoOfTheSameClientAsync();
        using var _ = client;
        var buyer = Guid.CreateVersion7();
        foreach (var order in new[] { alive, gone })
        {
            await ActAsync(client, tenantId, order.Id, "archive");
            await ActAsync(client, tenantId, order.Id, "unarchive");
            var proof = await CreateAvailablePaymentProofFileAsync(client, factory, tenantId);
            using var added = await client.PostAsJsonAsync(
                OrderProofsUrl(tenantId, order.Id),
                new AddOrderPaymentProofsRequest([new OrderPaymentProofRequest(proof, 1_000m)]),
                Ct);
            added.EnsureSuccessStatusCode();
        }

        await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.orders SET browser_ip = '203.0.113.7', buyer_account_id = '{buyer}' WHERE tenant_id = '{tenantId}'");
        // El pedido manual nace sin partes propias: una de facturación en cada uno para que el exporte de partes tenga qué leer.
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO quotations.order_parties (id, order_id, role, name)
            SELECT gen_random_uuid(), o.id, 'Billing', 'Compras Demo' FROM quotations.orders o
            WHERE o.tenant_id = '{tenantId}' AND NOT EXISTS (SELECT 1 FROM quotations.order_parties p WHERE p.order_id = o.id)
            """);
        await ExecuteSqlAsync(factory, $"UPDATE quotations.orders SET deleted_at = now() WHERE id = '{gone.Id}'");

        foreach (var query in new[]
        {
            string.Empty, $"?clientId={clientId}", "?status=Open", $"?orderNumber={Uri.EscapeDataString(gone.OrderNumber)}",
        })
        {
            var page = await client.GetFromJsonAsync<OrdersPageResponse>($"{OrdersUrl(tenantId)}{query}", Ct);
            var expected = query.StartsWith("?orderNumber", StringComparison.Ordinal) ? Array.Empty<Guid>() : [alive.Id];
            Assert.Equal(expected, page!.Items.Select(item => item.Id));
            Assert.Equal(expected.Length, page.Total);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderRepository>();
        OrderId[] both = [new OrderId(alive.Id), new OrderId(gone.Id)];
        OrderId[] onlyAlive = [new OrderId(alive.Id)];

        var exported = await orders.ListForExportAsync(
            tenantId, clientId, null, null, null, null, null, null, null, null, null, null, null, null, 10, Ct);
        Assert.Equal(onlyAlive, exported.Select(order => order.Id));
        Assert.Equal(onlyAlive, (await orders.ListItemsForExportAsync(tenantId, both, Ct)).Keys);
        Assert.Equal(onlyAlive, (await orders.ListPartiesForExportAsync(tenantId, both, Ct)).Keys);
        Assert.Equal(onlyAlive, (await orders.ListPaymentProofsForExportAsync(tenantId, both, Ct)).Keys);
        Assert.NotEmpty(await orders.ListHistoryAsync(tenantId, new OrderId(alive.Id), Ct));
        Assert.Empty(await orders.ListHistoryAsync(tenantId, new OrderId(gone.Id), Ct));
        Assert.Equal(onlyAlive, (await orders.FindOrderNumbersAsync(tenantId, both, Ct)).Keys);
        // La excepción (tarjeta 719): este par rotula filas de facturación que ya existen, así que también responde por el eliminado.
        var labelled = await orders.FindNumbersAndClientsAsync(tenantId, both, Ct);
        Assert.Equal(
            new Dictionary<OrderId, OrderNumberAndClient>
            {
                [new OrderId(alive.Id)] = new(alive.OrderNumber, clientId),
                [new OrderId(gone.Id)] = new(gone.OrderNumber, clientId),
            },
            labelled);
        Assert.Equal([alive.Id], await orders.FindIdsRequiringShippingAsync(tenantId, both, Ct));
        // Ni su fila ni como par de otro: el vivo ya sólo se cuenta a sí mismo.
        var sameIp = await orders.CountByBrowserIpAsync(tenantId, both, Ct);
        Assert.Equal(new Dictionary<Guid, int> { [alive.Id] = 1 }, sameIp);
        var (ofBuyer, total) = await orders.SearchByBuyerAsync(tenantId, buyer, 1, 10, Ct);
        Assert.Equal(onlyAlive, ofBuyer.Select(order => order.Id));
        Assert.Equal(1, total);
        Assert.NotNull(await orders.FindByBuyerAsync(tenantId, buyer, new OrderId(alive.Id), Ct));
        Assert.Null(await orders.FindByBuyerAsync(tenantId, buyer, new OrderId(gone.Id), Ct));
    }

    [Theory]
    [InlineData("save")]
    [InlineData("preview")]
    [InlineData("items")]
    [InlineData("proofs")]
    [InlineData("mark-paid")]
    [InlineData("prepare")]
    [InlineData("invoice")]
    [InlineData("archive")]
    [InlineData("cancel")]
    [InlineData("send")]
    [InlineData("pdf")]
    public async Task NoRouteByIdAnswersForADeletedOrder(string route)
    {
        var (_, tenantId, _, client, order) = await ManualAsync(
            [.. ManagerPermissions, OrdersPermissions.OrderApprove, OrdersPermissions.OrderCancel, OrdersPermissions.OrderInvoice]);
        using var _ = client;
        using var deleted = await DeleteAsync(client, tenantId, order.Id, order.Version);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var url = OrderByIdUrl(tenantId, order.Id);
        var line = Guid.CreateVersion7();
        var edits = new SaveOrderEditsRequest([new OrderEditItemRequest(line, 1m)], null, null);

        var (method, target, body) = route switch
        {
            "save" => (HttpMethod.Put, url, (object?)edits),
            "preview" => (HttpMethod.Post, $"{url}/preview", edits),
            "items" => (HttpMethod.Post, $"{url}/items", new AddOrderItemsRequest([new OrderItemAdditionRequest(line, 1m)])),
            "proofs" => (HttpMethod.Post, $"{url}/proofs",
                new AddOrderPaymentProofsRequest([new OrderPaymentProofRequest(Guid.CreateVersion7(), 1_000m)])),
            "cancel" => (HttpMethod.Post, $"{url}/cancel", new CancelOrderRequest("Duplicado")),
            "send" => (HttpMethod.Post, $"{url}/send", new SendOrderRequest()),
            _ => (HttpMethod.Post, $"{url}/{route}", null),
        };
        using var response = await SendAsync(
            client, method, target, body, ifMatch: (order.Version + 1).ToString(CultureInfo.InvariantCulture));

        await ProblemAsync(response, HttpStatusCode.NotFound, "order.order.not_found");
    }

    [Fact]
    public async Task ExportingOnlyDeletedOrdersHasNothingToExport()
    {
        var (factory, tenantId, _, client, order) = await ManualAsync();
        using var _ = client;
        using var deleted = await DeleteAsync(client, tenantId, order.Id, order.Version);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?orderNumber={Uri.EscapeDataString(order.OrderNumber)}", content: null, Ct);

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "order.export.empty");
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        Assert.False(await dbContext.ExportJobs.AnyAsync(job => job.TenantId == tenantId, Ct));
    }

    [Fact]
    public async Task TheQuotationListShowsNoOrderAfterItsDeletion()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        Assert.Equal(order.Id, Assert.Single(await ListQuotationsAsync(client, tenantId)).GetProperty("orderId").GetGuid());

        using var deleted = await DeleteAsync(client, tenantId, order.Id, order.Version);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var row = Assert.Single(await ListQuotationsAsync(client, tenantId));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("orderId").ValueKind);
    }

    [Fact]
    public async Task TheWarehouseAndTheAssistantNoLongerSeeADeletedOrder()
    {
        var (factory, tenantId, _, client, clientId, alive, gone) = await TwoOfTheSameClientAsync();
        using var _ = client;
        using var deleted = await DeleteAsync(client, tenantId, gone.Id, gone.Version);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var warehouse = scope.ServiceProvider.GetRequiredService<IWmsOrderReader>();
        var assistant = scope.ServiceProvider.GetRequiredService<IAiOrderStatusReader>();

        var (releasable, total) = await warehouse.ListReleasableAsync(tenantId, null, 1, 10, Ct);
        Assert.Equal([alive.Id], releasable.Select(order => order.OrderId));
        Assert.Equal(1, total);
        Assert.Null(await warehouse.GetAsync(tenantId, gone.Id, Ct));
        Assert.Equal(
            [alive.OrderNumber],
            (await assistant.ListAsync(tenantId, clientId, null, 10, Ct)).Select(order => order.OrderNumber));
        Assert.Empty(await assistant.ListAsync(tenantId, clientId, gone.OrderNumber, 10, Ct));
    }

    // Tarjeta 719: el historial de tandas y el aviso de facturas abiertas siguen mostrando el pedido eliminado con su número y cliente.
    [Fact]
    public async Task TheInvoicingLabelsStillNameADeletedOrder()
    {
        var (factory, tenantId, _, client, _, alive, gone) = await TwoOfTheSameClientAsync();
        using var _ = client;
        using var deleted = await DeleteAsync(client, tenantId, gone.Id, gone.Version);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var (otherTenantId, _, otherClient) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var other = otherClient;

        await using var scope = factory.Services.CreateAsyncScope();
        var invoicing = scope.ServiceProvider.GetRequiredService<IExternalOrderInvoicing>();
        var labels = await invoicing.ListLabelsAsync(tenantId, [alive.Id, gone.Id], Ct);

        Assert.Equal((gone.OrderNumber, labels[alive.Id].CustomerName), (labels[gone.Id].OrderNumber, labels[gone.Id].CustomerName));
        Assert.NotNull(labels[gone.Id].CustomerName);
        Assert.Empty(await invoicing.ListLabelsAsync(otherTenantId, [alive.Id, gone.Id], Ct));
    }

    private static async Task<IReadOnlyList<JsonElement>> ListQuotationsAsync(HttpClient client, Guid tenantId)
    {
        var page = await client.GetFromJsonAsync<JsonElement>(QuotationsUrl(tenantId), Ct);
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    private async Task<(QepApiFactory Factory, Guid TenantId, Guid OwnerUserId, HttpClient Client, Guid ClientId,
        OrderResponse Alive, OrderResponse Gone)> TwoOfTheSameClientAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var alive = await CreateManualAsync(client, tenantId, clientId);
        var gone = await CreateManualAsync(client, tenantId, clientId);
        return (factory, tenantId, ownerUserId, client, clientId, alive, gone);
    }

    private sealed class AlwaysHeld : IOrderDeletionBlockers
    {
        public Task<bool> AnyAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
