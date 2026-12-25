using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Siigo corren solas (<see cref="SiigoTestPoolRunsAlone"/>): esperan ver el mismo par en el préstamo
/// siguiente, y con otras clases pidiendo pares a la vez eso dependería de lo que corra al lado. La mecánica genérica (espera,
/// descarte, línea base, triggers de inmutabilidad) la prueban <c>CustomersTestPoolTests</c>; acá va lo de este harness: sus datos,
/// sus secuencias, su base prestada, el doble de Siigo de cada préstamo, el host que se entrega una vez por préstamo, el worker de
/// las tandas y su cadena de conexión.
/// </summary>
[CollectionDefinition(nameof(SiigoTestPoolRunsAlone), DisableParallelization = true)]
public sealed class SiigoTestPoolRunsAlone;

[Collection(nameof(SiigoTestPoolRunsAlone))]
public sealed class SiigoTestPoolTests
{
    // 53300 en Shopify (2026-11-30): un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso
    // es un host propio por hilo más los pares del pool (hasta 4 cada uno: el host sin workers y la conexión de la prueba), y
    // tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await SiigoTestPool.RentAsync();
        const int PairConnections = 4;
        var worstCase = (SiigoApiHarness.MaxParallelThreads * SiigoApiHarness.OwnHostConnections) + (SiigoTestPool.Capacity * PairConnections);

        await using var connection = new Npgsql.NpgsqlConnection(lease.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", connection);
        var maxConnections = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(SiigoApiHarness.MaxParallelThreads, SiigoTestPool.Capacity);
    }

    // Al devolver el par se sueltan las dos cadenas: la del host y la que la prueba usa para su SQL (otro pool de Npgsql, ocioso
    // hasta 300 s). Si no, cada par dejaba conexiones del servidor compartido abiertas sin que nadie las usara.
    [Fact]
    public async Task AReturnedPairKeepsNoConnectionOpen()
    {
        string used;
        string database;
        await using (var lease = await SiigoTestPool.RentAsync())
        {
            used = lease.ConnectionString;
            database = lease.Database.GetConnectionString();
            await using var connection = new Npgsql.NpgsqlConnection(database);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        await using var next = await SiigoTestPool.RentAsync();
        Assert.Equal(used, next.ConnectionString);

        var probe = new Npgsql.NpgsqlConnectionStringBuilder(database) { Pooling = false }.ConnectionString;
        await using var counter = new Npgsql.NpgsqlConnection(probe);
        await counter.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()", counter);
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    private const string SiigoAuthUrl = "https://api.siigo.com/auth";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALeaseDoesNotSeeTheConnectionsOfThePrevious()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var tenant = await RegisterTenantAsync(lease.Factory);
            await EnableInvoicingAsync(lease.Database.GetConnectionString(), tenant.TenantId);
            await LinkSiigoConnectionAsync(lease.Factory, tenant.TenantId, "Siigo principal");

            Assert.Equal(1L, await CountAsync(lease.ConnectionString, "SELECT count(*) FROM integrations.connections"));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM integrations.connections"));
        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM tenancy.tenants"));
    }

    // La plantilla trae las secuencias de todos los módulos: cada una tiene que volver a dar, en el préstamo siguiente, el mismo
    // primer valor.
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

    // Ningún worker en el host del pool, pero el de las tandas se sigue corriendo a mano (DrainAsync), como antes, cuando su
    // intervalo de una hora lo dejaba quieto durante la prueba.
    [Fact]
    public async Task APooledHostRunsNoHostedServiceButTheBatchWorkerStillDrains()
    {
        await using var lease = await RentAsync();

        // Queda uno solo, el servidor web mismo: WebApplicationBuilder agrega GenericWebHostService al construir el host, después
        // de ConfigureTestServices, y sin el TestServer no arranca. Ningún worker de la aplicación.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
        await BatchWorkerOf(lease.Factory).DrainAsync(Ct);
    }

    // Los ayudantes de las pruebas (ArrangeAsync) arman su doble de Siigo y piden el host con FactoryFor: sobre una base prestada,
    // el host del par, una sola vez por préstamo, y el cliente de Siigo de ese host habla con el doble que pidió la prueba.
    [Fact]
    public async Task FactoryForHandsOutTheLeasedHostOncePerLeaseWithTheTestSiigo()
    {
        await using var lease = await RentAsync();
        var siigo = new FakeSiigoApi();

        var factory = FactoryFor(lease.Database.GetConnectionString(), siigo);

        Assert.Same(lease.Factory, factory);
        await SendToSiigoAsync(factory);
        Assert.Equal(1, siigo.CallsTo("/auth"));
        Assert.Throws<InvalidOperationException>(() => FactoryFor(lease.Database.GetConnectionString(), new FakeSiigoApi()));
    }

    // El doble de Siigo es de la prueba: lo que le programó o lo que anotó no llega al préstamo siguiente, que habla con otro.
    [Fact]
    public async Task TheSiigoOfOneLeaseDoesNotReachTheNext()
    {
        string used;
        var previous = new FakeSiigoApi();
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var factory = FactoryFor(lease.Database.GetConnectionString(), previous);
            await SendToSiigoAsync(factory);
        }

        await using var next = await RentTheSamePairAsync(used);
        var current = FactoryFor(next.Database.GetConnectionString(), new FakeSiigoApi());
        await SendToSiigoAsync(current);

        Assert.Equal(1, previous.CallsTo("/auth"));
        Assert.NotSame(previous, current.Siigo);
        Assert.Equal(1, current.Siigo.CallsTo("/auth"));
    }

    // Las pruebas disponen su mundo (InvoicingWorld.Dispose, que dispone el host): sobre el host del pool eso no lo cierra, y el par
    // vuelve a servir.
    [Fact]
    public async Task ATestThatDisposesItsHostLeavesThePairServing()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            using var factory = FactoryFor(lease.Database.GetConnectionString(), new FakeSiigoApi());
            await RegisterTenantAsync(factory);
        }

        await using var next = await RentTheSamePairAsync(used);

        await RegisterTenantAsync(next.Factory);
        Assert.Equal(1L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM tenancy.tenants"));
    }

    // La limpieza del pool suelta las conexiones de la cadena del par (NpgsqlConnection.ClearPool). El host fija MaxPoolSize en la
    // suya: la cadena del par tiene que ser esa misma, o el pool soltaría las de las pruebas y dejaría las del host.
    [Fact]
    public async Task ThePairConnectionStringIsTheOneOfTheHost()
    {
        await using var lease = await RentAsync();

        Assert.Equal(
            lease.ConnectionString,
            lease.Factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:QepDatabase"]);
    }

    // Las pruebas que pasaron al pool siguen usando la base como antes (var database = lease.Database; … GetConnectionString()).
    // Esa base es del pool: si una prueba la dispone, no se borra y el par sigue sirviendo.
    [Fact]
    public async Task DisposingTheLeasedDatabaseLeavesThePairServing()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            await lease.Database.DisposeAsync();
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await CountAsync(next.Database.GetConnectionString(), "SELECT count(*) FROM tenancy.tenants"));
    }

    // Un host del pool vive todo el ensamblado: un cliente que WebApplicationFactory guarda en su lista (_clients) no se suelta
    // hasta que el host se cierra. Casi todas las pruebas crean sus clientes con el ayudante del harness (RegisterTenantAsync y
    // CreateClient), así que es ese el que no puede registrarlos.
    [Fact]
    public async Task ALeaseClientIsNotTrackedByTheFactory()
    {
        await using var lease = await RentAsync();
        var tracked = TrackedClients(lease.Factory);
        var before = tracked.Count;

        using (var client = lease.CreateClient())
        {
            (await client.GetAsync("/api/v1/departments", Ct)).Dispose();
        }

        var tenant = await RegisterTenantAsync(lease.Factory);
        using (var client = CreateClient(lease.Factory, tenant.OwnerUserId, tenant.TenantId, SeedPermissions))
        {
            (await client.GetAsync($"/api/v1/tenants/{tenant.TenantId}/companies", Ct)).Dispose();
        }

        Assert.Equal(before, tracked.Count);
    }

    // Los libres se prestan en LIFO y estas pruebas corren solas: el siguiente préstamo es el mismo par, ya limpio. Si fuera otro,
    // la limpieza falló y el par se descartó, y la prueba no estaría mirando lo que dejó el anterior.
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

    // Por el cliente nombrado «siigo» del host, como lo usa SiigoApiClient: llega al doble que el host tenga en ese momento.
    private static async Task SendToSiigoAsync(QepApiFactory factory)
    {
        using var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient("siigo");
        using var response = await client.PostAsync(SiigoAuthUrl, content: null, Ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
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
