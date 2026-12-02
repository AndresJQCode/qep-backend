using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using static Modules.Integrations.IntegrationTests.IntegrationsApiHarness;

namespace Modules.Integrations.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Integrations corren solas (<see cref="IntegrationsTestPoolRunsAlone"/>): esperan ver el mismo par en el
/// préstamo siguiente, y con otras clases pidiendo pares a la vez eso dependería de lo que corra al lado. La mecánica genérica
/// (espera, descarte, línea base, triggers de inmutabilidad) la prueban <c>CustomersTestPoolTests</c>; acá va lo de este harness:
/// sus datos, sus secuencias, su base prestada, sus dobles de Zenvia, Meta, Instagram, Shopify y la API externa, y su cadena de
/// conexión.
/// </summary>
[CollectionDefinition(nameof(IntegrationsTestPoolRunsAlone), DisableParallelization = true)]
public sealed class IntegrationsTestPoolRunsAlone;

[Collection(nameof(IntegrationsTestPoolRunsAlone))]
public sealed class IntegrationsTestPoolTests
{
    // 53300 en Shopify (2026-11-30): un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso
    // es un host propio por hilo más los pares del pool (hasta 4 cada uno: el host sin workers y la conexión de la prueba), y
    // tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await IntegrationsTestPool.RentAsync();
        const int PairConnections = 4;
        var worstCase = (IntegrationsApiHarness.MaxParallelThreads * IntegrationsApiHarness.OwnHostConnections) + (IntegrationsTestPool.Capacity * PairConnections);

        await using var connection = new Npgsql.NpgsqlConnection(lease.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", connection);
        var maxConnections = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(IntegrationsApiHarness.MaxParallelThreads, IntegrationsTestPool.Capacity);
    }

    // Al devolver el par se sueltan las dos cadenas: la del host y la que la prueba usa para su SQL (otro pool de Npgsql, ocioso
    // hasta 300 s). Si no, cada par dejaba conexiones del servidor compartido abiertas sin que nadie las usara.
    [Fact]
    public async Task AReturnedPairKeepsNoConnectionOpen()
    {
        string used;
        string database;
        await using (var lease = await IntegrationsTestPool.RentAsync())
        {
            used = lease.ConnectionString;
            database = lease.Database.GetConnectionString();
            await using var connection = new Npgsql.NpgsqlConnection(database);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        await using var next = await IntegrationsTestPool.RentAsync();
        Assert.Equal(used, next.ConnectionString);

        var probe = new Npgsql.NpgsqlConnectionStringBuilder(database) { Pooling = false }.ConnectionString;
        await using var counter = new Npgsql.NpgsqlConnection(probe);
        await counter.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()", counter);
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALeaseDoesNotSeeTheConnectionsOfThePrevious()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var tenant = await RegisterTenantAsync(lease.Factory);
            await SeedConnectionAsync(lease.Factory, tenant.TenantId, "WhatsApp sede norte");

            Assert.Equal(1L, await CountAsync(lease.ConnectionString, "SELECT count(*) FROM integrations.connections"));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM integrations.connections"));
        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM integrations.connection_secrets"));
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

    // Ningún worker en el host del pool: las pruebas que esperan uno (los refrescos de token de Shopify e Instagram, el barrido de
    // instalaciones, el recifrado) siguen con host propio.
    [Fact]
    public async Task APooledHostRunsNoHostedService()
    {
        await using var lease = await RentAsync();

        // Queda uno solo, el servidor web mismo: WebApplicationBuilder agrega GenericWebHostService al construir el host, después
        // de ConfigureTestServices, y sin el TestServer no arranca. Ningún worker de la aplicación.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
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

    // Los dobles viven en la fábrica, y la fábrica del pool sirve a muchas pruebas: lo que una prueba les programó (status,
    // cuerpo, falla, reglas) o lo que anotaron no puede llegar a la siguiente.
    [Fact]
    public async Task TheTestDoublesOfOneLeaseStartCleanInTheNext()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var factory = lease.Factory;
            factory.ZenviaHandler.Status = HttpStatusCode.Unauthorized;
            factory.ZenviaHandler.Body = "zenvia-body-of-the-previous-lease";
            factory.ZenviaHandler.Throw = new HttpRequestException("from the previous lease");
            factory.MetaHandler.Respond("/me", HttpStatusCode.BadRequest, "{}");
            factory.MetaHandler.Throw = new HttpRequestException("from the previous lease");
            factory.InstagramHandler.Respond("/me", HttpStatusCode.BadRequest, "{}");
            factory.ShopifyHandler.ScriptHappyInstall("mi-tienda.myshopify.com", "shpat_previous");
            factory.ShopifyHandler.ScriptRefresh("mi-tienda.myshopify.com", "shpat_previous", "shprt_previous");
            factory.ExternalApiHandler.Status = HttpStatusCode.InternalServerError;
            factory.ExternalApiHandler.Body = "external-body-of-the-previous-lease";
            await SendThroughAsync(factory.ZenviaHandler, "https://zenvia.test/v2/channels");
            await SendThroughAsync(factory.InstagramHandler, "https://graph.instagram.com/v24.0/me");
            await SendThroughAsync(factory.ShopifyHandler, "https://mi-tienda.myshopify.com/admin/oauth/access_token", RefreshBody);
            await SendThroughAsync(factory.ExternalApiHandler, "https://api-clasic.qcode.co/ping");
        }

        await using var next = await RentTheSamePairAsync(used);
        var doubles = next.Factory;

        Assert.Equal(HttpStatusCode.OK, doubles.ZenviaHandler.Status);
        Assert.Equal("[]", doubles.ZenviaHandler.Body);
        Assert.Null(doubles.ZenviaHandler.Throw);
        Assert.Empty(doubles.ZenviaHandler.Requests);
        Assert.Null(doubles.MetaHandler.Throw);
        Assert.Empty(doubles.MetaHandler.Requests);
        Assert.Empty(doubles.InstagramHandler.Requests);
        Assert.Empty(doubles.ShopifyHandler.Requests);
        Assert.Equal(HttpStatusCode.OK, doubles.ExternalApiHandler.Status);
        Assert.Equal("{}", doubles.ExternalApiHandler.Body);
        Assert.Empty(doubles.ExternalApiHandler.Requests);

        // Sin reglas, cada doble responde lo de fábrica: Graph e Instagram un 200 "{}", Shopify un 404, también para el refresco
        // (sus reglas van en otra lista, la que se mira primero).
        Assert.Equal(HttpStatusCode.OK, await SendThroughAsync(doubles.MetaHandler, "https://graph.facebook.com/v24.0/me"));
        Assert.Equal(HttpStatusCode.OK, await SendThroughAsync(doubles.InstagramHandler, "https://graph.instagram.com/v24.0/me"));
        Assert.Equal(
            HttpStatusCode.NotFound,
            await SendThroughAsync(doubles.ShopifyHandler, "https://mi-tienda.myshopify.com/admin/oauth/access_token"));
        Assert.Equal(
            HttpStatusCode.NotFound,
            await SendThroughAsync(
                doubles.ShopifyHandler, "https://mi-tienda.myshopify.com/admin/oauth/access_token", RefreshBody));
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
        using (var client = CreateClient(lease.Factory, tenant.OwnerUserId, tenant.TenantId, ReadPermissions))
        {
            (await client.GetAsync(CatalogUrl(tenant.TenantId), Ct)).Dispose();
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

    private const string RefreshBody = "grant_type=refresh_token&refresh_token=shprt_previous";

    private static async Task<HttpStatusCode> SendThroughAsync(HttpMessageHandler handler, string url, string? body = null)
    {
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = new StringContent(body);
        }

        try
        {
            using var response = await invoker.SendAsync(request, Ct);
            return response.StatusCode;
        }
        catch (HttpRequestException)
        {
            // La falla programada (Throw) también cuenta como request anotado.
            return 0;
        }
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
