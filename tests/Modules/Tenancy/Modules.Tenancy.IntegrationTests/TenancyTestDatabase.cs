using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

// Las clases comparten un servidor de Postgres (ver StartServerAsync): este tope es el que dimensiona su
// max_connections. Mismo valor que QuotationsApiHarness.
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Tenancy.IntegrationTests.TenancyTestDatabase.MaxParallelThreads)]

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Un solo contenedor de Postgres por ensamblado, con una plantilla ya migrada: cada prueba clona la plantilla
/// (<c>CREATE DATABASE … TEMPLATE</c>) y su host sólo comprueba que no hay migraciones pendientes. Las pruebas
/// de migración y de persistencia que migran desde cero piden una base vacía en el mismo servidor
/// (<see cref="StartEmptyDatabaseAsync"/>). Copia de <c>QuotationsApiHarness</c>: no hay un proyecto de
/// pruebas compartido donde ponerlo.
/// </summary>
internal static class TenancyTestDatabase
{
    /// <summary>Las pruebas que corren a la vez (<c>CollectionBehavior</c>, arriba) y el cupo del pool.</summary>
    public const int MaxParallelThreads = 16;

    /// <summary>Las conexiones de un host propio en el peor caso: 45 a 47 medidas al arrancar (2026-11-30), con un pool de Npgsql
    /// sin un tope menor (los inicializadores de cada módulo corren a la vez y lo dejan lleno hasta que el host se cierra).</summary>
    public const int OwnHostConnections = 48;

    /// <summary>Los hosts propios vivos a la vez (<see cref="OwnHostSlots"/>): cada base propia toma un cupo mientras vive. Con 16
    /// hilos eran hasta 16 arranques simultáneos de un host con todos sus workers, y 13 pruebas vencían el <c>HttpClient</c> de
    /// 100 s (suite del 2026-11-30). Con 4: 4 × 48 conexiones + 16 pares × 4 = 256 de 900, y la CPU de cuatro arranques; los otros
    /// hilos siguen con las pruebas del pool. Tres fixtures de clase guardan su base toda la clase (<c>CachedAuthorizationTests</c>,
    /// <c>TenantModulesApiTests</c>, <c>WarehouseRoleTemplatesTests</c>) y dos de ellas piden otra base dentro de una prueba: el
    /// cupo tiene que ser mayor que los fixtures que guardan una, o esas pruebas esperarían para siempre.</summary>
    public const int OwnHostCapacity = 4;

    private const string TemplateDatabase = "qep_template_tenancy";

    // El servidor arrancado, o la falla que no es pasajera, una vez por ensamblado (SharedServerStart, tests/Shared): un
    // transitorio de Docker se reintenta y una plantilla rota hace fallar al instante a todas las pruebas, no de a una.
    private static readonly SharedServerStart<PostgreSqlContainer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    // La espera es larga a propósito: un cupo vuelve cuando termina una prueba de host propio (segundos o un par de minutos), y
    // vencerla sólo dice que alguien no dispuso su base.
    private static readonly OwnHostSlots OwnHosts = new(OwnHostCapacity, TimeSpan.FromMinutes(15));

    /// <summary>Una base limpia y migrada para esta prueba, clonada de la plantilla, para un host propio: toma un cupo de
    /// <see cref="OwnHostCapacity"/> hasta que se borra en <c>DisposeAsync</c>.</summary>
    public static async Task<TestDatabase> StartDatabaseAsync()
    {
        var slot = await OwnHosts.AcquireAsync(TestContext.Current.CancellationToken);
        try
        {
            var database = await CloneAsync();
            database.Slot = slot;
            return database;
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    /// <summary>La base de un par del pool (<see cref="TenancyTestPool"/>): sin cupo, porque su host no corre workers y el pool ya
    /// acota cuántos hay.</summary>
    internal static Task<TestDatabase> StartPooledDatabaseAsync() => CloneAsync();

    private static async Task<TestDatabase> CloneAsync()
    {
        var server = await SharedServerAsync();
        var name = $"t_{Guid.CreateVersion7():N}";
        await CloneGate.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            await ExecuteAdminAsync(server, $"CREATE DATABASE \"{name}\" TEMPLATE \"{TemplateDatabase}\"");
        }
        finally
        {
            CloneGate.Release();
        }

        return new TestDatabase(server, name);
    }

    /// <summary>Un par base + host prestado del pool (<see cref="TenancyTestPool"/>): la forma normal de una prueba que corre
    /// con la configuración por defecto (<see cref="TenancyApiFactory"/>). El host no corre <c>IHostedService</c>; una prueba que
    /// espera el efecto de un worker, que cambia la configuración del host o que deja DDL sigue con
    /// <see cref="StartDatabaseAsync"/> y su propio host.</summary>
    public static Task<PooledLease> RentAsync() => TenancyTestPool.RentAsync();

    /// <summary>Una base vacía, sin migrar, en el mismo servidor. Para las pruebas que suben desde cero hasta
    /// una migración puntual (y bajan), o que migran sólo un módulo: un clon de la plantilla ya trae todo. Toma un cupo de
    /// <see cref="OwnHostCapacity"/> como una base propia: algunas (<c>SeedStartupTests</c>, <c>TenantProvidersPersistenceTests</c>)
    /// arrancan un host entero encima.</summary>
    public static async Task<TestDatabase> StartEmptyDatabaseAsync()
    {
        var slot = await OwnHosts.AcquireAsync(TestContext.Current.CancellationToken);
        try
        {
            var server = await SharedServerAsync();
            var name = $"e_{Guid.CreateVersion7():N}";
            await ExecuteAdminAsync(server, $"CREATE DATABASE \"{name}\"");
            return new TestDatabase(server, name) { Slot = slot };
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    private static Task<PostgreSqlContainer> SharedServerAsync() => SharedServer.GetAsync();

    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        var server = await DockerTransientRetry.RunAsync(StartServerContainerAsync);
        try
        {
            await CreateTemplateAsync(server);
        }
        catch
        {
            // La plantilla falló con el contenedor ya arriba: sin esto quedaría vivo y el siguiente intento levantaría otro.
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

    // Un intento: un contenedor que no llega a estar listo se dispone antes de lanzar, para que el reintento no deje otro vivo.
    private static async Task<PostgreSqlContainer> StartServerContainerAsync()
    {
        // Sin el token de una prueba: el servidor es de todas, y cancelar la primera no puede dejar a las
        // demás sin base.
        var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            // Las clases corren en paralelo (MaxParallelThreads, arriba), cada prueba con su host y sus pools
            // de Npgsql por módulo, más los workers: el límite por defecto (100) se agota con 53300. fsync,
            // synchronous_commit y full_page_writes apagados: la base es desechable y lo que se mide es la
            // lógica, no la durabilidad.
            .WithCommand(
                "-c", "max_connections=900",
                "-c", "fsync=off",
                "-c", "synchronous_commit=off",
                "-c", "full_page_writes=off")
            .Build();
        try
        {
            await server.StartWithCleanPoolAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            TestContext.Current.SendDiagnosticMessage(
                $"tenancy-harness: the shared Postgres did not start ({exception.GetType().Name}: {exception.Message})");
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

    private static async Task DisposeQuietlyAsync(PostgreSqlContainer server)
    {
        try
        {
            await server.DisposeAsync();
        }
#pragma warning disable CA1031 // El contenedor ya falló: la excepción que importa es la del arranque, no la de su cierre.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TestContext.Current.SendDiagnosticMessage(
                $"tenancy-harness: could not dispose a failed Postgres container ({exception.GetType().Name})");
        }
    }

    private static async Task CreateTemplateAsync(PostgreSqlContainer server)
    {
        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{TemplateDatabase}\"");

        // El host migra al arrancar: arrancarlo una vez contra la plantilla la deja con todo.
        using (var factory = new TemplateFactory(ConnectionStringFor(server, TemplateDatabase)))
        using (factory.CreateClient())
        {
        }

        // Una conexión viva a la plantilla haría fallar todos los clones.
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync(server, $"ALTER DATABASE \"{TemplateDatabase}\" WITH ALLOW_CONNECTIONS false");
    }

    private static string ConnectionStringFor(PostgreSqlContainer server, string database) =>
        new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = database }.ConnectionString;

    private static async Task ExecuteAdminAsync(PostgreSqlContainer server, string sql)
    {
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>Corre una consulta escalar que devuelve un conteo (<c>SELECT count(*) ...</c>) contra esa base.</summary>
    internal static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>La base de una prueba en el servidor compartido.</summary>
    public sealed class TestDatabase(PostgreSqlContainer server, string name) : IAsyncDisposable
    {
        /// <summary>La base es de un par del pool (<see cref="TenancyTestPool"/>): la borra el pool al descartar el par, y
        /// <see cref="DisposeAsync"/> no hace nada. Así las pruebas que pasaron al pool siguen recibiendo un <c>TestDatabase</c>
        /// (<c>var database = lease.Database;</c>) y sus ayudantes no cambian.</summary>
        internal bool OwnedByPool { get; set; }

        /// <summary>El cupo de host propio que tomó la base (<see cref="OwnHostSlots"/>); se suelta al borrarla.</summary>
        internal IDisposable? Slot { get; set; }

        public string GetConnectionString() => ConnectionStringFor(server, name);

        public async ValueTask DisposeAsync()
        {
            if (OwnedByPool)
            {
                return;
            }

            try
            {
                NpgsqlConnection.ClearPool(new NpgsqlConnection(GetConnectionString()));
                await ExecuteAdminAsync(server, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            }
            finally
            {
                Slot?.Dispose();
            }
        }
    }

    /// <summary>El host que migra la plantilla. Semillas apagadas y fijadas: la plantilla tiene que salir sólo
    /// con lo que dejan las migraciones, sin depender de los user-secrets de quien corre las pruebas.</summary>
    private sealed class TemplateFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("Seed:OwnerEmail", string.Empty);
            builder.UseSetting("Seed:OperatorOwnerEmail", string.Empty);
        }
    }
}
