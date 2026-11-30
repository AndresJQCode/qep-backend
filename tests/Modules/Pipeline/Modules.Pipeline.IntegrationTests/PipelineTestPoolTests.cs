using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Pipeline.Application;
using Npgsql;
using static Modules.Pipeline.IntegrationTests.PipelineApiHarness;

namespace Modules.Pipeline.IntegrationTests;

/// <summary>
/// Las pruebas del pool de Pipeline corren solas (<see cref="PipelineTestPoolRunsAlone"/>): esperan ver el mismo par en el
/// préstamo siguiente, y con otras clases pidiendo pares a la vez eso dependería de lo que corra al lado. La mecánica genérica
/// (espera, descarte, línea base, triggers de inmutabilidad) la prueban <c>CustomersTestPoolTests</c>; acá va lo de este harness:
/// sus datos, sus secuencias, su base prestada, el drenaje a mano de los eventos de Quotations y su cadena de conexión.
/// </summary>
[CollectionDefinition(nameof(PipelineTestPoolRunsAlone), DisableParallelization = true)]
public sealed class PipelineTestPoolRunsAlone;

[Collection(nameof(PipelineTestPoolRunsAlone))]
public sealed class PipelineTestPoolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALeaseDoesNotSeeThePipelinesOfThePrevious()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            var tenant = await RegisterTenantAsync(lease.Factory);
            await EnablePipelineAsync(lease.ConnectionString, tenant.TenantId);
            using (var scope = lease.Factory.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<IPipelineProvisioner>().EnsureAsync(tenant.TenantId, Ct);
            }

            Assert.Equal(1L, await ScalarAsync(lease.ConnectionString, "SELECT count(*) FROM pipeline.pipelines"));
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM pipeline.pipelines"));
        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM pipeline.stages"));
        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM tenancy.tenants"));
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

    // Ningún worker en el host del pool, pero el procesador de los eventos de Quotations sigue registrado: las pruebas lo drenan a
    // mano (DrainQuotationEventsAsync), igual que antes, cuando el harness sacaba sólo QuotationEventsWorker.
    [Fact]
    public async Task APooledHostRunsNoHostedServiceButTheQuotationEventsStillDrain()
    {
        await using var lease = await RentAsync();

        // Queda uno solo, el servidor web mismo: WebApplicationBuilder agrega GenericWebHostService al construir el host, después
        // de ConfigureTestServices, y sin el TestServer no arranca. Ningún worker de la aplicación.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
        await DrainQuotationEventsAsync(lease.Factory);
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

        Assert.Equal(0L, await ScalarAsync(next.Database.GetConnectionString(), "SELECT count(*) FROM tenancy.tenants"));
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
            (await client.GetAsync(PipelineUrl(tenant.TenantId), Ct)).Dispose();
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

    private static async Task<long> ScalarAsync(string connectionString, string sql)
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
