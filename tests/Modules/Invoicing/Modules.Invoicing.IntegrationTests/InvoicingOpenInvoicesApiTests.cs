using System.Net;
using System.Text.Json;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-4 (spec 2026-12-15): soltar una conexión con facturas en envío o por confirmar es 409 con la lista, y no cambia nada: ni la fila
/// de la empresa, ni su versión, ni lo que Siigo espeja.
/// </summary>
public sealed class InvoicingOpenInvoicesApiTests
{
    [Fact]
    public async Task ChangingWithAnInvoiceBeingSentIs409WithTheList()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        var orderId = await world.SeedInvoiceAsync(world.MainConnection, "Pending");

        var (request, response) = await world.PutProviderAsync(world.CafeCompany, world.NorthConnection, "\"1\"");
        using (request)
        using (response)
        {
            await ApiEvidence.WriteAsync(
                "invoicing_company_provider_open_invoices.json", request, new { connectionId = world.NorthConnection }, response);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await InvoicingWorld.ReadAsync(response);
            Assert.Equal("invoicing.assignment.open_invoices", body.GetProperty("code").GetString());
            var open = body.GetProperty("openInvoices");
            Assert.Equal(1, open.GetArrayLength());
            Assert.Equal(orderId, open[0].GetProperty("orderId").GetGuid());
            Assert.True(open[0].TryGetProperty("orderNumber", out _));
            Assert.Equal("Sending", open[0].GetProperty("status").GetString());
        }

        await AssertNothingChangedAsync(world);
    }

    [Fact]
    public async Task RemovingWithAnInvoiceToConfirmIs409()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        await world.SeedInvoiceAsync(world.MainConnection, "Unknown");

        var (request, response) = await world.PutProviderAsync(world.CafeCompany, null, "\"1\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await InvoicingWorld.ReadAsync(response);
            Assert.Equal("invoicing.assignment.open_invoices", body.GetProperty("code").GetString());
            Assert.Equal("ToConfirm", body.GetProperty("openInvoices")[0].GetProperty("status").GetString());
        }

        await AssertNothingChangedAsync(world);
    }

    private static async Task AssertNothingChangedAsync(InvoicingWorld world)
    {
        Assert.Equal(
            1L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString,
                "SELECT version FROM invoicing.company_providers WHERE tenant_id = @tenant AND company_id = @company",
                ("tenant", world.TenantId),
                ("company", world.CafeCompany)));
        Assert.Equal(
            world.MainConnection,
            await InvoicingApiHarness.ScalarAsync<Guid>(
                world.ConnectionString,
                "SELECT connection_id FROM invoicing.company_providers WHERE tenant_id = @tenant AND company_id = @company",
                ("tenant", world.TenantId),
                ("company", world.CafeCompany)));
        Assert.Equal(world.CafeCompany, await world.SettingsCompanyAsync(world.MainConnection));
        Assert.Null(await world.SettingsCompanyAsync(world.NorthConnection));
        Assert.Equal(
            JsonValueKind.Object,
            (await InvoicingWorld.ReadAsync(await world.Client.GetAsync(world.CompaniesRoute, TestContext.Current.CancellationToken)))
                .GetProperty("companies")[0].GetProperty("connection").ValueKind);
    }
}
