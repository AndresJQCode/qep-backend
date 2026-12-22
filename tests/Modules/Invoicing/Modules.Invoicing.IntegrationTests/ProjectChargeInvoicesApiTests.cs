using System.Net;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-1 y CA-3 (spec 2026-12-22 facturas de cobros de proyecto): con una factura de un Cobro sembrada, sin pedido, las listas, el worker de
/// las tandas y los avisos de facturas responden sin fallar, y lo de los pedidos sale igual. Ninguna ruta crea todavía esa factura.
/// </summary>
public sealed class ProjectChargeInvoicesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheStoredInvoiceIsReadWithItsCharge()
    {
        await using var setup = await Setup.CreateAsync();
        var charge = await setup.SeedChargeInvoiceAsync("Pending");
        await using var scope = setup.World.Factory.Services.CreateAsyncScope();

        var rows = await scope.ServiceProvider.GetRequiredService<IInvoiceRepository>()
            .ListOpenByConnectionAsync(setup.World.TenantId, setup.Provider.ConnectionId, Ct);

        var row = Assert.Single(rows);
        Assert.Equal(charge, row.ProjectChargeId);
        Assert.Null(row.OrderId);
        Assert.Equal(InvoiceKind.ProjectCharge, row.Kind);
    }

    [Fact]
    public async Task TheOrderInvoicesAndBatchesReadTheSameWithAProjectChargeInvoice()
    {
        await using var setup = await Setup.CreateAsync();
        var batchId = await setup.IssueAsync();
        string[] routes = [setup.Invoices, setup.Batches(), setup.Batches($"/{batchId}")];
        var before = await setup.ReadAllAsync(routes);

        await setup.SeedChargeInvoiceAsync("Created");

        Assert.Equal(before, await setup.ReadAllAsync(routes));
    }

    [Fact]
    public async Task TheWorkerInvoicesABatchNextToAnOpenProjectChargeInvoice()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.SeedChargeInvoiceAsync("Pending");
        var chargeRow = await setup.ChargeRowAsync();

        var batchId = await setup.IssueAsync();

        var batch = await setup.OkAsync(HttpMethod.Get, setup.Batches($"/{batchId}"));
        Assert.Equal("Finished", batch.GetProperty("status").GetString());
        Assert.Equal("Invoiced", Assert.Single(batch.GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        Assert.Equal(chargeRow, await setup.ChargeRowAsync());
    }

    [Fact]
    public async Task ChangingTheProviderWithAnOpenProjectChargeInvoiceIs409()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.SeedChargeInvoiceAsync("Pending");

        var (request, response) = await setup.World.PutProviderAsync(setup.World.CafeCompany, null, "\"1\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await InvoicingWorld.ReadAsync(response);
            Assert.Equal("invoicing.assignment.open_invoices", body.GetProperty("code").GetString());
            var open = Assert.Single(body.GetProperty("openInvoices").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, open.GetProperty("orderId").ValueKind);
            Assert.Equal(JsonValueKind.Null, open.GetProperty("orderNumber").ValueKind);
            Assert.Equal("Sending", open.GetProperty("status").GetString());
        }

        Assert.Equal(
            setup.Provider.ConnectionId,
            await InvoicingApiHarness.ScalarAsync<Guid>(
                setup.World.ConnectionString, "SELECT connection_id FROM invoicing.company_providers WHERE version = 1"));
    }

    [Fact]
    public async Task AConnectionWithAProjectChargeInvoiceIsNotDeleted()
    {
        // Con una conexión de Siigo: la del proveedor ficticio es de «API externa», que Integrations no muestra sin su módulo.
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        await world.SeedProjectChargeInvoiceAsync(world.MainConnection, "Created");

        var deleted = await world.DeleteConnectionAsync(world.MainConnection);

        Assert.Equal(HttpStatusCode.Conflict, deleted.Status);
        Assert.Equal("integrations.connection.has_invoices", deleted.Body.GetProperty("code").GetString());
    }

    /// <summary>El proveedor ficticio registrado, el café asignado a su conexión, un pedido pagado y un cliente con
    /// <c>invoicing.invoice.issue</c>.</summary>
    private sealed record Setup(InvoicingWorld World, FakeInvoicingProvider Provider, PaidOrder Order, ShiftedTime Time, HttpClient Client)
        : InvoicingHttpSetup(World, Client, Time, AssertNeutral: null)
    {
        public static async Task<Setup> CreateAsync()
        {
            var provider = new FakeInvoicingProvider();
            var time = new ShiftedTime();
            var world = await InvoicingWorld.CreateAsync(withConnections: false, configureServices: services =>
            {
                services.AddSingleton<IInvoicingProvider>(provider);
                services.Replace(ServiceDescriptor.Singleton<IClock>(time));
            });
            await world.AssignAsync(world.CafeCompany, provider.ConnectionId, expectedVersion: 0);
            var order = await world.SeedPaidOrderAsync();
            return new Setup(world, provider, order, time, world.ClientWith(InvoicingPermissions.InvoiceIssue));
        }

        public string Invoices => $"/api/v1/tenants/{World.TenantId}/orders/{Order.OrderId}/electronic-invoices";

        public Task<Guid> SeedChargeInvoiceAsync(string status) =>
            World.SeedProjectChargeInvoiceAsync(Provider.ConnectionId, status, FakeInvoicingProvider.ProviderKey);

        /// <summary>Una tanda del pedido por la ruta y una pasada del worker.</summary>
        public async Task<Guid> IssueAsync()
        {
            var created = await SendAsync(HttpMethod.Post, Batches(), new { orderIds = new[] { Order.OrderId } });
            Assert.Equal(HttpStatusCode.Accepted, created.Status);
            await DrainAsync();
            return created.Body.GetProperty("id").GetGuid();
        }

        public async Task<List<string>> ReadAllAsync(IEnumerable<string> routes)
        {
            var bodies = new List<string>();
            foreach (var route in routes)
            {
                bodies.Add((await OkAsync(HttpMethod.Get, route)).GetRawText());
            }

            return bodies;
        }

        public Task<string?> ChargeRowAsync() =>
            InvoicingApiHarness.ScalarAsync<string?>(
                World.ConnectionString, "SELECT row_to_json(i)::text FROM invoicing.invoices i WHERE project_charge_id IS NOT NULL");
    }
}
