using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Application;
using Modules.Invoicing.Application;
using Modules.Siigo.IntegrationTests;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-2 (spec 2026-12-15 cambiar de proveedor): con la conexión pausada se sigue consultando lo ya emitido (lista, PDF, envío a la DIAN,
/// anulación y resolución) y no se emite nada nuevo. Por HTTP, con Siigo simulado en la red.
/// </summary>
public sealed class PausedConnectionInvoicesApiTests
{
    private const string SiigoInvoiceId = "d1b6c0a2-77aa-4e5f-9a0c-0a1b2c3d4e5f";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithItsConnectionPausedAnIssuedInvoiceStillGivesItsPdfStampAndAnnulment()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.IssueAsync();
        await setup.World.PauseConnectionAsync(setup.World.MainConnection);

        var list = await setup.OkAsync(HttpMethod.Get, setup.Invoices(), evidence: "paused_connection_invoice_list.json");

        var row = Assert.Single(list.EnumerateArray());
        Assert.Equal(("Created", "FV-1-123"), (row.GetProperty("status").GetString(), row.GetProperty("number").GetString()));
        var provider = row.GetProperty("provider");
        Assert.Equal(("siigo", "Siigo"), (provider.GetProperty("key").GetString(), provider.GetProperty("name").GetString()));

        using var pdfRequest = new HttpRequestMessage(HttpMethod.Get, setup.Invoices($"/{row.GetProperty("id").GetGuid()}/pdf"));
        using var pdf = await setup.Client.SendAsync(pdfRequest, Ct);
        await ApiEvidence.WriteAsync("paused_connection_invoice_pdf.json", pdfRequest, null, pdf);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.Equal("%PDF-1.4"u8.ToArray(), await pdf.Content.ReadAsByteArrayAsync(Ct));

        var stamped = await setup.OkAsync(
            HttpMethod.Post, setup.Invoices("/stamp"), evidence: "paused_connection_invoice_stamp.json");
        Assert.Equal(("Stamped", "cufe-1"), (stamped.GetProperty("status").GetString(), stamped.GetProperty("cufe").GetString()));

        var annulled = await setup.OkAsync(
            HttpMethod.Post, setup.Invoices("/annulment"), evidence: "paused_connection_invoice_annulment.json");
        var annulledRow = Assert.Single(annulled.EnumerateArray());
        Assert.Equal(
            ("Annulled", "invoicing.invoice.annulled_by_provider"),
            (annulledRow.GetProperty("status").GetString(), annulledRow.GetProperty("errorCode").GetString()));

        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}/pdf"));
        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}/stamp"));
        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}"));
    }

    [Fact]
    public async Task WithItsConnectionPausedAnInvoiceToConfirmIsResolved()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Siigo.On("/v1/invoices", HttpStatusCode.InternalServerError, "{}");
        await setup.IssueAsync();
        await setup.World.PauseConnectionAsync(setup.World.MainConnection);

        var resolved = await setup.OkAsync(
            HttpMethod.Post, setup.Invoices("/resolve"), new { outcome = "exists", number = "FV-1-124" },
            "paused_connection_invoice_resolve.json");

        Assert.Equal(("Created", "FV-1-124"), (resolved.GetProperty("status").GetString(), resolved.GetProperty("number").GetString()));
    }

    [Fact]
    public async Task WithItsConnectionPausedIssuingIsConnectionUnavailable()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.World.PauseConnectionAsync(setup.World.MainConnection);

        var created = await setup.SendAsync(HttpMethod.Post, setup.Batches(), new { orderIds = new[] { setup.Order.OrderId } });
        Assert.Equal(HttpStatusCode.Accepted, created.Status);
        await setup.DrainAsync();
        var batch = await setup.OkAsync(
            HttpMethod.Get, setup.Batches($"/{created.Body.GetProperty("id").GetGuid()}"),
            evidence: "paused_connection_issue_batch.json");

        var item = Assert.Single(batch.GetProperty("items").EnumerateArray());
        Assert.Equal(
            ("Failed", "invoicing.connection_unavailable"),
            (item.GetProperty("status").GetString(), item.GetProperty("errorCode").GetString()));
        Assert.Equal(JsonValueKind.Null, item.GetProperty("provider").ValueKind);
        Assert.Equal(0, setup.Siigo.CallsTo("/v1/invoices"));
        Assert.DoesNotContain(setup.Siigo.Calls, call => call.Path == "/v1/customers" && call.Method == HttpMethod.Post);
        Assert.Equal(
            0L,
            await InvoicingApiHarness.ScalarAsync<long>(setup.World.ConnectionString, "SELECT count(*) FROM invoicing.invoices"));
    }

    /// <summary>El café facturando con «Siigo principal» ya configurada y un pedido pagado; Siigo contesta la factura <c>FV-1-123</c>, su
    /// PDF, el envío a la DIAN aceptado y la consulta como anulada.</summary>
    private sealed record Setup(InvoicingWorld World, FakeSiigoApi Siigo, PaidOrder Order, HttpClient Client)
        : InvoicingHttpSetup(World, Client, TimeProvider.System, AssertNeutral: null)
    {
        public static async Task<Setup> CreateAsync()
        {
            var siigo = new FakeSiigoApi();
            var world = await InvoicingWorld.CreateAsync(configureServices: services =>
                // El mismo nombre que SiigoApiClient.HttpClientName, que es interno: el cliente real queda, la red es de mentira.
                services.AddHttpClient("siigo").ConfigurePrimaryHttpMessageHandler(siigo.CreateHandler));
            await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
            var order = await world.SeedPaidOrderAsync();
            siigo.AddProduct("p-100", InvoicingOrderSeed.ProductCode, "Aceite esencial Siigo");
            await world.ConfigureSiigoAsync(world.MainConnection, order);
            siigo.OnRequest("/v1/customers", call => call.Method == HttpMethod.Get
                ? FakeSiigoApi.Respond(HttpStatusCode.OK, """{"pagination":{"page":1,"page_size":25,"total_results":0},"results":[]}""")
                : FakeSiigoApi.Respond(HttpStatusCode.Created, """{"id":"c-1","identification":"900555444","active":true}"""));
            siigo.On("/v1/invoices", HttpStatusCode.Created, $$$"""{"id":"{{{SiigoInvoiceId}}}","name":"FV-1-123","total":35700}""");
            siigo.On($"/v1/invoices/{SiigoInvoiceId}/pdf", HttpStatusCode.OK, """{"base64":"JVBERi0xLjQ="}""");
            siigo.On(
                $"/v1/invoices/{SiigoInvoiceId}/stamp", HttpStatusCode.OK, """{"stamp":{"status":"Accepted","cufe":"cufe-1"}}""");
            siigo.On(
                $"/v1/invoices/{SiigoInvoiceId}", HttpStatusCode.OK,
                $$$"""{"id":"{{{SiigoInvoiceId}}}","annulled":true,"stamp":{"status":"Draft"}}""");
            var client = world.ClientWith(InvoicingPermissions.InvoiceIssue, IntegrationsPermissions.ConnectionManage);
            return new Setup(world, siigo, order, client);
        }

        public string Invoices(string tail = "") =>
            $"/api/v1/tenants/{World.TenantId}/orders/{Order.OrderId}/electronic-invoices{tail}";

        /// <summary>Una tanda del pedido por la ruta y una pasada del worker.</summary>
        public async Task IssueAsync()
        {
            var created = await SendAsync(HttpMethod.Post, Batches(), new { orderIds = new[] { Order.OrderId } });
            Assert.Equal(HttpStatusCode.Accepted, created.Status);
            await DrainAsync();
        }
    }
}
