global using PooledLease = Qep.Testing.PooledLease<Modules.Messaging.IntegrationTests.MessagingApiHarness.QepApiFactory>;
using System.Collections.Concurrent;
using Npgsql;
using Qep.Testing;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// El pool de pares base + host de Messaging (spec 2026-11-29): la mecánica es <see cref="TestHostPool{TFactory}"/>
/// (<c>tests/Shared/TestHostPool</c>, ahí están la limpieza, la línea base y el inventario de cachés del host); acá va sólo lo de
/// este harness: el par (un clon de <c>qep_template_messaging</c> y un <see cref="MessagingApiHarness.QepApiFactory"/> del pool),
/// sus dobles, el cupo y cómo los ayudantes de las clases reciben el host del par.
///
/// <para><b>Ayudantes.</b> Las pruebas de Messaging no arman el host en el cuerpo: lo arma un <c>ArrangeAsync(database)</c> de cada
/// clase con <see cref="MessagingApiHarness.FactoryFor"/>. <c>lease.Database</c> es el mismo <see cref="MessagingApiHarness.TestDatabase"/>
/// de siempre, así que esos ayudantes no cambian, y <see cref="MessagingApiHarness.FactoryFor"/> reconoce su cadena de conexión y
/// devuelve el host del par (<see cref="HandOutFactory"/>).</para>
///
/// <para><b>Tenants fijos.</b> Ninguno: las pruebas que pasan por el pool registran un tenant nuevo por prueba. Los ids constantes
/// del proyecto (el operador de <c>OperatorQueuesApiTests</c> y <c>PlatformUsageApiTests</c>, el tenant de
/// <c>CustomerMediaPurgeTests</c>) van en pruebas con host propio.</para>
///
/// <para><b>Dobles.</b> La fábrica trae el Graph de mentira (<see cref="FakeMetaGraphHandler"/>) y el almacén de imágenes de plantilla
/// (<see cref="FakeTemplateImageStore"/>), que anotan lo que cada prueba hace, más los workers que las pruebas drenan a mano. Al
/// devolver el par se dejan como recién creados (<see cref="MessagingApiHarness.QepApiFactory.ResetTestDoubles"/>).</para>
/// </summary>
internal static class MessagingTestPool
{
    /// <summary>El tope de pares vivos para las pruebas: el <c>MaxParallelThreads</c> del ensamblado (MessagingApiHarness.cs).</summary>
    public const int Capacity = MessagingApiHarness.MaxParallelThreads;

    // Las bases de los pares, por cadena de conexión: lease.Database y FactoryFor las reconocen por ahí.
    private static readonly ConcurrentDictionary<string, (MessagingApiHarness.TestDatabase Database, MessagingApiHarness.QepApiFactory Factory)> Pairs =
        new(StringComparer.Ordinal);

    // La otra cadena de cada par: la cadena del par la suelta el pool al devolverlo, y ésta (la de las pruebas, o la del host) quedaba
    // ociosa hasta 300 s con conexiones del servidor compartido que nadie usaba. La suelta invalidateCaches.
    private static readonly ConcurrentDictionary<MessagingApiHarness.QepApiFactory, string> OtherConnections = new();

    private static readonly TestHostPool<MessagingApiHarness.QepApiFactory> Pool = new(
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

    private static void ReleaseOtherConnections(MessagingApiHarness.QepApiFactory factory)
    {
        if (OtherConnections.TryGetValue(factory, out var connectionString))
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        }
    }

    /// <summary>El host del par si <paramref name="connectionString"/> es la base de un par del pool; <c>null</c> si no. Lanza si ya
    /// se entregó en este préstamo: un préstamo da un solo host.</summary>
    public static MessagingApiHarness.QepApiFactory? HandOutFactory(string connectionString)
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

        return pair.Factory;
    }

    /// <summary>La base de un par, como la recibían los ayudantes con <c>StartDatabaseAsync</c>. No se dispone: es del pool.</summary>
    public static MessagingApiHarness.TestDatabase DatabaseOf(string connectionString) => Pairs[connectionString].Database;

    private static async Task<(string ConnectionString, MessagingApiHarness.QepApiFactory Factory)> CreatePairAsync(
        CancellationToken cancellationToken)
    {
        // La base la borra el pool al descartar el par: el TestDatabase no se dispone (OwnedByPool).
        var database = await MessagingApiHarness.StartPooledDatabaseAsync();
        database.OwnedByPool = true;
        var connectionString = database.GetConnectionString();
        var factory = new MessagingApiHarness.QepApiFactory(connectionString, pooled: true);
        OtherConnections[factory] = MessagingApiHarness.HostConnectionString(connectionString);
        Pairs[connectionString] = (database, factory);
        return (connectionString, factory);
    }
}

internal static class PooledLeaseExtensions
{
    extension(PooledLease lease)
    {
        /// <summary>La base del par, el mismo <see cref="MessagingApiHarness.TestDatabase"/> que daba <c>StartDatabaseAsync</c>.</summary>
        public MessagingApiHarness.TestDatabase Database => MessagingTestPool.DatabaseOf(lease.ConnectionString);
    }
}
