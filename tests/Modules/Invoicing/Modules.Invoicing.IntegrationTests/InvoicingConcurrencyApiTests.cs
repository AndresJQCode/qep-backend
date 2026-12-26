using System.Net;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-3 (spec 2026-12-15): una conexión nunca la tienen dos empresas, ni siquiera cuando dos escrituras llegan a la vez, y el espejo de
/// Siigo dice lo mismo. Lo decide el índice único de <c>invoicing.company_providers</c>, no una lectura previa.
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
}
