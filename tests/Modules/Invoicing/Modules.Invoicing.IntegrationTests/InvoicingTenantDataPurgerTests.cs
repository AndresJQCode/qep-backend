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
        await world.SeedInvoiceAsync(world.MainConnection, "Pending");
        await SeedBatchAsync(world, world.TenantId);
        var witnessId = Guid.CreateVersion7();
        await SeedCallFailureAsync(world, world.TenantId);
        await SeedCallFailureAsync(world, witnessId);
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
        Assert.Equal(1, witnessBefore["call_failures"]);

        var purged = await purger.PurgeAsync(world.TenantId, Ct);

        // Dos asignaciones, una factura, una tanda y una llamada fallida; el ítem sale en cascada y no cuenta.
        Assert.Equal(5, purged);
        Assert.All(await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, world.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, witnessId));
        Assert.Equal(0, await purger.PurgeAsync(world.TenantId, Ct));
    }

    /// <summary>CA-5: la eliminación de la empresa borra directo, sin la guarda de facturas del <c>DELETE</c> de una conexión.</summary>
    [Fact]
    public async Task TheIntegrationsPurgeDeletesConnectionsThatHaveInvoices()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        await world.SeedInvoiceAsync(world.MainConnection, "Created");
        var witness = await InvoicingApiHarness.RegisterTenantAsync(world.Factory);
        await InvoicingApiHarness.EnableModulesAsync(world.ConnectionString, witness.TenantId);
        await InvoicingApiHarness.LinkSiigoConnectionAsync(world.Factory, witness.TenantId, "Siigo principal");
        using var scope = world.Factory.Services.CreateScope();
        var purgers = scope.ServiceProvider.GetServices<ITenantDataPurger>().ToList();

        await purgers.Single(purger => purger.Source == "integrations").PurgeAsync(world.TenantId, Ct);

        Assert.Equal(0L, await ConnectionsAsync(world, world.TenantId));
        Assert.Equal(1L, await ConnectionsAsync(world, witness.TenantId));
        await purgers.Single(purger => purger.Source == "invoicing").PurgeAsync(world.TenantId, Ct);
        Assert.Equal(
            0L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString, "SELECT count(*) FROM invoicing.invoices WHERE tenant_id = @tenant", ("tenant", world.TenantId)));
    }

    private static Task<long> ConnectionsAsync(InvoicingWorld world, Guid tenantId) =>
        InvoicingApiHarness.ScalarAsync<long>(
            world.ConnectionString, "SELECT count(*) FROM integrations.connections WHERE tenant_id = @tenant", ("tenant", tenantId));

    private static Task SeedCallFailureAsync(InvoicingWorld world, Guid tenantId) =>
        InvoicingApiHarness.ExecuteAsync(
            world.ConnectionString,
            """
            INSERT INTO invoicing.call_failures (id, tenant_id, provider_key, connection_id, operation, method, path, reason, request_curl,
                occurred_at)
            VALUES (gen_random_uuid(), @tenant, 'siigo', gen_random_uuid(), 'ListRead', 'GET', 'v1/x', 'http_500', 'curl', now())
            """,
            ("tenant", tenantId));

    private static async Task SeedBatchAsync(InvoicingWorld world, Guid tenantId) =>
        await InvoicingApiHarness.ExecuteAsync(
            world.ConnectionString,
            """
            WITH batch AS (
                INSERT INTO invoicing.invoice_batches (id, tenant_id, requested_by, created_at)
                VALUES (gen_random_uuid(), @tenant, gen_random_uuid(), now()) RETURNING id)
            INSERT INTO invoicing.invoice_batch_items (id, batch_id, tenant_id, order_id, position, status, missing_codes, attempts,
                available_at, updated_at)
            SELECT gen_random_uuid(), batch.id, @tenant, gen_random_uuid(), 0, 'Failed', '', 1, now(), now() FROM batch
            """,
            ("tenant", tenantId));

    [Fact]
    public async Task ThePurgeTakesInvoicesBatchesAndItemsAndCountsInvoices()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        await world.SeedInvoiceAsync(world.MainConnection, "Pending");
        await world.SeedInvoiceAsync(world.MainConnection, "Unknown");
        await world.SeedProjectChargeInvoiceAsync(world.MainConnection, "Created");
        await SeedBatchAsync(world, world.TenantId);
        var witnessId = Guid.CreateVersion7();
        await SeedBatchAsync(world, witnessId);
        using var scope = world.Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "invoicing");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, witnessId);
        var before = await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, world.TenantId);
        foreach (var seeded in new[] { "company_providers", "invoices", "invoice_batches", "invoice_batch_items" })
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var counts = await purger.CountAsync(world.TenantId, Ct);
        await purger.PurgeAsync(world.TenantId, Ct);

        Assert.Equal(TenantDataCounts.Zero with { Invoices = 3 }, counts);
        Assert.All(await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, world.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(world.ConnectionString, purger, witnessId));
        Assert.Equal(0, await purger.PurgeAsync(world.TenantId, Ct));
    }
}
