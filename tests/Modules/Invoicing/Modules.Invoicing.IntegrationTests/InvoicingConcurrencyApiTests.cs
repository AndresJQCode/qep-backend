using System.Net;
using System.Net.Http.Json;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-3 (spec 2026-12-15): una conexión nunca la tienen dos empresas, ni siquiera cuando dos escrituras llegan a la vez, por la ruta
/// nueva o por la vieja. Lo decide el índice único de <c>invoicing.company_providers</c>, no una lectura previa.
/// </summary>
public sealed class InvoicingConcurrencyApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoCompaniesCannotTakeTheSameConnectionAtOnce()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        // Calentamiento: la primera petición arma el modelo de EF; sin él una de las dos podría llegar tarde y no competir.
        (await world.Client.GetAsync(world.CompaniesRoute, Ct)).EnsureSuccessStatusCode();
        using var gate = new Barrier(2);

        async Task<(HttpStatusCode Status, string? Code)> PutAsync(Guid companyId)
        {
            await Task.Yield();
            gate.SignalAndWait(Ct);
            var (request, response) = await world.PutProviderAsync(companyId, world.MainConnection, "0");
            using (request)
            using (response)
            {
                var code = response.IsSuccessStatusCode
                    ? null
                    : (await InvoicingWorld.ReadAsync(response)).GetProperty("code").GetString();
                return (response.StatusCode, code);
            }
        }

        var results = await Task.WhenAll(PutAsync(world.CafeCompany), PutAsync(world.NorthCompany));

        Assert.Single(results, result => result.Status == HttpStatusCode.OK);
        var loser = Assert.Single(results, result => result.Status != HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, loser.Status);
        Assert.Equal("invoicing.assignment.connection_taken", loser.Code);
        Assert.Equal(
            1L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM invoicing.company_providers WHERE tenant_id = @tenant AND connection_id = @connection",
                ("tenant", world.TenantId),
                ("connection", world.MainConnection)));
        Assert.Equal(
            1L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM siigo.settings WHERE tenant_id = @tenant AND company_id IS NOT NULL",
                ("tenant", world.TenantId)));
        // El espejo de Siigo nombra a la misma empresa que la asignación.
        var holder = await InvoicingApiHarness.ScalarAsync<Guid>(
            world.ConnectionString,
            "SELECT company_id FROM invoicing.company_providers WHERE tenant_id = @tenant AND connection_id = @connection",
            ("tenant", world.TenantId),
            ("connection", world.MainConnection));
        Assert.Equal(holder, await world.SettingsCompanyAsync(world.MainConnection));
    }

    [Fact]
    public async Task TheOldAndTheNewRouteCannotGiveTheSameConnectionToTwoCompanies()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        (await world.Client.GetAsync(world.CompaniesRoute, Ct)).EnsureSuccessStatusCode();
        using var gate = new Barrier(2);

        // La ruta vieja real de Siigo (la que el frontend viejo todavía llama): escribe en la misma asignación por InvoicingAssignments.
        async Task<HttpStatusCode> OldRouteAsync()
        {
            await Task.Yield();
            gate.SignalAndWait(Ct);
            using var request = new HttpRequestMessage(
                HttpMethod.Put, $"/api/v1/tenants/{world.TenantId}/siigo/connections/{world.MainConnection}/company")
            {
                Content = JsonContent.Create(new { companyId = world.NorthCompany }),
            };
            request.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
            using var response = await world.Client.SendAsync(request, Ct);
            return response.StatusCode;
        }

        async Task<HttpStatusCode> NewRouteAsync()
        {
            await Task.Yield();
            gate.SignalAndWait(Ct);
            var (request, response) = await world.PutProviderAsync(world.CafeCompany, world.MainConnection, "0");
            using (request)
            using (response)
            {
                return response.StatusCode;
            }
        }

        var statuses = await Task.WhenAll(NewRouteAsync(), OldRouteAsync());

        Assert.All(statuses, status => Assert.Contains(status, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict, HttpStatusCode.PreconditionFailed }));
        Assert.Contains(HttpStatusCode.OK, statuses);
        // Nunca dos empresas con la conexión, en ninguna de las dos tablas, y las dos tablas dicen lo mismo.
        var holders = await InvoicingApiHarness.ScalarAsync<long>(
            world.ConnectionString,
            "SELECT count(*) FROM invoicing.company_providers WHERE tenant_id = @tenant AND connection_id = @connection",
            ("tenant", world.TenantId),
            ("connection", world.MainConnection));
        Assert.Equal(1L, holders);
        var holder = await InvoicingApiHarness.ScalarAsync<Guid>(
            world.ConnectionString,
            "SELECT company_id FROM invoicing.company_providers WHERE tenant_id = @tenant AND connection_id = @connection",
            ("tenant", world.TenantId),
            ("connection", world.MainConnection));
        Assert.Equal(holder, await world.SettingsCompanyAsync(world.MainConnection));
    }
}
