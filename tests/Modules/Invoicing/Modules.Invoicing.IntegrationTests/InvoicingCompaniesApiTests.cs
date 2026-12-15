using System.Net;
using System.Text.Json;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 §2 y §6, tarea 2.2: <c>GET /invoicing/companies</c>, <c>GET …/{companyId}/options</c> y <c>PUT …/{companyId}/provider</c>
/// contra Postgres de verdad. Datos de seed con nombres inventados («Café La Montaña SAS», «Distribuidora Norte SAS», «Siigo principal»,
/// «Siigo norte»); la evidencia queda en <c>TestResults/evidencia</c>.
/// </summary>
public sealed class InvoicingCompaniesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListShowsEachCompanyWithItsProviderAndStatus()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);

        using var request = new HttpRequestMessage(HttpMethod.Get, world.CompaniesRoute);
        using var response = await world.Client.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("invoicing_companies_list.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await InvoicingWorld.ReadAsync(response);
        Assert.True(body.GetProperty("hasConnections").GetBoolean());
        var companies = body.GetProperty("companies").EnumerateArray().ToList();
        Assert.Equal(["Café La Montaña SAS", "Distribuidora Norte SAS"], companies.Select(company => company.GetProperty("name").GetString()));

        var cafe = companies[0];
        Assert.Equal(world.CafeCompany, cafe.GetProperty("companyId").GetGuid());
        Assert.Equal("900123456", cafe.GetProperty("taxId").GetString());
        Assert.True(cafe.GetProperty("version").GetInt64() >= 1);
        Assert.Equal("siigo", cafe.GetProperty("provider").GetProperty("key").GetString());
        Assert.Equal("Siigo", cafe.GetProperty("provider").GetProperty("name").GetString());
        Assert.Equal(world.MainConnection, cafe.GetProperty("connection").GetProperty("id").GetGuid());
        Assert.Equal("Siigo principal", cafe.GetProperty("connection").GetProperty("name").GetString());
        Assert.Equal("Incomplete", cafe.GetProperty("status").GetString());
        var missing = cafe.GetProperty("missingSteps").EnumerateArray().Select(step => step.GetString()).ToList();
        Assert.Contains("Taxes", missing);
        Assert.Contains("Payments", missing);
        Assert.Contains("Sellers", missing);
        Assert.DoesNotContain("Company", missing);
        Assert.DoesNotContain("Products", missing);

        var distributor = companies[1];
        Assert.Equal(JsonValueKind.Null, distributor.GetProperty("provider").ValueKind);
        Assert.Equal(JsonValueKind.Null, distributor.GetProperty("connection").ValueKind);
        Assert.Equal(0, distributor.GetProperty("version").GetInt64());
        Assert.Equal("NotInvoicing", distributor.GetProperty("status").GetString());
        Assert.Empty(distributor.GetProperty("missingSteps").EnumerateArray());
    }

    [Fact]
    public async Task WithoutConnectionsHasConnectionsIsFalse()
    {
        await using var world = await InvoicingWorld.CreateAsync(withConnections: false);

        using var response = await world.Client.GetAsync(world.CompaniesRoute, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await InvoicingWorld.ReadAsync(response);
        Assert.False(body.GetProperty("hasConnections").GetBoolean());
        Assert.Equal(2, body.GetProperty("companies").GetArrayLength());
    }

    [Fact]
    public async Task OptionsOfferFreeConnectionsAndTheOwnOne()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{world.CompaniesRoute}/{world.NorthCompany}/options");
        using var forTheOther = await world.Client.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("invoicing_company_options.json", request, null, forTheOther);
        using var forTheOwner = await world.Client.GetAsync($"{world.CompaniesRoute}/{world.CafeCompany}/options", Ct);

        Assert.Equal(HttpStatusCode.OK, forTheOther.StatusCode);
        var forTheOtherBody = await InvoicingWorld.ReadAsync(forTheOther);
        Assert.Equal(["Siigo norte"], ConnectionNames(forTheOtherBody));
        Assert.Equal(["Siigo norte", "Siigo principal"], ConnectionNames(await InvoicingWorld.ReadAsync(forTheOwner)).Order());
        var provider = forTheOtherBody.GetProperty("providers")[0];
        Assert.Equal("siigo", provider.GetProperty("key").GetString());
        Assert.Equal("Siigo", provider.GetProperty("name").GetString());
    }

    [Fact]
    public async Task PutAssignsAndReturnsTheRow()
    {
        await using var world = await InvoicingWorld.CreateAsync();

        var (request, response) = await world.PutProviderAsync(world.CafeCompany, world.NorthConnection, "0");
        using (request)
        using (response)
        {
            await ApiEvidence.WriteAsync(
                "invoicing_company_provider_put.json", request, new { connectionId = world.NorthConnection }, response);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
            var body = await InvoicingWorld.ReadAsync(response);
            Assert.Equal(world.CafeCompany, body.GetProperty("companyId").GetGuid());
            Assert.Equal(1, body.GetProperty("version").GetInt64());
            Assert.Equal("siigo", body.GetProperty("provider").GetProperty("key").GetString());
            Assert.Equal(world.NorthConnection, body.GetProperty("connection").GetProperty("id").GetGuid());
            Assert.Equal("Siigo norte", body.GetProperty("connection").GetProperty("name").GetString());
            Assert.Equal("Incomplete", body.GetProperty("status").GetString());
        }

        // El espejo que la emisión todavía lee, y la auditoría atómica de la asignación.
        Assert.Equal(world.CafeCompany, await world.SettingsCompanyAsync(world.NorthConnection));
        Assert.Equal(
            1L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM audit.entries WHERE tenant_id = @tenant AND action = 'invoicing.assignment.changed' AND resource_id = @company",
                ("tenant", world.TenantId),
                ("company", world.CafeCompany.ToString())));
    }

    [Fact]
    public async Task PutNullRemovesTheProvider()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        Assert.Equal(world.CafeCompany, await world.SettingsCompanyAsync(world.MainConnection));

        var (request, response) = await world.PutProviderAsync(world.CafeCompany, null, "\"1\"");
        using (request)
        using (response)
        {
            await ApiEvidence.WriteAsync(
                "invoicing_company_provider_removed.json", request, new { connectionId = (Guid?)null }, response);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await InvoicingWorld.ReadAsync(response);
            Assert.Equal("NotInvoicing", body.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("provider").ValueKind);
            Assert.Equal(JsonValueKind.Null, body.GetProperty("connection").ValueKind);
            Assert.Equal(2, body.GetProperty("version").GetInt64());
        }

        Assert.Null(await world.SettingsCompanyAsync(world.MainConnection));
    }

    [Fact]
    public async Task ATakenConnectionIs409()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);

        var (request, response) = await world.PutProviderAsync(world.NorthCompany, world.MainConnection, "0");
        using (request)
        using (response)
        {
            await ApiEvidence.WriteAsync(
                "invoicing_company_provider_connection_taken.json", request, new { connectionId = world.MainConnection }, response);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("invoicing.assignment.connection_taken", (await InvoicingWorld.ReadAsync(response)).GetProperty("code").GetString());
        }

        Assert.Equal(world.CafeCompany, await world.SettingsCompanyAsync(world.MainConnection));
    }

    [Fact]
    public async Task AnUnknownConnectionIs422OnConnectionId()
    {
        await using var world = await InvoicingWorld.CreateAsync();

        var (request, response) = await world.PutProviderAsync(world.CafeCompany, Guid.CreateVersion7(), "0");
        using (request)
        using (response)
        {
            await ApiEvidence.WriteAsync("invoicing_company_provider_connection_invalid.json", request, null, response);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await InvoicingWorld.ReadAsync(response);
            Assert.Equal("invoicing.assignment.connection_invalid", body.GetProperty("code").GetString());
            Assert.True(body.GetProperty("errors").TryGetProperty("connectionId", out _));
        }
    }

    [Fact]
    public async Task AStaleIfMatchIs412()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);

        var (request, response) = await world.PutProviderAsync(world.CafeCompany, world.NorthConnection, "\"0\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
            Assert.Equal("concurrency.conflict", (await InvoicingWorld.ReadAsync(response)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task WithoutIfMatchIs428()
    {
        await using var world = await InvoicingWorld.CreateAsync();

        var (request, response) = await world.PutProviderAsync(world.CafeCompany, world.MainConnection, ifMatch: null);
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
            Assert.Equal("precondition.if_match_required", (await InvoicingWorld.ReadAsync(response)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task ACompanyOfAnotherTenantIs403()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        var elsewhere = Guid.CreateVersion7();

        var (request, response) = await world.PutProviderAsync(elsewhere, world.MainConnection, "0");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", (await InvoicingWorld.ReadAsync(response)).GetProperty("code").GetString());
        }

        using var options = await world.Client.GetAsync($"{world.CompaniesRoute}/{elsewhere}/options", Ct);
        using var otherTenant = await world.Client.GetAsync($"/api/v1/tenants/{Guid.CreateVersion7()}/invoicing/companies", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, options.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Null(await world.SettingsCompanyAsync(world.MainConnection));
    }

    [Fact]
    public async Task WithTheModuleOffIs403ModuleNotEnabled()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await InvoicingApiHarness.ExecuteAsync(
            world.ConnectionString, "UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE module_key = 'invoicing'");

        using var list = await world.Client.GetAsync(world.CompaniesRoute, Ct);
        var (request, put) = await world.PutProviderAsync(world.CafeCompany, world.MainConnection, "0");
        using (request)
        using (put)
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        }

        Assert.Null(await world.SettingsCompanyAsync(world.MainConnection));
    }

    private static IEnumerable<string?> ConnectionNames(JsonElement options) =>
        options.GetProperty("providers").EnumerateArray()
            .SelectMany(provider => provider.GetProperty("connections").EnumerateArray())
            .Select(connection => connection.GetProperty("name").GetString());
}
