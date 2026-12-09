using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;
using static Modules.Siigo.IntegrationTests.SiigoInvoicingHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y D2: el purgador de Siigo deja sin filas la configuración, las tandas y las facturas de la empresa que se
/// elimina y no toca las de la otra. Se siembra por el mundo de facturación (pedido, vínculos, una tanda con su factura creada en el
/// doble <see cref="FakeSiigoApi"/>) con «Enviar a la DIAN» apagado, y se mira la base.
/// </summary>
public sealed class SiigoTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoSiigoRowOfTheTenant()
    {
        // Host propio: dos mundos sobre la misma base piden dos hosts, y un préstamo del pool tiene uno solo.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var world = await ArrangeAsync(database);
        using var witness = await ArrangeAsync(database);
        await IssueRowsThroughBatchAsync(world);
        await IssueRowsThroughBatchAsync(witness);
        using var scope = world.Factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var witnessBefore = await RowsAsync(connectionString, purger, witness.TenantId);
        var before = await RowsAsync(connectionString, purger, world.TenantId);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in new[] { "invoice_batch_items", "invoice_batches", "invoices", "settings", "variant_links" })
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(world.TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(connectionString, purger, world.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(connectionString, purger, witness.TenantId));
        Assert.Equal(0, await purger.PurgeAsync(world.TenantId, Ct));
    }

    [Fact]
    public async Task TheCountIsTheTenantInvoices()
    {
        await using var database = await StartDatabaseAsync();
        using var world = await ArrangeAsync(database);
        using var witness = await ArrangeAsync(database);
        await IssueRowsThroughBatchAsync(world);
        await IssueRowsThroughBatchAsync(witness);
        using var scope = world.Factory.Services.CreateScope();

        var counts = await PurgerOf(scope).CountAsync(world.TenantId, Ct);

        Assert.Equal(TenantDataCounts.Zero with { Invoices = 1 }, counts);
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "siigo");

    private static async Task<Dictionary<string, long>> RowsAsync(string connectionString, ITenantDataPurger purger, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var rows = new Dictionary<string, long>();
        foreach (var table in purger.Tables)
        {
            // El nombre sale de la lista del propio purgador, nunca de una entrada.
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {table.Schema}.{table.Table} WHERE {table.Column} = @tenant", connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            rows[table.Table] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return rows;
    }
}
