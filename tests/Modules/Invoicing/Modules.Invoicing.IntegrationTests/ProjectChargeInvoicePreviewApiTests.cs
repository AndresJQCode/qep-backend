using System.Net;
using System.Text.Json;
using Modules.Invoicing.Application;
using Modules.Projects.Application;
using Modules.Siigo.IntegrationTests;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>Spec 2026-12-23 (tarjeta 676): <c>GET …/electronic-invoice/availability</c> y <c>…/preview</c> de un cobro de proyecto, contra
/// Postgres y con Siigo simulado. Las cifras son las de la mesa 16, hechas a mano.</summary>
public sealed class ProjectChargeInvoicePreviewApiTests
{
    private static readonly string[] Both = [InvoicingPermissions.InvoiceIssue, ProjectsPermissions.BillingManage];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Route(Guid tenantId, ProjectChargeSeed seed, string last) =>
        $"/api/v1/tenants/{tenantId}/projects/{seed.ProjectId}/charges/{seed.ChargeId}/electronic-invoice/{last}";

    private static Task<InvoicingWorld> WorldAsync(FakeSiigoApi siigo) =>
        InvoicingWorld.CreateAsync(configureServices: services => InvoicingWorld.UseSimulatedSiigo(services, siigo));

    private static async Task<JsonElement> GetAsync(HttpClient client, string route)
    {
        using var response = await client.GetAsync(route, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string[] CodesOf(JsonElement body) =>
        [.. body.GetProperty("missing").EnumerateArray().Select(item => item.GetProperty("code").GetString()!)];

    private static decimal Number(JsonElement element, string property) => element.GetProperty(property).GetDecimal();

    [Fact]
    public async Task AReadyChargeIsPreviewedToTheCent()
    {
        var siigo = new FakeSiigoApi();
        await using var world = await WorldAsync(siigo);
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        var seed = await world.SeedProjectChargeAsync();
        await world.ConfigureSiigoForChargeAsync(seed);
        using var client = world.ClientWith(Both);

        var availability = await GetAsync(client, Route(world.TenantId, seed, "availability"));
        var preview = await GetAsync(client, Route(world.TenantId, seed, "preview"));

        Assert.Empty(CodesOf(availability));
        Assert.True(availability.GetProperty("available").GetBoolean());
        Assert.Equal("Café La Montaña SAS", availability.GetProperty("companyName").GetString());
        Assert.Equal("siigo", availability.GetProperty("provider").GetProperty("key").GetString());
        Assert.Empty(CodesOf(preview));
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("totalsMismatch").ValueKind);
        var draft = preview.GetProperty("draft");
        Assert.Equal("ProjectCharge", draft.GetProperty("kind").GetString());
        Assert.Equal("COP", draft.GetProperty("currency").GetString());
        Assert.Equal(
            (1_760_000m, 27_866.67m, 1_787_866.67m, 193_600m, 1_594_266.67m),
            (Number(draft, "subtotal"), Number(draft, "taxAmount"), Number(draft, "total"), Number(draft, "withholdingAmount"),
                Number(draft, "netTotal")));
        Assert.Equal(
            [("Horas trabajadas (Desarrollo)", 146_666.67m, 27_866.67m), ("Horas trabajadas (Capacitación)", 1_613_333.33m, 0m)],
            draft.GetProperty("lines").EnumerateArray()
                .Select(line => (line.GetProperty("description").GetString()!, Number(line, "base"), Number(line, "taxAmount"))));
        var withholding = Assert.Single(draft.GetProperty("withholdings").EnumerateArray());
        Assert.Equal((11m, 193_600m), (Number(withholding, "percentage"), Number(withholding, "amount")));
        var payment = Assert.Single(draft.GetProperty("payments").EnumerateArray());
        Assert.Equal(("5101", 1_594_266.67m), (payment.GetProperty("providerPaymentTypeId").GetString(), Number(payment, "value")));
        Assert.Equal(
            "Cobro 1. Orden de compra OC-2026-311. Horas trabajadas. Proyecto Portal de clientes.",
            draft.GetProperty("observations").GetString());
    }

    [Fact]
    public async Task WhatIsMissingComesInOneList()
    {
        var siigo = new FakeSiigoApi();
        await using var world = await WorldAsync(siigo);
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        var seed = await world.SeedProjectChargeAsync(
            new ProjectChargeSeedOptions(PreInvoiceRequired: true, WithPurchaseOrder: false));
        await world.ConfigureSiigoForChargeAsync(seed, linkTraining: false);
        await InvoicingApiHarness.ExecuteAsync(
            world.ConnectionString,
            "UPDATE customers.customers SET identification_number = ' ' WHERE id = @id",
            ("id", seed.CustomerId));
        await world.PauseConnectionAsync(world.MainConnection);
        using var client = world.ClientWith(Both);
        string[] expected =
        [
            "projects.charge.pre_invoice_not_accepted",
            "projects.charge.purchase_order_required",
            "customer_identification_missing",
            "variant_unlinked",
            "invoicing.connection_unavailable",
        ];

        var availability = await GetAsync(client, Route(world.TenantId, seed, "availability"));
        var preview = await GetAsync(client, Route(world.TenantId, seed, "preview"));

        Assert.False(availability.GetProperty("available").GetBoolean());
        Assert.Equal(expected, CodesOf(availability));
        Assert.Equal(expected, CodesOf(preview));
        Assert.Equal(
            seed.TrainingVariant.ToString(),
            availability.GetProperty("missing")[3].GetProperty("reference").GetString());
    }

    [Fact]
    public async Task WithOnlyOneOfTheTwoPermissionsItIs403()
    {
        var siigo = new FakeSiigoApi();
        await using var world = await WorldAsync(siigo);
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        var seed = await world.SeedProjectChargeAsync();
        using var onlyInvoicing = world.ClientWith(InvoicingPermissions.InvoiceIssue);
        using var onlyProjects = world.ClientWith(ProjectsPermissions.BillingManage);
        // Otra empresa, con los dos permisos, apuntando a la ruta de ésta.
        using var outsider = InvoicingApiHarness.CreateClient(world.Factory, Guid.CreateVersion7(), Guid.CreateVersion7(), Both);
        using var both = world.ClientWith(Both);

        foreach (var last in new[] { "availability", "preview" })
        {
            var route = Route(world.TenantId, seed, last);
            foreach (var client in new[] { onlyInvoicing, onlyProjects, outsider })
            {
                using var response = await client.GetAsync(route, Ct);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }
        }

        await InvoicingApiHarness.ExecuteAsync(
            world.ConnectionString,
            """
            UPDATE tenancy.tenant_modules SET status = 'inactive', status_changed_at = now()
            WHERE tenant_id = @tenant AND module_key IN ('invoicing', 'siigo')
            """,
            ("tenant", world.TenantId));
        foreach (var last in new[] { "availability", "preview" })
        {
            using var response = await both.GetAsync(Route(world.TenantId, seed, last), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task AskingCreatesNothing()
    {
        var siigo = new FakeSiigoApi();
        await using var world = await WorldAsync(siigo);
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        var seed = await world.SeedProjectChargeAsync();
        await world.ConfigureSiigoForChargeAsync(seed);
        // Con una ciudad del exterior sin vincular, que la vista previa de un pedido anotaría en la bandeja del operador.
        await InvoicingApiHarness.ExecuteAsync(
            world.ConnectionString,
            "UPDATE customers.customers SET country = 'US', city_id = NULL, city_name = 'Miamy' WHERE id = @id",
            ("id", seed.CustomerId));
        using var client = world.ClientWith(Both);
        var before = await CountsAsync(world);

        await GetAsync(client, Route(world.TenantId, seed, "availability"));
        var preview = await GetAsync(client, Route(world.TenantId, seed, "preview"));

        Assert.Equal(["customer_city_unlinked"], CodesOf(preview));
        Assert.Empty(siigo.Calls);
        Assert.Equal(before, await CountsAsync(world));
    }

    private static async Task<(long Invoices, long Failures, long Cities, long Audit)> CountsAsync(InvoicingWorld world) =>
        (
            await CountAsync(world, "SELECT count(*) FROM invoicing.invoices"),
            await CountAsync(world, "SELECT count(*) FROM invoicing.call_failures"),
            await CountAsync(world, "SELECT count(*) FROM geography.unresolved_cities"),
            await CountAsync(world, "SELECT count(*) FROM audit.entries"));

    private static Task<long> CountAsync(InvoicingWorld world, string sql) =>
        InvoicingApiHarness.ScalarAsync<long>(world.ConnectionString, sql);
}
