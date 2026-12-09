using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Npgsql;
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
        var witnessBefore = await RowsAsync(connectionString, purger, witness.TenantId);
        var before = await RowsAsync(connectionString, purger, scenario.TenantId);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in new[] { "order_number_counters.tenant_id", "purchase_orders.tenant_id", "settings.tenant_id" })
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(scenario.TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(connectionString, purger, scenario.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(connectionString, purger, witness.TenantId));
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
    }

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
            rows[$"{table.Table}.{table.Column}"] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return rows;
    }
}
