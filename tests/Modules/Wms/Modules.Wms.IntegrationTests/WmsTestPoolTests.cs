using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;
using TenantModuleKey = Modules.Tenancy.Domain.TenantModuleKey;
using TenantModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Wms corren solas: esperan ver el mismo par en el préstamo siguiente, y con otras clases pidiendo pares a
/// la vez eso dependería de lo que corra al lado. La mecánica genérica la prueban <c>CustomersTestPoolTests</c>; acá va lo de este
/// harness: sus datos (ledger incluido), sus secuencias, sus tenants fijos y los lectores por préstamo.
/// </summary>
[CollectionDefinition(nameof(WmsTestPoolRunsAlone), DisableParallelization = true)]
public sealed class WmsTestPoolRunsAlone;

[Collection(nameof(WmsTestPoolRunsAlone))]
public sealed class WmsTestPoolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso es un host propio por hilo más
    // los pares del pool (hasta 4 cada uno), y tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await RentAsync();
        const int PairConnections = 4;
        var worstCase = (WmsTestDatabase.MaxParallelThreads * WmsTestDatabase.OwnHostConnections)
            + (WmsTestPool.Capacity * PairConnections);

        var maxConnections = await ScalarAsync<long>(
            lease.Database, "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'");

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(WmsTestDatabase.MaxParallelThreads, WmsTestPool.Capacity);
    }

    // El ledger es inmutable por trigger: la limpieza lo vacía con session_replication_role = replica.
    [Fact]
    public async Task ALeaseDoesNotSeeTheWarehousesLedgerNorBalancesOfThePrevious()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var setup = await ArrangeAsync(lease.Database, lease.Factory);
            await StockAsync(lease.Factory, setup, setup.BinA, 5);
            Assert.Equal((1L, 1L, true), await InventoryRowsAsync(lease.Database));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal((0L, 0L, false), await InventoryRowsAsync(next.Database));
    }

    [Fact]
    public async Task ASecondLeaseStartsEverySequenceAgain()
    {
        Dictionary<string, long> first;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            first = await NextValuesAsync(lease.ConnectionString);
            await NextValuesAsync(lease.ConnectionString);
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.NotEmpty(first);
        Assert.Equal(first, await NextValuesAsync(next.ConnectionString));
    }

    // Los tenants fijos: el pool les sube la versión de acceso al limpiar. El primer préstamo resuelve con una membresía admin; el
    // segundo, sin membresía, tiene que resolver null y no lo que quedó en MemoryPermissionCache.
    [Fact]
    public async Task APermissionResolvedInOneLeaseIsNotServedToTheNext()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            await SeedCallerMembershipAsync(lease.Factory);
            Assert.NotEmpty(await ResolvePermissionsAsync(lease.Factory) ?? []);
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Null(await ResolvePermissionsAsync(next.Factory));
    }

    [Fact]
    public async Task APooledHostRunsNoHostedService()
    {
        await using var lease = await RentAsync();

        // Queda uno solo, el servidor web mismo: sin él el TestServer no arranca. Ningún worker de la aplicación.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
    }

    // Sin doble en el préstamo, el puerto es el adaptador real; el doble de un préstamo no llega al siguiente.
    [Fact]
    public async Task ADoubleOfOneLeaseDoesNotReachTheNext()
    {
        string used;
        var tenantId = Guid.Parse(TenantId);
        var order = new WmsSourceOrder(
            Guid.CreateVersion7(), "PED-1", "Shopify", WmsOrderStatus.Open, WmsOrderFulfillment.NotPrepared, 1, null, null,
            new DateOnly(2026, 11, 28), []);
        var purchase = new WmsPurchaseOrder(Guid.CreateVersion7(), "OC-1", WmsPurchaseOrderStatus.Confirmed, "Proveedor SA", []);
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var orders = new Outbound.FakeOrderReader();
            orders.Add(tenantId, order);
            var purchases = new Inbound.FakePurchaseOrderReader();
            purchases.Add(tenantId, purchase);
            lease.Factory.Doubles.Orders = orders;
            lease.Factory.Doubles.PurchaseOrders = purchases;

            Assert.Equal((order, purchase), await ReadOrdersAsync(lease.Factory, order.Id, purchase.Id));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal((null, null), await ReadOrdersAsync(next.Factory, order.Id, purchase.Id));
    }

    // Un host del pool vive todo el ensamblado: un cliente que la fábrica guarda no se suelta hasta que el host se cierra.
    [Fact]
    public async Task ALeaseClientIsNotTrackedByTheFactory()
    {
        await using var lease = await RentAsync();
        var tracked = TrackedClients(lease.Factory);
        var before = tracked.Count;

        using (var client = CreateManager(lease.Factory))
        {
            (await client.GetAsync($"{WmsUrl()}/warehouses", Ct)).EnsureSuccessStatusCode();
        }

        Assert.Equal(before, tracked.Count);
    }

    // Si la preparación lanza antes de entregar el host, nadie más lo dispone: sin devolverlo, a los OwnHostCapacity fallos las
    // pruebas de host propio esperan el plazo del cupo. El WaitAsync hace que se note en segundos.
    [Fact]
    public async Task AFailedPreparationOfAnOwnHostReturnsItsSlot()
    {
        var brokenModules = TenantModuleKeys.All.Select<TenantModuleKey, TenantModuleKey>(
            _ => throw new InvalidOperationException("broken preparation"));
        for (var attempt = 0; attempt < WmsTestDatabase.OwnHostCapacity; attempt++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => OpenAsync(brokenModules));
        }

        await using var database = await StartDatabaseAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
    }

    [Fact]
    public async Task AFailedPreparationOfALeaseReturnsItsPair()
    {
        var lease = await RentAsync();
        var used = lease.ConnectionString;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => DisposeOnFailureAsync<int>(lease.DisposeAsync, () => throw new InvalidOperationException("broken preparation")));

        await using var next = await RentTheSamePairAsync(used);
    }

    // Los libres se prestan en LIFO y estas pruebas corren solas: el siguiente préstamo es el mismo par, ya limpio. Si fuera otro, la
    // limpieza falló y el par se descartó, y la prueba no estaría mirando lo que dejó el anterior.
    private static async Task<PooledLease> RentTheSamePairAsync(string used)
    {
        var lease = await RentAsync();
        if (used != lease.ConnectionString)
        {
            await lease.DisposeAsync();
            Assert.Fail("The next lease got another pair: the cleanup of the previous one failed and the pair was discarded.");
        }

        return lease;
    }

    private static async Task<(long Warehouses, long Movements, bool Balances)> InventoryRowsAsync(TestDatabase database) =>
        (await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouses"),
            await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements"),
            await ScalarAsync<bool>(database, "SELECT EXISTS (SELECT 1 FROM wms.stock_balances)"));

    private static async Task<(WmsSourceOrder? Order, WmsPurchaseOrder? Purchase)> ReadOrdersAsync(
        QepApiFactory factory, Guid orderId, Guid purchaseId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenantId = Guid.Parse(TenantId);
        return (
            await scope.ServiceProvider.GetRequiredService<IWmsOrderReader>().GetAsync(tenantId, orderId, Ct),
            await scope.ServiceProvider.GetRequiredService<IWmsPurchaseOrderReader>().GetAsync(tenantId, purchaseId, Ct));
    }

    private static async Task<IReadOnlyCollection<string>?> ResolvePermissionsAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var authorization = scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IAuthorizationService>();
        return await authorization.ResolvePermissionsAsync(Guid.Parse(SubjectId), Guid.Parse(TenantId), Ct);
    }

    private static async Task<Dictionary<string, long>> NextValuesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var names = new List<string>();
        await using (var list = new NpgsqlCommand(
            "SELECT quote_ident(schemaname) || '.' || quote_ident(sequencename) FROM pg_sequences ORDER BY 1", connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                names.Add(reader.GetString(0));
            }
        }

        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            await using var next = new NpgsqlCommand($"SELECT nextval('{name.Replace("'", "''", StringComparison.Ordinal)}')", connection);
            values[name] = (long)(await next.ExecuteScalarAsync(Ct))!;
        }

        return values;
    }

    // La lista privada de WebApplicationFactory con los clientes que crea CreateClient: los dispone al cerrar el host.
    private static System.Collections.IList TrackedClients(QepApiFactory factory)
    {
        var field = typeof(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>).GetField(
            "_clients", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsAssignableFrom<System.Collections.IList>(field.GetValue(factory));
    }
}
