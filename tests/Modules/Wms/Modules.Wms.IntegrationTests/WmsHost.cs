using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// La base y el host de un ayudante de pruebas: el par del pool si sólo cambian los lectores de Quotations y Purchases (van por
/// préstamo, <see cref="WmsReaderDoubles"/>), y un host propio si cambia algo más o la prueba lo pide. Con el tenant sembrado.
/// </summary>
internal sealed class WmsHost : IAsyncDisposable
{
    private readonly PooledLease? _lease;

    private WmsHost(TestDatabase database, QepApiFactory factory, PooledLease? lease)
    {
        Database = database;
        Factory = factory;
        _lease = lease;
    }

    public TestDatabase Database { get; }

    public QepApiFactory Factory { get; }

    /// <param name="configure">Lo que la prueba cambia del contenedor: con algo acá, el host es propio.</param>
    /// <param name="ownHost">La prueba no puede usar el pool (hub, DDL…): host propio aunque no cambie servicios.</param>
    public static async Task<WmsHost> OpenAsync(
        IWmsOrderReader? orders = null,
        IWmsPurchaseOrderReader? purchaseOrders = null,
        Action<IServiceCollection>? configure = null,
        bool ownHost = false)
    {
        if (configure is null && !ownHost)
        {
            var lease = await RentAsync();
            lease.Factory.Doubles.Orders = orders;
            lease.Factory.Doubles.PurchaseOrders = purchaseOrders;
            return new WmsHost(lease.Database, lease.Factory, lease);
        }

        var (database, factory) = await WmsApiHarness.OpenAsync(configureServices: services =>
        {
            if (orders is not null)
            {
                services.RemoveAll<IWmsOrderReader>();
                services.AddSingleton(orders);
            }

            if (purchaseOrders is not null)
            {
                services.RemoveAll<IWmsPurchaseOrderReader>();
                services.AddSingleton(purchaseOrders);
            }

            configure?.Invoke(services);
        });
        return new WmsHost(database, factory, lease: null);
    }

    /// <summary>Un host propio con Kestrel y sin workers: para lo que aplica el servidor y <c>TestServer</c> ignora, como el tope
    /// de cuerpo.</summary>
    public static async Task<WmsHost> OpenKestrelAsync()
    {
        var (database, factory) = await WmsApiHarness.OpenAsync(withoutWorkers: true, kestrel: true);
        return new WmsHost(database, factory, lease: null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_lease is not null)
        {
            // El host es del pool: se devuelve el par, nunca se dispone la fábrica.
            await _lease.DisposeAsync();
            return;
        }

        await DisposeHostAsync(Factory, Database);
    }
}
