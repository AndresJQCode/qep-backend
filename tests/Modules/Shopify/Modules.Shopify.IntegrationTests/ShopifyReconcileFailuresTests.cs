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

    // La cuenta sube sólo mientras el updated_at sea el mismo (el mismo instante, venga con el offset que venga); si Shopify lo cambia,
    // vuelve a 1. Borrar el pedido la reinicia.
    [Fact]
    public async Task CountsConsecutiveFailuresPerUpdatedAt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new FakeShopifyAdmin().Factory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var connectionId = Guid.CreateVersion7();
        var first = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-5));
        var sameInstant = first.ToUniversalTime();
        var changed = first.AddMinutes(7);
        await using var scope = factory.Services.CreateAsyncScope();
        var failures = scope.ServiceProvider.GetRequiredService<IShopifyReconcileFailures>();

        Assert.Equal(1, await failures.RecordAsync(tenantId, connectionId, 77, first, "InvalidOperationException", Ct));
        Assert.Equal(2, await failures.RecordAsync(tenantId, connectionId, 77, sameInstant, "InvalidOperationException", Ct));
        Assert.Equal(3, await failures.RecordAsync(tenantId, connectionId, 77, first, "TimeoutException", Ct));
        Assert.Equal([new ShopifyParkedOrder(77, sameInstant, "TimeoutException")], await failures.ListParkedAsync(tenantId, connectionId, 3, Ct));
        Assert.Empty(await failures.ListParkedAsync(tenantId, connectionId, 4, Ct));

        Assert.Equal(1, await failures.RecordAsync(tenantId, connectionId, 77, changed, "InvalidOperationException", Ct));
        Assert.Empty(await failures.ListParkedAsync(tenantId, connectionId, 2, Ct));

        await failures.ClearAsync(tenantId, connectionId, 77, Ct);
        Assert.Equal(1, await failures.RecordAsync(tenantId, connectionId, 77, changed, "InvalidOperationException", Ct));
    }

    // Las otras empresas, las otras tiendas y los pedidos que no llegan al umbral no aparecen; borrar uno no toca al de otra empresa.
    [Fact]
    public async Task ListsParkedOrdersOfTheConnectionOnly()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new FakeShopifyAdmin().Factory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var otherTenantId = Guid.CreateVersion7();
        var connectionId = Guid.CreateVersion7();
        var updatedAt = new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
        await using var scope = factory.Services.CreateAsyncScope();
        var failures = scope.ServiceProvider.GetRequiredService<IShopifyReconcileFailures>();
        for (var run = 0; run < 2; run++)
        {
            await failures.RecordAsync(tenantId, connectionId, 1, updatedAt, "A", Ct);
            // La misma conexión y el mismo pedido, pero de otra empresa; y otra tienda de la misma empresa.
            await failures.RecordAsync(otherTenantId, connectionId, 1, updatedAt, "B", Ct);
            await failures.RecordAsync(tenantId, Guid.CreateVersion7(), 1, updatedAt, "C", Ct);
        }

        await failures.RecordAsync(tenantId, connectionId, 2, updatedAt, "A", Ct);

        Assert.Equal([new ShopifyParkedOrder(1, updatedAt, "A")], await failures.ListParkedAsync(tenantId, connectionId, 2, Ct));
        await failures.ClearAsync(tenantId, connectionId, 1, Ct);
        Assert.Empty(await failures.ListParkedAsync(tenantId, connectionId, 2, Ct));
        Assert.Single(await failures.ListParkedAsync(otherTenantId, connectionId, 2, Ct));
    }

    private static async Task<DateTime> LastReconciledAsync(string connectionString, Guid connectionId) =>
        DateTime.SpecifyKind(
            await ScalarAsync<DateTime>(
                connectionString,
                "SELECT (last_reconciled_at AT TIME ZONE 'UTC') FROM shopify.stores WHERE connection_id = @c",
                ("c", connectionId)),
            DateTimeKind.Utc);
}
