global using PooledLease = Qep.Testing.PooledLease<Modules.Automations.IntegrationTests.AutomationsApiHarness.QepApiFactory>;
using System.Collections.Concurrent;
using Npgsql;
using Qep.Testing;

namespace Modules.Automations.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Automations (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template_automations</c> y un <see cref="AutomationsApiHarness.QepApiFactory"/> del pool),
/// sus dobles, el cupo y cómo los ayudantes de las clases reciben el host del par.
///
/// <para><b>Ayudantes.</b> Las pruebas de Automations arman el host en un <c>ArrangeAsync(database)</c> o <c>SetupAsync(database)</c> de
/// su clase, o en el cuerpo con <see cref="AutomationsApiHarness.FactoryFor"/>. <c>lease.Database</c> es el mismo
/// <see cref="AutomationsApiHarness.TestDatabase"/> de siempre, así que esos ayudantes no cambian, y
/// <see cref="AutomationsApiHarness.FactoryFor"/> reconoce su base y devuelve el host del par (<see cref="HandOutFactory"/>).</para>
///
/// <para><b>Tenants fijos: ninguno.</b> Las pruebas registran un tenant nuevo por prueba (<c>RegisterTenantAsync</c>) o usan
/// <c>Guid.CreateVersion7()</c>; ningún id de tenant se repite entre pruebas.</para>
///
/// <para><b>Dobles.</b> La fábrica trae Graph (<see cref="FakeMetaGraphHandler"/>), la API del bloque HTTP
/// (<see cref="FakeExternalApiHandler"/>) y el Storage del bloque «Mensaje» (<see cref="FakeChatbotMediaStore"/>), que anotan lo que hace
/// cada prueba, más los servicios que una prueba reemplaza para su préstamo y los workers que drena a mano. Al devolver el par se dejan
/// como recién creados (<see cref="AutomationsApiHarness.QepApiFactory.ResetTestDoubles"/>).</para>
///
/// <para><b>La cadena del par</b> es la del host (<see cref="AutomationsApiHarness.HostConnectionString"/>, con <c>MaxPoolSize</c>): la
/// limpieza suelta con <c>NpgsqlConnection.ClearPool</c> las conexiones de esa cadena, y tienen que ser las del host.</para>
/// </summary>
internal static class AutomationsTestPool
{
    /// <summary>El tope de pares vivos para las pruebas: el <c>MaxParallelThreads</c> del ensamblado
    /// (<see cref="AutomationsApiHarness.MaxParallelThreads"/>).</summary>
    public const int Capacity = AutomationsApiHarness.MaxParallelThreads;

    // Los pares por nombre de base: lease.Database y FactoryFor los reconocen por ahí, con o sin el MaxPoolSize del host en la cadena.
    private static readonly ConcurrentDictionary<string, (AutomationsApiHarness.TestDatabase Database, AutomationsApiHarness.QepApiFactory Factory)> Pairs =
        new(StringComparer.Ordinal);

    // La otra cadena de cada par: la cadena del par la suelta el pool al devolverlo, y ésta (la de las pruebas, o la del host) quedaba
    // ociosa hasta 300 s con conexiones del servidor compartido que nadie usaba. La suelta invalidateCaches.
    private static readonly ConcurrentDictionary<AutomationsApiHarness.QepApiFactory, string> OtherConnections = new();

    private static readonly TestHostPool<AutomationsApiHarness.QepApiFactory> Pool = new(
        CreatePairAsync,
        [],
        invalidateCaches: factory =>
        {
            ReleaseOtherConnections(factory);
            factory.ResetTestDoubles();
            return Task.CompletedTask;
        },
        Capacity,
        TimeSpan.FromMinutes(5));

    public static Task<PooledLease> RentAsync() => Pool.RentAsync();

    private static void ReleaseOtherConnections(AutomationsApiHarness.QepApiFactory factory)
    {
        if (OtherConnections.TryGetValue(factory, out var connectionString))
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        }
    }

    /// <summary>El host del par si <paramref name="connectionString"/> es la base de un par del pool; <c>null</c> si no. Lanza si ya se
    /// entregó en este préstamo: un préstamo da un solo host.</summary>
    public static AutomationsApiHarness.QepApiFactory? HandOutFactory(string connectionString)
    {
        if (!Pairs.TryGetValue(DatabaseName(connectionString), out var pair))
        {
            return null;
        }

        if (!pair.Factory.TryHandOut())
        {
            throw new InvalidOperationException(
                "This test asks for a second host over a pooled database, and a lease has only one: it would get the same host "
                + "twice. Keep the test on its own host (StartDatabaseAsync) with a comment saying why.");
        }

        return pair.Factory;
    }

    /// <summary>La base de un par, como la recibían los ayudantes con <c>StartDatabaseAsync</c>. No se borra al disponerla: es del pool.</summary>
    public static AutomationsApiHarness.TestDatabase DatabaseOf(string connectionString) =>
        Pairs.TryGetValue(DatabaseName(connectionString), out var pair)
            ? pair.Database
            : throw new InvalidOperationException("The connection string is not the one of a pooled pair.");

    private static string DatabaseName(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString).Database ?? string.Empty;

    private static async Task<(string ConnectionString, AutomationsApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone (OwnedByPool).
        var database = await AutomationsApiHarness.StartDatabaseAsync();
        database.OwnedByPool = true;
        var connectionString = AutomationsApiHarness.HostConnectionString(database.GetConnectionString());
        var factory = new AutomationsApiHarness.QepApiFactory(connectionString, pooled: true);
        OtherConnections[factory] = database.GetConnectionString();
        Pairs[DatabaseName(connectionString)] = (database, factory);
        return (connectionString, factory);
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, el mismo <see cref="AutomationsApiHarness.TestDatabase"/> que daba <c>StartDatabaseAsync</c>.</summary>
        public AutomationsApiHarness.TestDatabase Database => AutomationsTestPool.DatabaseOf(lease.ConnectionString);
    }
}
