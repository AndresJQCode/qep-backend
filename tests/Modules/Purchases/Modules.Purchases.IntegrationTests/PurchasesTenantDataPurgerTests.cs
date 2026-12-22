using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Compras deja sin filas las órdenes, la numeración y los ajustes de la empresa que se elimina
/// y no toca los de la otra. Se siembra por la API del módulo (órdenes con su historial y la configuración) y se mira la base.
/// </summary>
public sealed class PurchasesTenantDataPurgerTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task ThePurgeLeavesNoPurchasesRowOfTheTenant()
    {
        using var scenario = await NewScenarioAsync(Factory);
        using var witness = await NewScenarioAsync(Factory);
        await SeedAsync(scenario);
        await SeedAsync(witness);
        var connectionString = Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        using var scope = Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "purchases");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.TenantId, keyWithColumn: true);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, scenario.TenantId, keyWithColumn: true);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in new[]
                 {
                     "order_number_counters.tenant_id", "purchase_orders.tenant_id", "settings.tenant_id", "supplier_products.tenant_id",
                 })
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(scenario.TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, scenario.TenantId, keyWithColumn: true), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.TenantId, keyWithColumn: true));
        Assert.Equal(0, await purger.PurgeAsync(scenario.TenantId, Ct));
    }

    /// <summary>Una orden enviada y una en borrador (con su historial y su consecutivo) y el ajuste de confirmar al enviar.</summary>
    private async Task SeedAsync(PurchasesScenario scenario)
    {
        var order = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2, 1_000)));
        await TransitionAsync(scenario.Manager, scenario.TenantId, order, "send");
        await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantB, 1, 5_000)));

        using var settings = CreateClient(
            Factory, scenario.Tenant.SubjectId, scenario.TenantId, PurchasesPermissions.OrderRead, PurchasesPermissions.SettingsManage);
        var saved = await settings.PutAsJsonAsync(
            $"/api/v1/tenants/{scenario.TenantId}/purchases/settings", new { autoConfirmOnSend = true, version = 0 }, Ct);
        saved.EnsureSuccessStatusCode();

        // El vínculo del producto del proveedor (tarjeta 611): todavía no hay ruta que lo cree en esta rama de la prueba, así que
        // va por SQL, con las columnas que lee el purgador.
        var connectionString = Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO purchases.supplier_products
                (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, created_at, updated_at)
            VALUES (gen_random_uuid(), @tenant, @supplier, gen_random_uuid(), 'SP-001', @variant, now(), now())
            """,
            connection);
        command.Parameters.AddWithValue("tenant", scenario.TenantId);
        command.Parameters.AddWithValue("supplier", scenario.SupplierId);
        command.Parameters.AddWithValue("variant", scenario.VariantA);
        await command.ExecuteNonQueryAsync(Ct);
    }

}
