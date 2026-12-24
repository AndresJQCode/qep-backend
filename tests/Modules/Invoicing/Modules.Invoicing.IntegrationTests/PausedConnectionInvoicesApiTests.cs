using System.Net;
using System.Text.Json;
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

        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{InvoicingWorld.SiigoInvoiceId}/pdf"));
        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{InvoicingWorld.SiigoInvoiceId}/stamp"));
        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{InvoicingWorld.SiigoInvoiceId}"));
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
            var world = await InvoicingWorld.CreateAsync(
                configureServices: services => InvoicingWorld.UseSimulatedSiigo(services, siigo));
            var order = await world.PrepareSiigoIssueAsync(siigo);
            InvoicingWorld.AnswerSiigoIssuedInvoice(siigo);
            siigo.On(
                $"/v1/invoices/{InvoicingWorld.SiigoInvoiceId}/stamp", HttpStatusCode.OK, """{"stamp":{"status":"Accepted","cufe":"cufe-1"}}""");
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
