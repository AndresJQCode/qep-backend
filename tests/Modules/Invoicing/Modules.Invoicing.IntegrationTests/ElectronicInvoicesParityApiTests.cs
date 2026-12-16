using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Invoicing.Infrastructure.Batches;
using Modules.Siigo.IntegrationTests;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-1 (spec 2026-12-15 electronic invoices routes): las rutas viejas y las nuevas dan lo mismo sobre el mismo pedido, con Siigo (el doble de
/// su red). Los códigos gemelos van como literales: la prueba no recalcula la tabla que comprueba.
/// </summary>
public sealed class ElectronicInvoicesParityApiTests
{
    private const string SiigoInvoiceId = "d1b6c0a2-77aa-4e5f-9a0c-0a1b2c3d4e5f";

    // El código neutro y el que la ruta vieja da para lo mismo.
    private static readonly Dictionary<string, string> LegacyTwins = new(StringComparer.Ordinal)
    {
        ["invoicing.invoice.no_connection"] = "siigo.invoice.no_connection",
        ["invoicing.connection_unavailable"] = "siigo.connection_unavailable",
        ["invoicing.batch.order_in_progress"] = "siigo.invoice_batch.order_in_progress",
        ["invoicing.batch.not_found"] = "siigo.invoice_batch.not_found",
        ["invoicing.invoice.resolve_too_early"] = "siigo.invoice.resolve_too_early",
        ["invoicing.invoice.state_invalid"] = "siigo.invoice.state_invalid",
        ["invoicing.invoice.unavailable"] = "siigo.invoice.unavailable",
        ["invoicing.invoice.provider_service"] = "siigo.invoice.siigo_service",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheInvoiceListIsTheSame()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();

        var (legacy, neutral) = await setup.BothAsync(HttpMethod.Get, "", HttpStatusCode.OK);

        AssertSameAsLegacy(legacy, neutral);
        var provider = neutral[0].GetProperty("provider");
        Assert.Equal(("siigo", "Siigo"), (provider.GetProperty("key").GetString(), provider.GetProperty("name").GetString()));
    }

    [Theory]
    [InlineData("available")]
    [InlineData("without-provider")]
    [InlineData("paused")]
    public async Task TheAvailabilityIsTheSame(string scenario)
    {
        await using var setup = await Setup.CreateAsync();
        if (scenario == "without-provider")
        {
            await setup.ExecuteAsync(
                "UPDATE invoicing.company_providers SET provider_key = NULL, connection_id = NULL, version = version + 1");
        }
        else if (scenario == "paused")
        {
            await setup.ExecuteAsync("UPDATE integrations.connections SET status = 'Paused'");
        }

        var (legacy, neutral) = await setup.BothAsync(HttpMethod.Get, "/availability", HttpStatusCode.OK);

        AssertSameAsLegacy(legacy, neutral);
        Assert.Equal(scenario == "available", neutral.GetProperty("available").GetBoolean());
        Assert.Equal(
            scenario == "without-provider" ? JsonValueKind.Null : JsonValueKind.Object, neutral.GetProperty("provider").ValueKind);
    }

    // La moneda la dice el proveedor, así que sin proveedor las dos rutas dicen que falta (tarjeta 520: el orden de la emisión).
    [Fact]
    public async Task AForeignCurrencyWithoutProviderIsNoConnectionOnBothRoutes()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.ExecuteAsync("UPDATE invoicing.company_providers SET provider_key = NULL, connection_id = NULL, version = version + 1");
        await setup.ExecuteAsync("UPDATE quotations.orders SET currency = 'USD'");

        var (legacy, neutral) = await setup.BothAsync(HttpMethod.Get, "/availability", HttpStatusCode.OK);

        AssertSameAsLegacy(legacy, neutral);
        Assert.Equal("invoicing.invoice.no_connection", neutral.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ThePreviewIsTheSame()
    {
        await using var setup = await Setup.CreateAsync();

        var (legacy, neutral) = await setup.BothAsync(HttpMethod.Get, "/preview", HttpStatusCode.OK);

        AssertSameAsLegacy(legacy, neutral);
        Assert.NotEmpty(neutral.GetProperty("drafts").EnumerateArray());
    }

    [Fact]
    public async Task TheBatchIsTheSame()
    {
        await using var setup = await Setup.CreateAsync();
        var created = await setup.SendAsync(HttpMethod.Post, setup.NewBatches(), new { orderIds = new[] { setup.Order.OrderId } });
        Assert.Equal(HttpStatusCode.Accepted, created.Status);
        await setup.DrainAsync();
        var id = created.Body.GetProperty("id").GetGuid();

        var legacy = await setup.SendAsync(HttpMethod.Get, setup.LegacyBatches($"/{id}"));
        var neutral = await setup.SendAsync(HttpMethod.Get, setup.NewBatches($"/{id}"));

        Assert.Equal(HttpStatusCode.OK, legacy.Status);
        Assert.Equal(HttpStatusCode.OK, neutral.Status);
        AssertSameAsLegacy(legacy.Body, neutral.Body);
        Assert.Equal("Invoiced", neutral.Body.GetProperty("items")[0].GetProperty("status").GetString());
    }

    // La lista nueva suma `providers`; la vieja no cambia.
    [Fact]
    public async Task TheBatchListIsTheSame()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();

        var legacy = await setup.SendAsync(HttpMethod.Get, setup.LegacyBatches());
        var neutral = await setup.SendAsync(HttpMethod.Get, setup.NewBatches());

        Assert.Equal(HttpStatusCode.OK, legacy.Status);
        Assert.Equal(HttpStatusCode.OK, neutral.Status);
        AssertSameAsLegacy(legacy.Body, neutral.Body);
        var provider = Assert.Single(neutral.Body.GetProperty("items")[0].GetProperty("providers").EnumerateArray());
        Assert.Equal(("siigo", "Siigo"), (provider.GetProperty("key").GetString(), provider.GetProperty("name").GetString()));
        Assert.False(legacy.Body.GetProperty("items")[0].TryGetProperty("providers", out _));
    }

    [Theory]
    [InlineData("order-in-progress", HttpStatusCode.Conflict, "invoicing.batch.order_in_progress")]
    [InlineData("unknown-batch", HttpStatusCode.NotFound, "invoicing.batch.not_found")]
    [InlineData("resolve-too-early", HttpStatusCode.UnprocessableEntity, "invoicing.invoice.resolve_too_early")]
    [InlineData("stamp-not-created", HttpStatusCode.UnprocessableEntity, "invoicing.invoice.state_invalid")]
    public async Task TheErrorsKeepTheirStatusWithANeutralCode(string scenario, HttpStatusCode status, string code)
    {
        await using var setup = await Setup.CreateAsync();
        var orders = new { orderIds = new[] { setup.Order.OrderId } };
        HttpMethod method = HttpMethod.Post;
        string legacyPath;
        string neutralPath;
        object? legacyBody = null;
        switch (scenario)
        {
            case "order-in-progress":
                await setup.SendAsync(HttpMethod.Post, setup.NewBatches(), orders);
                (legacyPath, neutralPath, legacyBody) = (setup.LegacyBatches(), setup.NewBatches(), orders);
                break;
            case "unknown-batch":
                var id = Guid.CreateVersion7();
                method = HttpMethod.Get;
                (legacyPath, neutralPath) = (setup.LegacyBatches($"/{id}"), setup.NewBatches($"/{id}"));
                break;
            default:
                // Siigo contesta 500: la factura queda Pending y por confirmar.
                setup.Siigo.On("/v1/invoices", HttpStatusCode.InternalServerError, "{}");
                await setup.IssueAsync();
                var tail = scenario == "resolve-too-early" ? "/resolve" : "/stamp";
                (legacyPath, neutralPath) = (setup.Legacy(tail), setup.New(tail));
                legacyBody = scenario == "resolve-too-early" ? new { outcome = "missing" } : null;
                break;
        }

        var legacy = await setup.SendAsync(method, legacyPath, legacyBody);
        var neutral = await setup.SendAsync(method, neutralPath, legacyBody);

        Assert.Equal(status, legacy.Status);
        Assert.Equal(status, neutral.Status);
        Assert.Equal(code, neutral.Body.GetProperty("code").GetString());
        // El texto de «aún no se puede declarar que no existe» nombra al proveedor sólo en la ruta vieja: se comparan el status, el
        // código y details.availableAt.
        string[] ignored = scenario == "resolve-too-early" ? ["instance", "traceId", "detail"] : ["instance", "traceId"];
        AssertSameAsLegacy(Without(legacy.Body, ignored), Without(neutral.Body, ignored));
    }

    // Una fila de antes de la mudanza guarda el código con el nombre del proveedor y no se reescribe.
    [Fact]
    public async Task AStoredSiigoCodeReadsNeutralOnlyOnTheNewRoute()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();
        await setup.ExecuteAsync(
            "UPDATE invoicing.invoices SET status = 'Annulled', error_code = 'siigo.invoice.annulled_in_siigo'");

        var (legacy, neutral) = await setup.BothAsync(HttpMethod.Get, "", HttpStatusCode.OK);

        Assert.Equal("siigo.invoice.annulled_in_siigo", legacy[0].GetProperty("errorCode").GetString());
        Assert.Equal("invoicing.invoice.annulled_by_provider", neutral[0].GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task ASiigoOutageIsNeutralOnTheNewRoute()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();
        setup.Siigo.On($"/v1/invoices/{SiigoInvoiceId}/pdf", HttpStatusCode.OK, "{}");
        var id = await InvoicingApiHarness.ScalarAsync<Guid?>(setup.World.ConnectionString, "SELECT id FROM invoicing.invoices");

        var legacy = await setup.SendAsync(HttpMethod.Get, setup.Legacy($"/{id}/pdf"));
        var neutral = await setup.SendAsync(HttpMethod.Get, setup.New($"/{id}/pdf"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, legacy.Status);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, neutral.Status);
        Assert.Equal("siigo.unavailable", legacy.Body.GetProperty("code").GetString());
        Assert.Equal("invoicing.provider_unavailable", neutral.Body.GetProperty("code").GetString());
        Assert.Equal(legacy.Body.GetProperty("detail").GetString(), neutral.Body.GetProperty("detail").GetString());
    }

    // `instance` es la ruta pedida y `traceId` es de cada petición: no son parte de lo que se compara.
    private static JsonElement Without(JsonElement problem, string[] properties)
    {
        var node = JsonNode.Parse(problem.GetRawText())!.AsObject();
        foreach (var property in properties)
        {
            node.Remove(property);
        }

        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>Lo nuevo, llevado a los nombres y códigos de hoy, es idéntico a lo viejo: se quitan <c>provider</c>, <c>providers</c> y <c>companyName</c>, se
    /// renombran los campos con el nombre del proveedor y se traduce cada código con su gemelo.</summary>
    private static void AssertSameAsLegacy(JsonElement legacy, JsonElement neutral)
    {
        var translated = ToLegacy(JsonNode.Parse(neutral.GetRawText()));
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(legacy.GetRawText()), translated),
            $"legacy: {legacy.GetRawText()}\nneutral (translated): {translated?.ToJsonString()}");
    }

    private static JsonNode? ToLegacy(JsonNode? node) => node switch
    {
        JsonObject value => new JsonObject(value
            .Where(property => property.Key is not ("provider" or "providers" or "companyName"))
            .Select(property => KeyValuePair.Create(LegacyName(property.Key), ToLegacy(property.Value)))),
        JsonArray array => new JsonArray([.. array.Select(ToLegacy)]),
        JsonValue value when value.TryGetValue<string>(out var text) && LegacyTwins.TryGetValue(text, out var twin) =>
            JsonValue.Create(twin),
        null => null,
        _ => node.DeepClone(),
    };

    private static string LegacyName(string name) => name switch
    {
        "providerTotal" => "siigoTotal",
        "providerErrors" => "siigoErrors",
        "providerPaymentTypeId" => "siigoPaymentTypeId",
        _ => name,
    };

    /// <summary>Un pedido pagado del café, que factura con «Siigo principal» configurado, y un cliente con
    /// <c>invoicing.invoice.issue</c> (la ruta vieja lo acepta por equivalencia).</summary>
    private sealed record Setup(InvoicingWorld World, FakeSiigoApi Siigo, PaidOrder Order, HttpClient Client) : IAsyncDisposable
    {
        public static async Task<Setup> CreateAsync()
        {
            var siigo = new FakeSiigoApi();
            var world = await InvoicingWorld.CreateAsync(configureServices: services =>
                services.AddHttpClient("siigo").ConfigurePrimaryHttpMessageHandler(siigo.CreateHandler));
            await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
            var order = await world.SeedPaidOrderAsync();
            siigo.AddProduct("p-100", InvoicingOrderSeed.ProductCode, "Aceite esencial Siigo");
            await world.ConfigureSiigoAsync(world.MainConnection, order);
            siigo.OnRequest("/v1/customers", call => call.Method == HttpMethod.Get
                ? FakeSiigoApi.Respond(HttpStatusCode.OK, """{"pagination":{"page":1,"page_size":25,"total_results":0},"results":[]}""")
                : FakeSiigoApi.Respond(HttpStatusCode.Created, """{"id":"c-1","identification":"900555444","active":true}"""));
            siigo.On("/v1/invoices", HttpStatusCode.Created, $$$"""{"id":"{{{SiigoInvoiceId}}}","name":"FV-1-123","total":35700}""");
            return new Setup(world, siigo, order, world.ClientWith(InvoicingPermissions.InvoiceIssue));
        }

        public string Legacy(string tail = "") => $"/api/v1/tenants/{World.TenantId}/orders/{Order.OrderId}/siigo-invoice{tail}";

        public string New(string tail = "") => $"/api/v1/tenants/{World.TenantId}/orders/{Order.OrderId}/electronic-invoices{tail}";

        public string LegacyBatches(string tail = "") => $"/api/v1/tenants/{World.TenantId}/siigo/invoice-batches{tail}";

        public string NewBatches(string tail = "") => $"/api/v1/tenants/{World.TenantId}/invoicing/batches{tail}";

        public async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await Client.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
        }

        public async Task<(JsonElement Legacy, JsonElement Neutral)> BothAsync(HttpMethod method, string tail, HttpStatusCode status)
        {
            var legacy = await SendAsync(method, Legacy(tail));
            var neutral = await SendAsync(method, New(tail));
            Assert.True(legacy.Status == status, $"legacy {(int)legacy.Status}: {legacy.Body}");
            Assert.True(neutral.Status == status, $"neutral {(int)neutral.Status}");
            return (legacy.Body, neutral.Body);
        }

        public async Task IssueAsync()
        {
            var created = await SendAsync(HttpMethod.Post, NewBatches(), new { orderIds = new[] { Order.OrderId } });
            Assert.Equal(HttpStatusCode.Accepted, created.Status);
            await DrainAsync();
        }

        public async Task DrainAsync()
        {
            var worker = ActivatorUtilities.CreateInstance<InvoiceBatchWorker>(World.Factory.Services, TimeProvider.System);
            await worker.DrainAsync(Ct);
        }

        public Task ExecuteAsync(string sql) => InvoicingApiHarness.ExecuteAsync(World.ConnectionString, sql);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await World.DisposeAsync();
        }
    }
}
