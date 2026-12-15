using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 §3: el purgador de Facturación deja sin filas la asignación del tenant que se elimina y no toca las de otro. La fila
/// no tiene llave foránea hacia Tenancy ni hacia Companies, así que sólo el purgador la limpia.
/// </summary>
public sealed class InvoicingTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoInvoicingRowOfTheTenantAndKeepsTheOther()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        await world.AssignAsync(world.NorthCompany, world.NorthConnection, expectedVersion: 0);
        var witnessId = Guid.CreateVersion7();
        await InvoicingApiHarness.ExecuteAsync(
            world.ConnectionString,
            """
            INSERT INTO invoicing.company_providers (tenant_id, company_id, provider_key, connection_id, version, created_at, updated_at)
            VALUES (@tenant, gen_random_uuid(), 'siigo', gen_random_uuid(), 1, now(), now())
            """,
            ("tenant", witnessId));
        using var scope = world.Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "invoicing");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, witnessId);
        var before = await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, world.TenantId);
        Assert.All(purger.Tables, table => Assert.True(before[table.Table] > 0, $"{table.Table} was not seeded"));
        Assert.Equal(1, witnessBefore["company_providers"]);

        var purged = await purger.PurgeAsync(world.TenantId, Ct);

        Assert.Equal(2, purged);
        Assert.All(await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, world.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, witnessId));
        Assert.Equal(0, await purger.PurgeAsync(world.TenantId, Ct));
    }
}
