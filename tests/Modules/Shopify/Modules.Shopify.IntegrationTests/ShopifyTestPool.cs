global using PooledLease = Qep.Testing.PooledLease<Modules.Shopify.IntegrationTests.ShopifyApiHarness.QepApiFactory>;
using System.Collections.Concurrent;
using Npgsql;
using Qep.Testing;

namespace Modules.Shopify.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Shopify (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template_shopify</c> y un <see cref="ShopifyApiHarness.QepApiFactory"/> sin
/// workers) y el cupo.
///
/// <para><b>Tenants fijos: ninguno.</b> Las pruebas que pasan al pool registran un tenant nuevo por prueba
/// (<c>RegisterTenantAsync</c>) o usan <c>Guid.CreateVersion7()</c>; el tenant operador de las de sinónimos va con host propio
/// (<c>OperatorTenantId</c>).</para>
///
/// <para><b>Dobles: ninguno.</b> La fábrica por defecto no trae dobles con estado (los dobles de Shopify y del almacenamiento van
/// por <c>ConfigureTestServices</c>, en hosts propios). Los consumidores de eventos (<c>CitySynonymEventsProcessor</c>,
/// <c>QuotationOrderEventsProcessor</c>, singletons) no guardan estado entre pasadas.</para>
///
/// <para><b>La cadena del par</b> es la del host (<see cref="ShopifyApiHarness.HostConnectionString"/>, con <c>MaxPoolSize</c>):
/// la limpieza suelta con <c>NpgsqlConnection.ClearPool</c> las conexiones de esa cadena, y tienen que ser las del host. Las que la
/// prueba abre con la cadena de la base (otro pool de Npgsql, ocioso hasta 300 s) las suelta <c>invalidateCaches</c>.</para>
/// </summary>
internal static class ShopifyTestPool
{
    /// <summary>El tope de pares vivos para las pruebas: el <c>MaxParallelThreads</c> del ensamblado
    /// (<see cref="ShopifyApiHarness.MaxParallelThreads"/>).</summary>
    public const int Capacity = ShopifyApiHarness.MaxParallelThreads;

    // La base de cada par, por la cadena del par: lease.Database devuelve el mismo TestDatabase (marcado OwnedByPool) que creó el
    // par.
    private static readonly ConcurrentDictionary<string, ShopifyApiHarness.TestDatabase> Databases = new(StringComparer.Ordinal);

    // La cadena de la base de cada par, por su host: la que usan las pruebas, para soltar su pool al devolver el par.
    private static readonly ConcurrentDictionary<ShopifyApiHarness.QepApiFactory, string> TestConnections = new();

    private static readonly TestHostPool<ShopifyApiHarness.QepApiFactory> Pool = new(
        CreatePairAsync,
        [],
        factory =>
        {
            if (TestConnections.TryGetValue(factory, out var connectionString))
            {
                NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
            }

            return Task.CompletedTask;
        },
        Capacity,
        TimeSpan.FromMinutes(5));

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    internal static ShopifyApiHarness.TestDatabase DatabaseOf(string connectionString) =>
        Databases.TryGetValue(connectionString, out var database)
            ? database
            : throw new InvalidOperationException("The connection string is not the one of a pooled pair.");

    private static async Task<(string ConnectionString, ShopifyApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone acá (y su DisposeAsync no hace nada).
        var database = await ShopifyApiHarness.StartDatabaseAsync();
        database.OwnedByPool = true;
        var connectionString = ShopifyApiHarness.HostConnectionString(database.GetConnectionString());
        Databases[connectionString] = database;
        var factory = new ShopifyApiHarness.QepApiFactory(connectionString, hostedServices: false);
        TestConnections[factory] = database.GetConnectionString();
        return (connectionString, factory);
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, como la usaban las pruebas con <c>StartDatabaseAsync</c>: el mismo tipo, para que sus
        /// ayudantes no cambien. No se borra al disponerla: es del pool.</summary>
        public ShopifyApiHarness.TestDatabase Database => ShopifyTestPool.DatabaseOf(lease.ConnectionString);
    }
}
