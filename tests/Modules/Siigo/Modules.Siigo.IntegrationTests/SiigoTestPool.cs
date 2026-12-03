global using PooledLease = Qep.Testing.PooledLease<Modules.Siigo.IntegrationTests.SiigoApiHarness.QepApiFactory>;
using System.Collections.Concurrent;
using Npgsql;
using Qep.Testing;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Siigo (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template_siigo</c> y un <see cref="SiigoApiHarness.QepApiFactory"/> del pool), el cupo
/// y el doble de Siigo de cada préstamo.
///
/// <para><b>Cómo llegan las pruebas al host.</b> Casi todas arman su mundo con un ayudante (<c>ArrangeAsync(database)</c>) que crea
/// su <see cref="FakeSiigoApi"/> y pide el host con <see cref="SiigoApiHarness.FactoryFor"/>. Sobre la base de un préstamo,
/// <see cref="HandOutFactory"/> devuelve el host del par, una vez por préstamo, con el cliente de Siigo apuntando al doble que trajo
/// la prueba; así esos ayudantes no cambian.</para>
///
/// <para><b>Tenants fijos: ninguno.</b> Las pruebas que pasan al pool registran un tenant nuevo por prueba
/// (<c>RegisterTenantAsync</c>); los ids constantes de <c>SiigoCallFailureLogTests</c> van sobre una base propia sin host.</para>
///
/// <para><b>Dobles:</b> el doble de Siigo del host y la entrega de <c>FactoryFor</c>; al devolver el par se dejan como nuevos
/// (<see cref="SiigoApiHarness.QepApiFactory.ResetTestDoubles"/>). Lo que <c>SiigoApiClient</c> cachea vive en el
/// <c>IMemoryCache</c> del host y los tokens por tenant (<c>SiigoTokenCache</c>) son de tenants nuevos por prueba.</para>
///
/// <para><b>La cadena del par</b> es la del host (<see cref="SiigoApiHarness.HostConnectionString"/>, con <c>MaxPoolSize</c>): la
/// limpieza suelta con <c>NpgsqlConnection.ClearPool</c> las conexiones de esa cadena, y tienen que ser las del host.</para>
/// </summary>
internal static class SiigoTestPool
{
    /// <summary>El tope de pares vivos para las pruebas: el <c>MaxParallelThreads</c> del ensamblado
    /// (<see cref="SiigoApiHarness.MaxParallelThreads"/>).</summary>
    public const int Capacity = SiigoApiHarness.MaxParallelThreads;

    // Los pares por la cadena de su base (la que usan las pruebas, GetConnectionString()): FactoryFor los reconoce por ahí.
    private static readonly ConcurrentDictionary<string, (SiigoApiHarness.TestDatabase Database, SiigoApiHarness.QepApiFactory Factory)> Pairs =
        new(StringComparer.Ordinal);

    // La base de cada par por la cadena del par (la del host): lease.Database la reconoce por ahí.
    private static readonly ConcurrentDictionary<string, SiigoApiHarness.TestDatabase> Databases = new(StringComparer.Ordinal);

    // La otra cadena de cada par: la cadena del par la suelta el pool al devolverlo, y ésta (la de las pruebas, o la del host) quedaba
    // ociosa hasta 300 s con conexiones del servidor compartido que nadie usaba. La suelta invalidateCaches.
    private static readonly ConcurrentDictionary<SiigoApiHarness.QepApiFactory, string> OtherConnections = new();

    private static readonly TestHostPool<SiigoApiHarness.QepApiFactory> Pool = new(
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

    private static void ReleaseOtherConnections(SiigoApiHarness.QepApiFactory factory)
    {
        if (OtherConnections.TryGetValue(factory, out var connectionString))
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        }
    }

    /// <summary>El host del par si <paramref name="connectionString"/> es la base de un préstamo, con su cliente de Siigo apuntando a
    /// <paramref name="siigo"/>; <c>null</c> si la base no es del pool. Un préstamo da un solo host: pedir un segundo lanza.</summary>
    public static SiigoApiHarness.QepApiFactory? HandOutFactory(string connectionString, FakeSiigoApi siigo)
    {
        if (!Pairs.TryGetValue(connectionString, out var pair))
        {
            return null;
        }

        if (!pair.Factory.TryHandOut())
        {
            throw new InvalidOperationException(
                "This test asks for a second host over a pooled database, and a lease has only one: it would get the same host "
                + "twice. Keep the test on its own host (StartDatabaseAsync) with a comment saying why.");
        }

        pair.Factory.Siigo = siigo;
        return pair.Factory;
    }

    internal static SiigoApiHarness.TestDatabase DatabaseOf(string connectionString) =>
        Databases.TryGetValue(connectionString, out var database)
            ? database
            : throw new InvalidOperationException("The connection string is not the one of a pooled pair.");

    private static async Task<(string ConnectionString, SiigoApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone acá (y su DisposeAsync no hace nada).
        var database = await SiigoApiHarness.StartDatabaseAsync();
        database.OwnedByPool = true;
        var databaseConnectionString = database.GetConnectionString();
        var connectionString = SiigoApiHarness.HostConnectionString(databaseConnectionString);
        var factory = new SiigoApiHarness.QepApiFactory(connectionString, new FakeSiigoApi(), pooled: true);
        OtherConnections[factory] = databaseConnectionString;
        Pairs[databaseConnectionString] = (database, factory);
        Databases[connectionString] = database;
        return (connectionString, factory);
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, como la usaban las pruebas con <c>StartDatabaseAsync</c>: el mismo tipo, para que sus
        /// ayudantes no cambien. No se borra al disponerla: es del pool.</summary>
        public SiigoApiHarness.TestDatabase Database => SiigoTestPool.DatabaseOf(lease.ConnectionString);
    }
}
