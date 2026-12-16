using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.IntegrationTests;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-1 (spec 2026-12-15 cambiar de proveedor): la empresa pasa de Siigo a otro proveedor. La factura vieja conserva su estado, su PDF y su
/// «ya la anulé», que siguen yendo a Siigo, y las nuevas salen por el nuevo. Por HTTP, con Siigo simulado en la red.
/// </summary>
public sealed class ProviderSwitchApiTests
{
    private const string SiigoInvoiceId = "d1b6c0a2-77aa-4e5f-9a0c-0a1b2c3d4e5f";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnOldInvoiceKeepsItsStatusPdfAndAnnulmentAfterTheCompanyMovesToAnotherProvider()
    {
        await using var setup = await Setup.CreateAsync();

        var list = await setup.OkAsync(HttpMethod.Get, setup.Invoices(), evidence: "provider_switch_old_invoice_list.json");

        var row = Assert.Single(list.EnumerateArray());
        Assert.Equal(("Created", "FV-1-123"), (row.GetProperty("status").GetString(), row.GetProperty("number").GetString()));
        var provider = row.GetProperty("provider");
        Assert.Equal(("siigo", "Siigo"), (provider.GetProperty("key").GetString(), provider.GetProperty("name").GetString()));

        using var pdfRequest = new HttpRequestMessage(HttpMethod.Get, setup.Invoices($"/{row.GetProperty("id").GetGuid()}/pdf"));
        using var pdf = await setup.Client.SendAsync(pdfRequest, Ct);
        await ApiEvidence.WriteAsync("provider_switch_old_invoice_pdf.json", pdfRequest, null, pdf);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("%PDF-1.4"u8.ToArray(), await pdf.Content.ReadAsByteArrayAsync(Ct));

        var annulled = await setup.OkAsync(
            HttpMethod.Post, setup.Invoices("/annulment"), evidence: "provider_switch_old_invoice_annulment.json");
        var annulledRow = Assert.Single(annulled.EnumerateArray());
        Assert.Equal(
            ("Annulled", "invoicing.invoice.annulled_by_provider"),
            (annulledRow.GetProperty("status").GetString(), annulledRow.GetProperty("errorCode").GetString()));

        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}/pdf"));
        Assert.Equal(1, setup.Siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}"));
        Assert.Empty(setup.Fake.Consulted);
    }

    [Fact]
    public async Task ANewInvoiceAfterTheMoveGoesOutThroughTheNewProvider()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.OkAsync(HttpMethod.Post, setup.Invoices("/annulment"));

        var created = await setup.SendAsync(HttpMethod.Post, setup.Batches(), new { orderIds = new[] { setup.Order.OrderId } });
        Assert.Equal(HttpStatusCode.Accepted, created.Status);
        await setup.DrainAsync();
        var batch = await setup.OkAsync(
            HttpMethod.Get, setup.Batches($"/{created.Body.GetProperty("id").GetGuid()}"),
            evidence: "provider_switch_new_invoice_batch.json");

        var item = Assert.Single(batch.GetProperty("items").EnumerateArray());
        Assert.Equal(
            ("Invoiced", "FAKE-1"),
            (item.GetProperty("status").GetString(), item.GetProperty("invoiceNumber").GetString()));
        var provider = item.GetProperty("provider");
        Assert.Equal(
            ("fake", "Proveedor de pruebas"),
            (provider.GetProperty("key").GetString(), provider.GetProperty("name").GetString()));
        Assert.Single(setup.Fake.Sent);
        Assert.Equal(1, setup.Siigo.CallsTo("/v1/invoices"));
    }

    /// <summary>Una factura de Siigo («Siigo principal») emitida por una tanda de uno y, después, la empresa pasada al proveedor de pruebas
    /// por su ruta.</summary>
    private sealed record Setup(InvoicingWorld World, FakeSiigoApi Siigo, FakeInvoicingProvider Fake, PaidOrder Order, HttpClient Client)
        : InvoicingHttpSetup(World, Client, TimeProvider.System, AssertNeutral: null)
    {
        public static async Task<Setup> CreateAsync()
        {
            var siigo = new FakeSiigoApi();
            var fake = new FakeInvoicingProvider();
            var world = await InvoicingWorld.CreateAsync(configureServices: services =>
            {
                services.AddSingleton<IInvoicingProvider>(fake);
                // El mismo nombre que SiigoApiClient.HttpClientName, que es interno: el cliente real queda, la red es de mentira.
                services.AddHttpClient("siigo").ConfigurePrimaryHttpMessageHandler(siigo.CreateHandler);
            });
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
                $"/v1/invoices/{SiigoInvoiceId}", HttpStatusCode.OK,
                $$$"""{"id":"{{{SiigoInvoiceId}}}","annulled":true,"stamp":{"status":"Draft"}}""");
            var client = world.ClientWith(InvoicingPermissions.InvoiceIssue, InvoicingPermissions.SettingsManage);
            var setup = new Setup(world, siigo, fake, order, client);

            var created = await setup.SendAsync(HttpMethod.Post, setup.Batches(), new { orderIds = new[] { order.OrderId } });
            Assert.Equal(HttpStatusCode.Accepted, created.Status);
            await setup.DrainAsync();
            var (request, response) = await world.PutProviderAsync(world.CafeCompany, fake.ConnectionId, "\"1\"", client);
            using (request)
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            return setup;
        }

        public string Invoices(string tail = "") =>
            $"/api/v1/tenants/{World.TenantId}/orders/{Order.OrderId}/electronic-invoices{tail}";
    }
}
