global using PooledLease = Qep.Testing.PooledLease<Modules.Integrations.IntegrationTests.IntegrationsApiHarness.QepApiFactory>;
using System.Collections.Concurrent;
using Npgsql;
using Qep.Testing;

namespace Modules.Integrations.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Integrations (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template</c> y un <see cref="IntegrationsApiHarness.QepApiFactory"/> sin workers), el
/// cupo y los dobles.
///
/// <para><b>Tenants fijos: ninguno.</b> Las pruebas registran un tenant nuevo por prueba (<c>RegisterTenantAsync</c>) o usan
/// <c>Guid.CreateVersion7()</c>; ningún id de tenant se repite entre pruebas.</para>
///
/// <para><b>Dobles:</b> los cinco handlers de la fábrica (Zenvia, Graph, Instagram, Shopify y la API externa) guardan lo que la
/// prueba les programó y lo que anotaron; <see cref="IntegrationsApiHarness.QepApiFactory.ResetTestDoubles"/> los deja como
/// nuevos al devolver el par.</para>
///
/// <para><b>La cadena del par</b> es la del host (<see cref="IntegrationsApiHarness.HostConnectionString"/>, con
/// <c>MaxPoolSize</c>): la limpieza suelta con <c>NpgsqlConnection.ClearPool</c> las conexiones de esa cadena, y tienen que ser
/// las del host.</para>
/// </summary>
internal static class IntegrationsTestPool
{
    /// <summary>El tope de pares vivos para las pruebas: el <c>MaxParallelThreads</c> del ensamblado
    /// (<see cref="IntegrationsApiHarness.MaxParallelThreads"/>).</summary>
    public const int Capacity = IntegrationsApiHarness.MaxParallelThreads;

    // La base de cada par, por la cadena del par: lease.Database devuelve el mismo TestDatabase (marcado OwnedByPool) que creó el
    // par.
    private static readonly ConcurrentDictionary<string, IntegrationsApiHarness.TestDatabase> Databases = new(StringComparer.Ordinal);

    // La otra cadena de cada par: la cadena del par la suelta el pool al devolverlo, y ésta (la de las pruebas, o la del host) quedaba
    // ociosa hasta 300 s con conexiones del servidor compartido que nadie usaba. La suelta invalidateCaches.
    private static readonly ConcurrentDictionary<IntegrationsApiHarness.QepApiFactory, string> OtherConnections = new();

    private static readonly TestHostPool<IntegrationsApiHarness.QepApiFactory> Pool = new(
        CreatePairAsync,
        [],
        factory =>
        {
            ReleaseOtherConnections(factory);
            factory.ResetTestDoubles();
            return Task.CompletedTask;
        },
        Capacity,
        TimeSpan.FromMinutes(5));

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    private static void ReleaseOtherConnections(IntegrationsApiHarness.QepApiFactory factory)
    {
        if (OtherConnections.TryGetValue(factory, out var connectionString))
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        }
    }

    internal static IntegrationsApiHarness.TestDatabase DatabaseOf(string connectionString) =>
        Databases.TryGetValue(connectionString, out var database)
            ? database
            : throw new InvalidOperationException("The connection string is not the one of a pooled pair.");

    private static async Task<(string ConnectionString, IntegrationsApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone acá (y su DisposeAsync no hace nada).
        var database = await IntegrationsApiHarness.StartDatabaseAsync();
        database.OwnedByPool = true;
        var connectionString = IntegrationsApiHarness.HostConnectionString(database.GetConnectionString());
        Databases[connectionString] = database;
        var factory = new IntegrationsApiHarness.QepApiFactory(connectionString, hostedServices: false);
        OtherConnections[factory] = database.GetConnectionString();
        return (connectionString, factory);
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, como la usaban las pruebas con <c>StartDatabaseAsync</c>: el mismo tipo, para que sus
        /// ayudantes no cambien. No se borra al disponerla: es del pool.</summary>
        public IntegrationsApiHarness.TestDatabase Database => IntegrationsTestPool.DatabaseOf(lease.ConnectionString);
    }
}
