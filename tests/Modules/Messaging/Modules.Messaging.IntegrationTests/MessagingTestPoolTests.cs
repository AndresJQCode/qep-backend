using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Messaging.Infrastructure.ScheduledMessages;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Messaging corren solas (<see cref="MessagingTestPoolRunsAlone"/>): esperan ver el mismo par en el
/// préstamo siguiente, y con otras clases pidiendo pares a la vez eso dependería de lo que corra al lado. La mecánica genérica
/// (espera, descarte, línea base, triggers de inmutabilidad) la prueban <c>CustomersTestPoolTests</c>; acá va lo de este harness:
/// sus datos, sus secuencias, sus workers drenados a mano, sus dobles y cómo sus ayudantes reciben el host del par.
/// </summary>
[CollectionDefinition(nameof(MessagingTestPoolRunsAlone), DisableParallelization = true)]
public sealed class MessagingTestPoolRunsAlone;

[Collection(nameof(MessagingTestPoolRunsAlone))]
public sealed class MessagingTestPoolTests
{
    // 53300 en Shopify (2026-11-30): un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso
    // es un host propio por hilo más los pares del pool (hasta 4 cada uno: el host sin workers y la conexión de la prueba), y
    // tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await MessagingTestPool.RentAsync();
        const int PairConnections = 4;
        var worstCase = (MessagingApiHarness.MaxParallelThreads * MessagingApiHarness.OwnHostConnections) + (MessagingTestPool.Capacity * PairConnections);

        await using var connection = new Npgsql.NpgsqlConnection(lease.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", connection);
        var maxConnections = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(MessagingApiHarness.MaxParallelThreads, MessagingTestPool.Capacity);
    }

    // Al devolver el par se sueltan las dos cadenas: la del host y la que la prueba usa para su SQL (otro pool de Npgsql, ocioso
    // hasta 300 s). Si no, cada par dejaba conexiones del servidor compartido abiertas sin que nadie las usara.
    [Fact]
    public async Task AReturnedPairKeepsNoConnectionOpen()
    {
        string used;
        string database;
        await using (var lease = await MessagingTestPool.RentAsync())
        {
            used = lease.ConnectionString;
            database = lease.Database.GetConnectionString();
            await using var connection = new Npgsql.NpgsqlConnection(database);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        await using var next = await MessagingTestPool.RentAsync();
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
    public async Task ALeaseDoesNotSeeTheConversationsOfThePrevious()
    {
        string used;
        Guid tenantId;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var tenant = await RegisterTenantAsync(lease.Factory);
            tenantId = tenant.TenantId;
            await EnableMessagingAsync(lease.ConnectionString, tenantId);
            var connectionId = await SeedWhatsAppConnectionAsync(lease.Factory, tenantId, "Ventas", "111", "222");
            await SeedConversationAsync(lease.Factory, tenantId, connectionId, "573001234567");
            Assert.Equal(1L, await CountAsync(lease.ConnectionString, "SELECT count(*) FROM messaging.conversations"));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await CountAsync(next.ConnectionString, "SELECT count(*) FROM messaging.conversations"));
        Assert.Equal(0L, await CountAsync(
            next.ConnectionString, "SELECT count(*) FROM tenancy.tenants WHERE id = @id", ("id", tenantId)));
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

    // Con el cupo de hosts propios lleno, la siguiente base propia espera a que se disponga una, y los pares del pool siguen
    // saliendo: su host no corre workers y no toma cupo (tarjeta 922).
    [Fact]
    public async Task AnOwnDatabaseWaitsForASlotAndALeaseDoesNot()
    {
        var held = new List<TestDatabase>();
        Task<TestDatabase>? next = null;
        Task<PooledLease>? lease = null;
        try
        {
            for (var taken = 0; taken < MessagingApiHarness.OwnHostCapacity; taken++)
            {
                held.Add(await StartDatabaseAsync());
            }

            next = StartDatabaseAsync();
            lease = RentAsync();

            Assert.Same(lease, await Task.WhenAny(lease, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
            // Sin el cupo, el clon sale en menos de un segundo; con él no sale nunca mientras las cuatro sigan vivas, así que el
            // plazo no puede poner la prueba en rojo por una máquina lenta.
            Assert.NotSame(next, await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(10), Ct)));

            await held[0].DisposeAsync();

            Assert.Same(next, await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
        }
        finally
        {
            foreach (var database in held)
            {
                await database.DisposeAsync();
            }

            if (next is not null)
            {
                await (await next).DisposeAsync();
            }

            if (lease is not null)
            {
                await (await lease).DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task APooledHostRunsNoHostedServiceButItsWorkersStillDrain()
    {
        await using var lease = await RentAsync();

        // Queda el servidor web mismo (WebApplicationBuilder agrega GenericWebHostService después de ConfigureTestServices).
        // Ningún worker de la aplicación; el limitador lo libera RateLimiterRelease (tests/Shared), que no es un IHostedService.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName).Order(StringComparer.Ordinal));

        // Las pruebas drenan los workers a mano: en el host del pool también, aunque no estén registrados.
        await DrainDeliveriesAsync(lease.Factory);
        await DrainScheduledMessagesAsync(lease.Factory);
        await DrainCampaignsAsync(lease.Factory);
        await DrainMediaAsync(lease.Factory);
        await DrainPurgeAsync(lease.Factory);
        await DrainCoexistenceEventsAsync(lease.Factory);
        await DrainHistorySyncRequestsAsync(lease.Factory);
    }

    // Un worker guarda estado entre pasadas (ScheduledMessageWorker recuerda cuándo purgó): dentro de un préstamo es el mismo, como
    // en un host propio, y el préstamo siguiente recibe uno nuevo.
    [Fact]
    public async Task AWorkerLastsTheLeaseAndTheNextLeaseGetsANewOne()
    {
        string used;
        ScheduledMessageWorker first;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            first = lease.Factory.Worker<ScheduledMessageWorker>();
            Assert.Same(first, lease.Factory.Worker<ScheduledMessageWorker>());
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.NotSame(first, next.Factory.Worker<ScheduledMessageWorker>());
    }

    // Los ayudantes de las clases arman su fixture con FactoryFor(database.GetConnectionString()): sobre la base de un préstamo les
    // toca el host del par, una sola vez; sobre una base propia, un host nuevo.
    [Fact]
    public async Task FactoryForHandsOutTheLeasedHostOncePerLease()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            Assert.Same(lease.Factory, FactoryFor(lease.Database.GetConnectionString()));
            Assert.Throws<InvalidOperationException>(() => FactoryFor(lease.ConnectionString));
        }

        await using var next = await RentTheSamePairAsync(used);
        Assert.Same(next.Factory, FactoryFor(next.ConnectionString));

        await using var own = await StartDatabaseAsync();
        using var ownFactory = FactoryFor(own.GetConnectionString());
        Assert.False(ownFactory.Pooled);
    }

    // Casi todas las pruebas cierran el host al terminar (using var host = f.Factory, o el Dispose de su fixture): sobre el del par
    // eso no puede cerrarlo, o la prueba siguiente que lo reciba lo encontraría muerto.
    [Fact]
    public async Task ATestThatDisposesItsHostLeavesThePairServing()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            using var host = FactoryFor(lease.ConnectionString);
        }

        await using var next = await RentTheSamePairAsync(used);
        using var client = CreateClient(next.Factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        using var response = await client.GetAsync("/api/v1/departments", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Los dobles del harness viven en la fábrica (QepApiFactory) y la fábrica vive todo el ensamblado: lo que una prueba arma o
    // anota en uno no puede llegarle a la siguiente que reciba el mismo par.
    [Fact]
    public async Task TheTestDoublesOfOneLeaseStartCleanInTheNext()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var factory = lease.Factory;
            factory.MetaHandler.Respond("/v24.0/", HttpStatusCode.BadRequest, FakeMetaGraphHandler.GraphError(100));
            using (var graph = new HttpClient(factory.MetaHandler, disposeHandler: false))
            {
                (await graph.GetAsync(new Uri("https://graph.facebook.com/v24.0/me"), Ct)).Dispose();
            }

            factory.MetaHandler.Throw = new HttpRequestException("Armed by a previous lease.");
            factory.TemplateImages.Seed(Guid.CreateVersion7(), [1, 2, 3]);
            factory.TemplateImages.PublishFailure = new InvalidOperationException("Armed by a previous lease.");
            factory.TemplateImages.ReleaseFailure = new InvalidOperationException("Armed by a previous lease.");
        }

        await using var next = await RentTheSamePairAsync(used);
        var nextFactory = next.Factory;

        Assert.Empty(nextFactory.MetaHandler.Requests);
        Assert.Null(nextFactory.MetaHandler.Throw);
        Assert.Empty(nextFactory.TemplateImages.Files);
        Assert.Null(nextFactory.TemplateImages.PublishFailure);
        Assert.Null(nextFactory.TemplateImages.ReleaseFailure);

        // Sin la regla del préstamo anterior, Graph de mentira vuelve a responder 200 "{}".
        using var graphAgain = new HttpClient(nextFactory.MetaHandler, disposeHandler: false);
        using var answer = await graphAgain.GetAsync(new Uri("https://graph.facebook.com/v24.0/me"), Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
    }

    // Un host del pool vive todo el ensamblado: un cliente que WebApplicationFactory guarda en su lista (_clients) no se suelta
    // hasta que el host se cierra. Las pruebas crean sus clientes con los ayudantes del harness (CreateClient, RegisterTenantAsync,
    // CreateExternalClient), así que son esos los que no pueden registrarlos.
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
        using (var reader = CreateClient(lease.Factory, tenant.OwnerUserId, tenant.TenantId, ReadPermissions))
        {
            (await reader.GetAsync(ConversationsUrl(tenant.TenantId), Ct)).Dispose();
        }

        using (var external = CreateExternalClient(lease.Factory, null))
        {
            (await external.GetAsync(ExternalConnectionsUrl, Ct)).Dispose();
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
