using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Automations.Application;
using Modules.Automations.Infrastructure.Engine;
using Modules.Messaging.Application;
using Npgsql;
using static Modules.Automations.IntegrationTests.AutomationsApiHarness;

namespace Modules.Automations.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Automations corren solas (<see cref="AutomationsTestPoolRunsAlone"/>): esperan ver el mismo par en el
/// préstamo siguiente, y con otras clases pidiendo pares a la vez eso dependería de lo que corra al lado. La mecánica genérica
/// (espera, descarte, línea base, triggers de inmutabilidad) la prueban <c>CustomersTestPoolTests</c>; acá va lo de este harness: sus
/// datos, sus secuencias, los workers que las pruebas drenan a mano, el host que entrega <see cref="FactoryFor"/>, los servicios que una
/// prueba cambia por préstamo (<see cref="QepApiFactory.Replace{T}"/>) y sus dobles.
/// </summary>
[CollectionDefinition(nameof(AutomationsTestPoolRunsAlone), DisableParallelization = true)]
public sealed class AutomationsTestPoolRunsAlone;

[Collection(nameof(AutomationsTestPoolRunsAlone))]
public sealed class AutomationsTestPoolTests
{
    // 53300 en Shopify (2026-11-30): un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso
    // es un host propio por hilo más los pares del pool (hasta 4 cada uno: el host sin workers y la conexión de la prueba), y
    // tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await AutomationsTestPool.RentAsync();
        const int PairConnections = 4;
        var worstCase = (AutomationsApiHarness.MaxParallelThreads * AutomationsApiHarness.OwnHostConnections) + (AutomationsTestPool.Capacity * PairConnections);

        await using var connection = new Npgsql.NpgsqlConnection(lease.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", connection);
        var maxConnections = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(AutomationsApiHarness.MaxParallelThreads, AutomationsTestPool.Capacity);
    }

    // Al devolver el par se sueltan las dos cadenas: la del host y la que la prueba usa para su SQL (otro pool de Npgsql, ocioso
    // hasta 300 s). Si no, cada par dejaba conexiones del servidor compartido abiertas sin que nadie las usara.
    [Fact]
    public async Task AReturnedPairKeepsNoConnectionOpen()
    {
        string used;
        string database;
        await using (var lease = await AutomationsTestPool.RentAsync())
        {
            used = lease.ConnectionString;
            database = lease.Database.GetConnectionString();
            await using var connection = new Npgsql.NpgsqlConnection(database);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        await using var next = await AutomationsTestPool.RentAsync();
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
    public async Task ALeaseDoesNotSeeTheChatbotsOfThePrevious()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var tenant = await RegisterTenantAsync(lease.Factory);
            await EnableAutomationsAsync(lease.ConnectionString, tenant.TenantId);
            using var client = CreateClient(lease.Factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
            var connectionId = await SeedWhatsAppConnectionAsync(lease.Factory, tenant.TenantId, "Ventas", "111", "222");
            await PublishChatbotAsync(client, tenant.TenantId, Flows.Handoff, connectionId);

            Assert.Equal(1L, await CountAsync(lease.ConnectionString, "SELECT count(*) FROM automations.chatbots"));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM automations.chatbots"));
        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM automations.chatbot_versions"));
        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM integrations.connections"));
        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM tenancy.tenants"));
    }

    // La plantilla trae las secuencias de todos los módulos: cada una tiene que volver a dar, en el préstamo siguiente, el mismo primer
    // valor.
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

    // Ningún worker corre solo en el host del pool, pero los que las pruebas drenan a mano (la ingesta de Mensajería, la copia de medios
    // y el motor con sus barridos) siguen sirviendo: se crean aparte, con los servicios del host.
    [Fact]
    public async Task APooledHostRunsNoHostedServiceButItsWorkersStillDrain()
    {
        await using var lease = await RentAsync();

        // Queda uno solo, el servidor web mismo: WebApplicationBuilder agrega GenericWebHostService al construir el host, después de
        // ConfigureTestServices, y sin él el TestServer no arranca. Ningún worker de la aplicación.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
        await DrainDeliveriesAsync(lease.Factory);
        await DrainMediaAsync(lease.Factory);
        await DrainAutomationsAsync(lease.Factory);
        await SweepAutomationsAsync(lease.Factory, DateTimeOffset.UtcNow);
        await SweepSimulationsAsync(lease.Factory, DateTimeOffset.UtcNow);
    }

    // Un worker drenado a mano es el mismo durante todo el préstamo y nuevo en el siguiente: no arrastra nada de la prueba anterior.
    [Fact]
    public async Task AWorkerLastsTheLeaseAndTheNextLeaseGetsANewOne()
    {
        AutomationInboxWorker first;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            first = lease.Factory.Worker<AutomationInboxWorker>();
            Assert.Same(first, lease.Factory.Worker<AutomationInboxWorker>());
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.NotSame(first, next.Factory.Worker<AutomationInboxWorker>());
    }

    // Los ayudantes de las clases piden el host con FactoryFor(database.GetConnectionString()): sobre la base de un préstamo es el host
    // del par, una sola vez. Un segundo pedido lanza, porque la prueba esperaría dos hosts y recibiría el mismo.
    [Fact]
    public async Task FactoryForHandsOutTheLeasedHostOncePerLease()
    {
        await using var lease = await RentAsync();

        Assert.Same(lease.Factory, FactoryFor(lease.Database.GetConnectionString()));
        Assert.Throws<InvalidOperationException>(() => FactoryFor(lease.Database.GetConnectionString()));
    }

    // Otra configuración del host no se puede pedir sobre la base de un préstamo: el host del par ya está armado con la de siempre.
    [Fact]
    public async Task FactoryForWithAnotherConfigurationOverAPooledDatabaseThrows()
    {
        await using var lease = await RentAsync();

        Assert.Throws<InvalidOperationException>(() => FactoryFor(lease.Database.GetConnectionString(), enqueueAutomation: false));
    }

    // Las conexiones «API externa» de mentira (FakeExternalApis) llegan al host del par por préstamo, y se van con él.
    [Fact]
    public async Task TheFakeExternalApisOfALeaseDoNotReachTheNext()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var factory = FactoryFor(lease.Database.GetConnectionString(), FakeExternalApis.WithAnnexA());
            Assert.Equal([AnnexA.CustomersApi, AnnexA.ServiceOrdersApi], (await ExternalApisAsync(factory)).Select(api => api.Id));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Empty(await ExternalApisAsync(next.Factory));
    }

    // Lo que antes pedía un host derivado (WithWebHostBuilder con un notificador que graba) ahora es un reemplazo del préstamo: el host
    // del par lo resuelve hasta que el par vuelve, y el siguiente préstamo recibe el servicio real.
    [Fact]
    public async Task AReplacedServiceLastsOnlyItsLease()
    {
        var notifier = new SilentNotifier();
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            lease.Factory.Replace<IMessagingNotifier>(notifier);
            using var scope = lease.Factory.Services.CreateScope();
            Assert.Same(notifier, scope.ServiceProvider.GetRequiredService<IMessagingNotifier>());
        }

        await using var next = await RentTheSamePairAsync(used);
        using var nextScope = next.Factory.Services.CreateScope();

        Assert.Equal("PgMessagingNotifier", nextScope.ServiceProvider.GetRequiredService<IMessagingNotifier>().GetType().Name);
    }

    // Decorate envuelve el servicio real del host del par (los adaptadores de datos y del CRM lo usan con el directorio de clientes y
    // las entradas de Customers y Pipeline) y, como Replace, sólo durante su préstamo.
    [Fact]
    public async Task ADecoratedServiceWrapsTheRealOneOnlyForItsLease()
    {
        var notifier = new SilentNotifier();
        IMessagingNotifier? wrapped = null;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            lease.Factory.Decorate<IMessagingNotifier>((_, real) =>
            {
                wrapped = real;
                return notifier;
            });
            using var scope = lease.Factory.Services.CreateScope();
            Assert.Same(notifier, scope.ServiceProvider.GetRequiredService<IMessagingNotifier>());
            Assert.Equal("PgMessagingNotifier", wrapped?.GetType().Name);
        }

        await using var next = await RentTheSamePairAsync(used);
        using var nextScope = next.Factory.Services.CreateScope();

        Assert.Equal("PgMessagingNotifier", nextScope.ServiceProvider.GetRequiredService<IMessagingNotifier>().GetType().Name);
    }

    // En un host propio, las conexiones «API externa» del constructor (new QepApiFactory(cs, apis)) pasan por el mismo reemplazo: un
    // Replace posterior gana, en vez de quedar pisado sin aviso por un registro aparte.
    [Fact]
    public async Task OnAnOwnHostAReplaceWinsOverTheConstructorExternalApis()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), FakeExternalApis.WithAnnexA());
        Assert.Equal(2, (await ExternalApisAsync(factory)).Count);

        factory.Replace<IAutomationExternalApis>(new FakeExternalApis());

        Assert.Empty(await ExternalApisAsync(factory));
    }

    // Las pruebas cierran el host con using (using var factory = FactoryFor(…), el Dispose de un fixture): el del pool no se cierra, y
    // el par sigue sirviendo al préstamo siguiente.
    [Fact]
    public async Task ATestThatDisposesItsHostLeavesThePairServing()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            using var factory = FactoryFor(lease.Database.GetConnectionString());
        }

        await using var next = await RentTheSamePairAsync(used);

        var tenant = await RegisterTenantAsync(next.Factory);
        Assert.NotEqual(Guid.Empty, tenant.TenantId);
    }

    // Las pruebas que pasaron al pool siguen usando la base como antes (var database = lease.Database; … GetConnectionString()). Esa
    // base es del pool: si una prueba la dispone, no se borra y el par sigue sirviendo.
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

    // Los dobles de la fábrica anotan lo que hizo cada prueba: Graph (reglas, requests, falla armada), la API externa del bloque HTTP
    // (reglas y requests) y el Storage de los archivos del bloque «Mensaje».
    [Fact]
    public async Task TheTestDoublesOfOneLeaseStartCleanInTheNext()
    {
        var tenantId = Guid.CreateVersion7();
        Guid fileId;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var factory = lease.Factory;
            factory.MetaHandler.Respond("/me", HttpStatusCode.BadRequest, "{}");
            factory.MetaHandler.Throw = new HttpRequestException("armed");
            factory.ExternalApi.Respond("^/customers", HttpStatusCode.OK, "[]");
            fileId = (await factory.Media.OpenUploadAsync(tenantId, "a.jpg", "image/jpeg", 10, 100, Ct)).FileId;
            await factory.Media.CompleteAsync(tenantId, fileId, Ct);
            Assert.Single(await factory.Media.ResolveAsync(tenantId, [fileId], Ct));
            using var client = new HttpClient(factory.ExternalApi, disposeHandler: false);
            (await client.GetAsync(new Uri("https://api.test/customers"), Ct)).Dispose();
            Assert.Single(factory.ExternalApi.Requests);
        }

        await using var next = await RentTheSamePairAsync(used);
        var nextFactory = next.Factory;

        Assert.Null(nextFactory.MetaHandler.Throw);
        Assert.Empty(nextFactory.MetaHandler.Requests);
        using (var graph = new HttpClient(nextFactory.MetaHandler, disposeHandler: false))
        using (var me = await graph.GetAsync(new Uri("https://graph.test/me"), Ct))
        {
            // Sin la regla de la prueba anterior: lo que no coincide responde 200 "{}".
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        using (var api = new HttpClient(nextFactory.ExternalApi, disposeHandler: false))
        using (var customers = await api.GetAsync(new Uri("https://api.test/customers"), Ct))
        {
            // Sin la regla de la prueba anterior: lo que no coincide responde 404.
            Assert.Equal(HttpStatusCode.NotFound, customers.StatusCode);
        }

        Assert.Single(nextFactory.ExternalApi.Requests);
        Assert.Empty(await nextFactory.Media.ResolveAsync(tenantId, [fileId], Ct));
        Assert.Equal(ChatbotMediaState.NotFound, (await nextFactory.Media.CompleteAsync(tenantId, fileId, Ct)).State);
    }

    // La limpieza del pool suelta las conexiones de la cadena del par (NpgsqlConnection.ClearPool). El host fija MaxPoolSize en la suya:
    // la cadena del par tiene que ser esa misma, o el pool soltaría las de las pruebas y dejaría las del host.
    [Fact]
    public async Task ThePairConnectionStringIsTheOneOfTheHost()
    {
        await using var lease = await RentAsync();

        Assert.Equal(
            lease.ConnectionString,
            lease.Factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:QepDatabase"]);
    }

    // Un host del pool vive todo el ensamblado: un cliente que WebApplicationFactory guarda en su lista (_clients) no se suelta hasta
    // que el host se cierra. Casi todas las pruebas crean sus clientes con el ayudante del harness (RegisterTenantAsync y CreateClient),
    // así que es ese el que no puede registrarlos.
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
            (await client.GetAsync(AutomationsUrl(tenant.TenantId) + "/chatbots", Ct)).Dispose();
        }

        Assert.Equal(before, tracked.Count);
    }

    private static async Task<IReadOnlyList<ExternalApiRef>> ExternalApisAsync(QepApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAutomationExternalApis>().ListAsync(Guid.CreateVersion7(), Ct);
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

    private sealed class SilentNotifier : IMessagingNotifier
    {
        public Task ConversationChangedAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task InboundMessageAsync(Guid tenantId, Guid conversationId, Guid messageId, Guid? assignedMemberId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private static class Flows
    {
        public const string Handoff = """
            { "schema": 1, "start": { "firstNodeId": "h1" }, "variables": [],
              "nodes": [ { "id": "h1", "kind": "handoff", "title": "Asesor", "text": null } ] }
            """;
    }
}
