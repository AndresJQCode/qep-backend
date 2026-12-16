using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Infrastructure.Batches;
using Modules.Siigo.IntegrationTests;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Una tanda con pedidos de empresas que facturan con Proveedores de facturación distintos (Siigo, por el doble de su red, y el proveedor
/// ficticio) y una sin proveedor, por HTTP contra la base real. Los códigos del proveedor nunca salen por las rutas neutras; su nombre sí.
/// </summary>
public sealed class MultiProviderInvoiceBatchesApiTests
{
    private const string SiigoInvoiceId = "d1b6c0a2-77aa-4e5f-9a0c-0a1b2c3d4e5f";
    private const string NoConnection = "invoicing.invoice.no_connection";

    private static readonly (string Key, string Name) Siigo = ("siigo", "Siigo");
    private static readonly (string Key, string Name) Fake = ("fake", "Proveedor de pruebas");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheListNamesTheProvidersOfEachBatch()
    {
        await using var setup = await Setup.CreateAsync();
        var mixed = await setup.IssueAsync(setup.Cafe, setup.North, setup.Hardware);
        var orphan = await setup.IssueAsync(setup.Hardware);

        var page = await setup.OkAsync(HttpMethod.Get, setup.Batches(), "invoicing_batches_list.json");

        Assert.Equal(
            (2, 1, 25),
            (page.GetProperty("total").GetInt32(), page.GetProperty("page").GetInt32(), page.GetProperty("pageSize").GetInt32()));
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([orphan, mixed], items.Select(batch => batch.GetProperty("id").GetGuid()));
        Assert.Empty(items[0].GetProperty("providers").EnumerateArray());
        Assert.Equal([Siigo, Fake], ProvidersOf(items[1]));
        Assert.Equal("Finished", items[1].GetProperty("status").GetString());
        var counts = items[1].GetProperty("statusCounts").EnumerateArray()
            .ToDictionary(count => count.GetProperty("status").GetString()!, count => count.GetProperty("count").GetInt32());
        Assert.Equal((2, 1), (counts["Invoiced"], counts["Skipped"]));
    }

    [Fact]
    public async Task AnUnreadablePageIsAValidationError()
    {
        await using var setup = await Setup.CreateAsync();

        var response = await setup.SendAsync(
            HttpMethod.Get, setup.Batches("?page=abc"), evidence: "invoicing_batches_list_validation.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.Status);
        Assert.Equal("validation.failed", response.Body.GetProperty("code").GetString());
        Assert.True(response.Body.GetProperty("errors").TryGetProperty("page", out _));
    }

    // CA-1 y CA-3.
    [Fact]
    public async Task ABatchMixingProvidersInvoicesEachOrderWithItsCompanysProvider()
    {
        await using var setup = await Setup.CreateAsync();

        var created = await setup.CreateBatchAsync("invoicing_batches_mixed_create.json", setup.Cafe, setup.North, setup.Hardware);
        Assert.All(created.GetProperty("items").EnumerateArray(), item =>
        {
            Assert.Equal("Pending", item.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("provider").ValueKind);
        });
        await setup.DrainAsync();
        var batch = await setup.OkAsync(
            HttpMethod.Get, setup.Batches($"/{created.GetProperty("id").GetGuid()}"), "invoicing_batches_mixed_get.json");

        Assert.Equal("Finished", batch.GetProperty("status").GetString());
        var cafe = ItemOf(batch, setup.Cafe);
        Assert.Equal(("Invoiced", "FV-1-123"), StatusAndNumber(cafe));
        Assert.Equal(Siigo, ProviderOf(cafe));
        var north = ItemOf(batch, setup.North);
        Assert.Equal(("Invoiced", "FAKE-1"), StatusAndNumber(north));
        Assert.Equal(Fake, ProviderOf(north));
        var hardware = ItemOf(batch, setup.Hardware);
        Assert.Equal(
            ("Skipped", NoConnection),
            (hardware.GetProperty("status").GetString(), hardware.GetProperty("errorCode").GetString()));
        Assert.Equal(JsonValueKind.Null, hardware.GetProperty("provider").ValueKind);
        Assert.Equal(1, setup.SiigoApi.CallsTo("/v1/invoices"));
        Assert.Single(setup.Provider.Sent);
    }

    // CA-2: el pedido del proveedor que no contesta va primero, para que el otro dependa de que la tanda siga.
    [Theory]
    [InlineData("fake")]
    [InlineData("siigo")]
    public async Task AProviderThatDoesNotAnswerDoesNotStopTheOther(string silent)
    {
        await using var setup = await Setup.CreateAsync();
        var isFake = silent == "fake";
        if (isFake)
        {
            setup.Provider.Answer = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, MayHaveLeft: true);
        }
        else
        {
            setup.SiigoApi.On("/v1/invoices", HttpStatusCode.InternalServerError, "{}");
        }

        var (first, second) = isFake ? (setup.North, setup.Cafe) : (setup.Cafe, setup.North);

        var id = await setup.IssueAsync(first, second);
        var batch = await setup.OkAsync(
            HttpMethod.Get, setup.Batches($"/{id}"), $"invoicing_batches_{silent}_without_answer.json");

        Assert.Equal("Finished", batch.GetProperty("status").GetString());
        var unanswered = ItemOf(batch, first);
        Assert.Equal(
            ("ToConfirm", isFake ? "invoicing.invoice.timeout" : "invoicing.invoice.unavailable"),
            (unanswered.GetProperty("status").GetString(), unanswered.GetProperty("errorCode").GetString()));
        Assert.Equal(isFake ? Fake : Siigo, ProviderOf(unanswered));
        var invoiced = ItemOf(batch, second);
        Assert.Equal(("Invoiced", isFake ? "FV-1-123" : "FAKE-1"), StatusAndNumber(invoiced));
    }

    // CA-4.
    [Fact]
    public async Task AnItemKeepsTheProviderItWasIssuedWithAfterTheCompanyMoves()
    {
        await using var setup = await Setup.CreateAsync();
        var id = await setup.IssueAsync(setup.Cafe, setup.North, setup.Hardware);

        // Una conexión factura para una sola empresa: la distribuidora la suelta antes de que el café la tome.
        var (request, response) = await setup.World.PutProviderAsync(setup.World.NorthCompany, null, "\"1\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await setup.World.AssignAsync(setup.World.CafeCompany, setup.Provider.ConnectionId, expectedVersion: 1);

        var batch = await setup.OkAsync(HttpMethod.Get, setup.Batches($"/{id}"), "invoicing_batches_after_company_moves.json");
        var page = await setup.OkAsync(HttpMethod.Get, setup.Batches());

        Assert.Equal(Siigo, ProviderOf(ItemOf(batch, setup.Cafe)));
        Assert.Equal(Fake, ProviderOf(ItemOf(batch, setup.North)));
        Assert.Equal([Siigo, Fake], ProvidersOf(Assert.Single(page.GetProperty("items").EnumerateArray())));
    }

    private static JsonElement ItemOf(JsonElement batch, PaidOrder order) =>
        batch.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("orderId").GetGuid() == order.OrderId);

    private static (string?, string?) StatusAndNumber(JsonElement item) =>
        (item.GetProperty("status").GetString(), item.GetProperty("invoiceNumber").GetString());

    private static (string Key, string Name) ProviderRef(JsonElement provider) =>
        (provider.GetProperty("key").GetString()!, provider.GetProperty("name").GetString()!);

    private static (string Key, string Name) ProviderOf(JsonElement item) => ProviderRef(item.GetProperty("provider"));

    private static IEnumerable<(string Key, string Name)> ProvidersOf(JsonElement batch) =>
        batch.GetProperty("providers").EnumerateArray().Select(ProviderRef);

    /// <summary>El café factura con «Siigo principal», la distribuidora con el proveedor ficticio y «Ferretería El Roble SAS» no tiene
    /// proveedor; un pedido pagado de cada una, el reloj de la prueba y un cliente con <c>invoicing.invoice.issue</c>.</summary>
    private sealed record Setup(
        InvoicingWorld World,
        FakeSiigoApi SiigoApi,
        FakeInvoicingProvider Provider,
        PaidOrder Cafe,
        PaidOrder North,
        PaidOrder Hardware,
        ShiftedTime Time,
        HttpClient Client) : IAsyncDisposable
    {
        public static async Task<Setup> CreateAsync()
        {
            var siigo = new FakeSiigoApi();
            var fake = new FakeInvoicingProvider();
            var time = new ShiftedTime();
            var world = await InvoicingWorld.CreateAsync(configureServices: services =>
            {
                services.AddSingleton<IInvoicingProvider>(fake);
                services.Replace(ServiceDescriptor.Singleton<IClock>(time));
                services.AddHttpClient("siigo").ConfigurePrimaryHttpMessageHandler(siigo.CreateHandler);
            });
            using var seed = InvoicingApiHarness.CreateClient(
                world.Factory, world.OwnerUserId, world.TenantId, InvoicingApiHarness.SeedPermissions);
            var hardwareCompany = await InvoicingApiHarness.CreateCompanyAsync(
                seed, world.TenantId, "Ferretería El Roble SAS", "901444555");
            await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
            await world.AssignAsync(world.NorthCompany, fake.ConnectionId, expectedVersion: 0);

            var cafe = await world.SeedPaidOrderAsync();
            var north = await world.SeedPaidOrderAsync(world.NorthCompany, cafe);
            var hardware = await world.SeedPaidOrderAsync(hardwareCompany, cafe);

            siigo.AddProduct("p-100", InvoicingOrderSeed.ProductCode, "Aceite esencial Siigo");
            await world.ConfigureSiigoAsync(world.MainConnection, cafe);
            siigo.OnRequest("/v1/customers", call => call.Method == HttpMethod.Get
                ? FakeSiigoApi.Respond(HttpStatusCode.OK, """{"pagination":{"page":1,"page_size":25,"total_results":0},"results":[]}""")
                : FakeSiigoApi.Respond(HttpStatusCode.Created, """{"id":"c-1","identification":"900555444","active":true}"""));
            siigo.On("/v1/invoices", HttpStatusCode.Created, $$$"""{"id":"{{{SiigoInvoiceId}}}","name":"FV-1-123","total":35700}""");
            return new Setup(
                world, siigo, fake, cafe, north, hardware, time, world.ClientWith(InvoicingPermissions.InvoiceIssue));
        }

        public string Batches(string tail = "") => $"/api/v1/tenants/{World.TenantId}/invoicing/batches{tail}";

        public async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
            HttpMethod method, string path, object? body = null, string? evidence = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await Client.SendAsync(request, Ct);
            if (evidence is not null)
            {
                await ApiEvidence.WriteAsync(evidence, request, body, response);
            }

            var text = await response.Content.ReadAsStringAsync(Ct);
            AssertNoProviderCodes(text);
            return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
        }

        public async Task<JsonElement> OkAsync(HttpMethod method, string path, string? evidence = null)
        {
            var response = await SendAsync(method, path, evidence: evidence);
            Assert.True(response.Status == HttpStatusCode.OK, $"{(int)response.Status}: {response.Body}");
            return response.Body;
        }

        public async Task<JsonElement> CreateBatchAsync(string? evidence, params PaidOrder[] orders)
        {
            var created = await SendAsync(
                HttpMethod.Post, Batches(), new { orderIds = orders.Select(order => order.OrderId).ToArray() }, evidence);
            Assert.True(created.Status == HttpStatusCode.Accepted, $"{(int)created.Status}: {created.Body}");
            return created.Body;
        }

        /// <summary>Una tanda de esos pedidos y una pasada del worker con el reloj de la prueba.</summary>
        public async Task<Guid> IssueAsync(params PaidOrder[] orders)
        {
            var created = await CreateBatchAsync(null, orders);
            await DrainAsync();
            return created.GetProperty("id").GetGuid();
        }

        public async Task DrainAsync()
        {
            var worker = ActivatorUtilities.CreateInstance<InvoiceBatchWorker>(World.Factory.Services, (TimeProvider)Time);
            await worker.DrainAsync(Ct);
        }

        // El nombre del proveedor sí viaja; un código suyo (`siigo.…`) no.
        private static void AssertNoProviderCodes(string body) =>
            Assert.DoesNotContain("\"siigo.", body, StringComparison.OrdinalIgnoreCase);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await World.DisposeAsync();
        }
    }
}
