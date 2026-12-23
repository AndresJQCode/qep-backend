using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.IntegrationTests;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-4 (spec 2026-12-15 facturas y tandas): la factura se emitió con Siigo y la empresa pasó después a otro proveedor; todo lo que vuelve a
/// hablar de esa factura sigue yendo a Siigo, y sólo una factura nueva usa el proveedor vigente.
/// </summary>
public sealed class InvoiceProviderPinningTests
{
    private const string SiigoInvoiceId = "d1b6c0a2-77aa-4e5f-9a0c-0a1b2c3d4e5f";

    [Fact]
    public async Task StampPdfAndAnnulmentUseTheRowsProviderAfterTheCompanyMoves()
    {
        await using var setup = await Setup.CreateAsync();
        var (world, siigo, order) = (setup.World, setup.Siigo, setup.Order);
        var row = Assert.Single(await setup.InvoicesAsync());

        var pdf = await world.QueryAsync(new GetInvoicePdfQuery(world.TenantId, order.OrderId, row.Id));
        var stamped = await world.SendAsync(new StampInvoiceCommand(world.TenantId, order.OrderId, null));
        siigo.On(
            $"/v1/invoices/{SiigoInvoiceId}",
            HttpStatusCode.OK,
            $$$"""{"id":"{{{SiigoInvoiceId}}}","annulled":true,"stamp":{"status":"Draft"}}""");
        var annulled = await world.SendAsync(new ConfirmInvoiceAnnulmentCommand(world.TenantId, order.OrderId));

        // Siigo contestó las tres: con la conexión de la fila, porque la del proveedor vigente no es una conexión suya.
        Assert.Equal("%PDF-1.4"u8.ToArray(), pdf.Content);
        Assert.Equal("Stamped", stamped.Status);
        Assert.Equal("Annulled", Assert.Single(annulled).Status);
        Assert.Equal(1, siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}/pdf"));
        Assert.Equal(1, siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}/stamp"));
        Assert.Equal(1, siigo.CallsTo($"/v1/invoices/{SiigoInvoiceId}"));
        Assert.Empty(setup.Fake.Consulted);
    }

    [Fact]
    public async Task ANewInvoiceAfterTheMoveGoesToTheNewProvider()
    {
        await using var setup = await Setup.CreateAsync();
        var (world, siigo, order) = (setup.World, setup.Siigo, setup.Order);
        siigo.On(
            $"/v1/invoices/{SiigoInvoiceId}",
            HttpStatusCode.OK,
            $$$"""{"id":"{{{SiigoInvoiceId}}}","annulled":true,"stamp":{"status":"Draft"}}""");
        await world.SendAsync(new ConfirmInvoiceAnnulmentCommand(world.TenantId, order.OrderId));

        var batch = await world.RunBatchOfOneAsync(order.OrderId);

        Assert.Equal("FAKE-1", Assert.Single(batch.Items).InvoiceNumber);
        Assert.Equal(
            "fake|" + setup.Fake.ConnectionId,
            await InvoicingApiHarness.ScalarAsync<string>(
                world.ConnectionString, "SELECT provider_key || '|' || connection_id FROM invoicing.invoices WHERE status = 'Created'"));
        Assert.Single(setup.Fake.Sent);
    }

    /// <summary>Una factura creada con Siigo (conexión «Siigo principal») y, después, la empresa pasada al proveedor de pruebas por su
    /// ruta.</summary>
    private sealed record Setup(InvoicingWorld World, FakeSiigoApi Siigo, FakeInvoicingProvider Fake, PaidOrder Order) : IAsyncDisposable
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
                $"/v1/invoices/{SiigoInvoiceId}/stamp", HttpStatusCode.OK, """{"stamp":{"status":"Accepted","cufe":"cufe-1"}}""");
            await world.RunBatchOfOneAsync(order.OrderId);

            await world.AssignAsync(world.CafeCompany, fake.ConnectionId, expectedVersion: 1);
            return new Setup(world, siigo, fake, order);
        }

        public Task<IReadOnlyList<InvoiceDto>> InvoicesAsync() =>
            World.QueryAsync(new GetInvoicesQuery(World.TenantId, Order.OrderId));

        public ValueTask DisposeAsync() => World.DisposeAsync();
    }
}
