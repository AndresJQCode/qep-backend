using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Qep.Testing;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;
using static Modules.Siigo.IntegrationTests.SiigoInvoicingHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y D2: el purgador de Siigo deja sin filas la configuración de la empresa que se elimina y no toca la de la otra. Las
/// facturas y las tandas son de Facturación electrónica y las purga su purgador (spec 2026-12-15). Se siembra por el mundo de facturación (pedido, vínculos, una tanda con su factura creada en el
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
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.TenantId);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, world.TenantId);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in new[] { "settings", "variant_links" })
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(world.TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, world.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.TenantId));
        Assert.Equal(0, await purger.PurgeAsync(world.TenantId, Ct));
    }

    [Fact]
    public async Task TheCountHasNoInvoicesBecauseInvoicingCountsThem()
    {
        await using var database = await StartDatabaseAsync();
        using var world = await ArrangeAsync(database);
        using var witness = await ArrangeAsync(database);
        await IssueRowsThroughBatchAsync(world);
        await IssueRowsThroughBatchAsync(witness);
        using var scope = world.Factory.Services.CreateScope();

        var counts = await PurgerOf(scope).CountAsync(world.TenantId, Ct);

        Assert.Equal(TenantDataCounts.Zero, counts);
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "siigo");

}
