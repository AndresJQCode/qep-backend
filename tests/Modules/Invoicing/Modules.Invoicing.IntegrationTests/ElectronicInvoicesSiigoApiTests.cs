using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.IntegrationTests;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Las rutas <c>…/electronic-invoices</c> y <c>…/invoicing/batches</c> con Siigo (el doble de su red) sobre un pedido pagado. Lo esperado va
/// como literal: los códigos son los de Facturación electrónica, también para lo que Siigo contesta o quedó guardado con su nombre.
/// </summary>
public sealed class ElectronicInvoicesSiigoApiTests
{
    private const string SiigoInvoiceId = "d1b6c0a2-77aa-4e5f-9a0c-0a1b2c3d4e5f";

    [Fact]
    public async Task TheInvoiceListNamesSiigoAsTheProvider()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();

        var row = Assert.Single((await setup.OkAsync(HttpMethod.Get, setup.New())).EnumerateArray());

        Assert.Equal(("Created", "FV-1-123"), (row.GetProperty("status").GetString(), row.GetProperty("number").GetString()));
        Assert.Equal(35700m, row.GetProperty("providerTotal").GetDecimal());
        Assert.Equal(("siigo", "Siigo"), ProviderOf(row.GetProperty("provider")));
    }

    [Theory]
    [InlineData("available", null)]
    [InlineData("without-provider", "invoicing.invoice.no_connection")]
    [InlineData("paused", "invoicing.connection_unavailable")]
    public async Task TheAvailabilitySaysWhyWithANeutralCode(string scenario, string? reason)
    {
        await using var setup = await Setup.CreateAsync();
        if (scenario == "without-provider")
        {
            await setup.ExecuteAsync(Setup.ReleaseProviderSql);
        }
        else if (scenario == "paused")
        {
            await setup.ExecuteAsync("UPDATE integrations.connections SET status = 'Paused'");
        }

        var availability = await setup.OkAsync(HttpMethod.Get, setup.New("/availability"));

        Assert.Equal(reason is null, availability.GetProperty("available").GetBoolean());
        Assert.Equal(reason, availability.GetProperty("reason").GetString());
        Assert.Equal(
            scenario == "without-provider" ? JsonValueKind.Null : JsonValueKind.Object, availability.GetProperty("provider").ValueKind);
    }

    // La moneda la dice el proveedor, así que sin proveedor se dice que falta (tarjeta 520: el orden de la emisión).
    [Fact]
    public async Task AForeignCurrencyWithoutProviderIsNoConnection()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.ExecuteAsync(Setup.ReleaseProviderSql);
        await setup.ExecuteAsync("UPDATE quotations.orders SET currency = 'USD'");

        var availability = await setup.OkAsync(HttpMethod.Get, setup.New("/availability"));

        Assert.Equal("invoicing.invoice.no_connection", availability.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ThePreviewProposesThePaymentTypeOfTheProvider()
    {
        await using var setup = await Setup.CreateAsync();

        var preview = await setup.OkAsync(HttpMethod.Get, setup.New("/preview"));

        var draft = Assert.Single(preview.GetProperty("drafts").EnumerateArray());
        var payments = draft.GetProperty("payments").EnumerateArray().ToList();
        Assert.NotEmpty(payments);
        Assert.All(payments, payment => Assert.Equal("5101", payment.GetProperty("providerPaymentTypeId").GetString()));
    }

    [Fact]
    public async Task ABatchInvoicesTheOrderWithSiigo()
    {
        await using var setup = await Setup.CreateAsync();
        var id = await setup.IssueAsync();

        var batch = await setup.OkAsync(HttpMethod.Get, setup.Batches($"/{id}"));

        var item = Assert.Single(batch.GetProperty("items").EnumerateArray());
        Assert.Equal(("Invoiced", "FV-1-123"), (item.GetProperty("status").GetString(), item.GetProperty("invoiceNumber").GetString()));
        Assert.Equal(("siigo", "Siigo"), ProviderOf(item.GetProperty("provider")));
    }

    [Fact]
    public async Task TheBatchListNamesItsProviders()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();

        var list = await setup.OkAsync(HttpMethod.Get, setup.Batches());

        var summary = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(("siigo", "Siigo"), ProviderOf(Assert.Single(summary.GetProperty("providers").EnumerateArray())));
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
        string path;
        object? body = null;
        switch (scenario)
        {
            case "order-in-progress":
                await setup.SendAsync(HttpMethod.Post, setup.Batches(), orders);
                (path, body) = (setup.Batches(), orders);
                break;
            case "unknown-batch":
                method = HttpMethod.Get;
                path = setup.Batches($"/{Guid.CreateVersion7()}");
                break;
            default:
                // Siigo contesta 500: la factura queda Pending y por confirmar.
                setup.Siigo.On("/v1/invoices", HttpStatusCode.InternalServerError, "{}");
                await setup.IssueAsync();
                path = setup.New(scenario == "resolve-too-early" ? "/resolve" : "/stamp");
                body = scenario == "resolve-too-early" ? new { outcome = "missing" } : null;
                break;
        }

        var response = await setup.SendAsync(method, path, body);

        Assert.Equal(status, response.Status);
        Assert.Equal(code, response.Body.GetProperty("code").GetString());
    }

    // Una fila de antes de la mudanza guarda el código con el nombre del proveedor y no se reescribe.
    [Theory]
    [InlineData("siigo.invoice.annulled_in_siigo", "invoicing.invoice.annulled_by_provider")]
    [InlineData("siigo.invoice.siigo_service", "invoicing.invoice.provider_service")]
    public async Task AStoredSiigoCodeReadsNeutral(string stored, string read)
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();
        await InvoicingApiHarness.ExecuteAsync(
            setup.World.ConnectionString,
            "UPDATE invoicing.invoices SET status = 'Annulled', error_code = @code WHERE tenant_id = @tenant",
            ("code", stored),
            ("tenant", setup.World.TenantId));

        var rows = await setup.OkAsync(HttpMethod.Get, setup.New());

        Assert.Equal(read, rows[0].GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task ASiigoOutageIsNeutral()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();
        setup.Siigo.On($"/v1/invoices/{SiigoInvoiceId}/pdf", HttpStatusCode.OK, "{}");
        var id = await InvoicingApiHarness.ScalarAsync<Guid?>(setup.World.ConnectionString, "SELECT id FROM invoicing.invoices");

        var response = await setup.SendAsync(HttpMethod.Get, setup.New($"/{id}/pdf"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
        Assert.Equal("invoicing.provider_unavailable", response.Body.GetProperty("code").GetString());
    }

    private static (string? Key, string? Name) ProviderOf(JsonElement provider) =>
        (provider.GetProperty("key").GetString(), provider.GetProperty("name").GetString());

    /// <summary>Un pedido pagado del café, que factura con «Siigo principal» configurado, y un cliente con
    /// <c>invoicing.invoice.issue</c>.</summary>
    private sealed record Setup(InvoicingWorld World, FakeSiigoApi Siigo, PaidOrder Order, HttpClient Client)
        : InvoicingHttpSetup(World, Client, TimeProvider.System, AssertNeutral: null)
    {
        /// <summary>Deja a las empresas sin Proveedor de facturación (cada prueba tiene su base).</summary>
        public const string ReleaseProviderSql =
            "UPDATE invoicing.company_providers SET provider_key = NULL, connection_id = NULL, version = version + 1";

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

        public string New(string tail = "") => $"/api/v1/tenants/{World.TenantId}/orders/{Order.OrderId}/electronic-invoices{tail}";

        public async Task<Guid> IssueAsync()
        {
            var created = await SendAsync(HttpMethod.Post, Batches(), new { orderIds = new[] { Order.OrderId } });
            Assert.Equal(HttpStatusCode.Accepted, created.Status);
            await DrainAsync();
            return created.Body.GetProperty("id").GetGuid();
        }

        public Task ExecuteAsync(string sql) => InvoicingApiHarness.ExecuteAsync(World.ConnectionString, sql);
    }
}
