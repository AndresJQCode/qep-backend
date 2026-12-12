using Microsoft.Extensions.DependencyInjection;
using Modules.Shopify.Application;
using Modules.Shopify.Domain;
using static Modules.Shopify.IntegrationTests.ShopifyApiHarness;

namespace Modules.Shopify.IntegrationTests;

/// <summary>
/// Tarjeta gXTzsqKn, caso 4: el SQL de la ventana de la conciliación y del contador de pedidos que siguen fallando, contra Postgres.
/// </summary>
public sealed class ShopifyReconcileFailuresTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Una corrida Manual con días de historial trae desde más atrás y su marca puede ser más vieja que la guardada: no la pisa.
    [Fact]
    public async Task RecordReconciledNeverMovesTheWindowBack()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new FakeShopifyAdmin().Factory(connectionString);
        var tenantId = Guid.CreateVersion7();
        var connectionId = Guid.CreateVersion7();
        var stored = new DateTimeOffset(2026, 10, 18, 15, 0, 0, TimeSpan.Zero);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IShopifyStoreRepository>().Add(ShopifyStore.Create(connectionId, tenantId, stored));
            await scope.ServiceProvider.GetRequiredService<IShopifyUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var work = factory.Services.CreateAsyncScope();
        var leases = work.ServiceProvider.GetRequiredService<IShopifyReconcileLeases>();

        await leases.RecordReconciledAsync(tenantId, connectionId, stored.AddHours(-3), Ct);
        Assert.Equal(stored.UtcDateTime, await LastReconciledAsync(connectionString, connectionId));

        await leases.RecordReconciledAsync(tenantId, connectionId, stored.AddHours(2), Ct);
        Assert.Equal(stored.AddHours(2).UtcDateTime, await LastReconciledAsync(connectionString, connectionId));
    }

    private static async Task<DateTime> LastReconciledAsync(string connectionString, Guid connectionId) =>
        DateTime.SpecifyKind(
            await ScalarAsync<DateTime>(
                connectionString,
                "SELECT (last_reconciled_at AT TIME ZONE 'UTC') FROM shopify.stores WHERE connection_id = @c",
                ("c", connectionId)),
            DateTimeKind.Utc);
}
