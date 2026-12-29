using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

// Las clases comparten un servidor de Postgres (ver StartServerAsync): este tope es el que dimensiona su max_connections. Mismo
// valor que Tenancy y Quotations.
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Wms.IntegrationTests.WmsTestDatabase.MaxParallelThreads)]

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Un solo contenedor de Postgres por ensamblado, con una plantilla ya migrada por un arranque del host: cada prueba clona la
/// plantilla (<c>CREATE DATABASE … TEMPLATE</c>) y su host sólo comprueba que no hay migraciones pendientes. Las pruebas de
/// migración piden una base vacía en el mismo servidor. Copia de <c>TenancyTestDatabase</c>.
/// </summary>
internal static class WmsTestDatabase
{
    /// <summary>Las pruebas que corren a la vez (<c>CollectionBehavior</c>, arriba) y el cupo del pool.</summary>
    public const int MaxParallelThreads = 16;

    /// <summary>Las conexiones de un host propio en el peor caso: 45 a 47 medidas al arrancar (Tenancy, 2026-11-30).</summary>
    public const int OwnHostConnections = 48;

    /// <summary>Los hosts propios vivos a la vez (<see cref="OwnHostSlots"/>): cada uno arranca todos sus workers. Tiene que ser
    /// mayor que las bases que una misma prueba guarda a la vez, o esperaría para siempre. Y una prueba no pide dos bases propias a
    /// la vez: cuatro que guarden una y pidan otra se bloquean entre sí.</summary>
    public const int OwnHostCapacity = 4;

    private const string TemplateDatabase = "qep_template_wms";

    private static readonly SharedServerStart<PostgreSqlContainer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    // Larga a propósito: un cupo vuelve cuando termina una prueba de host propio; vencerla sólo dice que alguien no dispuso su base.
    private static readonly OwnHostSlots OwnHosts = new(OwnHostCapacity, TimeSpan.FromMinutes(15));

    /// <summary>Una base limpia y migrada para un host propio: toma un cupo hasta que se borra.</summary>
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

    /// <summary>La base de un par del pool: sin cupo, porque su host no corre workers y el pool ya acota cuántos hay.</summary>
    public static Task<TestDatabase> StartPooledDatabaseAsync() => CloneAsync();

    /// <summary>Una base vacía, sin migrar, en el mismo servidor. Toma un cupo como una base propia.</summary>
    public static async Task<TestDatabase> StartEmptyDatabaseAsync()
    {
        var slot = await OwnHosts.AcquireAsync(TestContext.Current.CancellationToken);
        try
        {
            var server = await SharedServer.GetAsync();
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

    internal static string ConnectionStringFor(PostgreSqlContainer server, string database) =>
        new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = database }.ConnectionString;

    internal static async Task ExecuteAdminAsync(PostgreSqlContainer server, string sql)
    {
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private static async Task<TestDatabase> CloneAsync()
    {
        var server = await SharedServer.GetAsync();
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
            await server.DisposeAsync();
            throw;
        }

        return server;
    }

    // Un intento: un contenedor que no llega a estar listo se dispone antes de lanzar. Sin el token de una prueba: el servidor es
    // de todas.
    private static async Task<PostgreSqlContainer> StartServerContainerAsync()
    {
        var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            // Cada host tiene sus pools por módulo: el límite por defecto (100) se agota con 53300. Sin durabilidad: la base es
            // desechable.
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
        catch
        {
            await server.DisposeAsync();
            throw;
        }

        return server;
    }

    private static async Task CreateTemplateAsync(PostgreSqlContainer server)
    {
        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{TemplateDatabase}\"");

        // El host migra al arrancar: arrancarlo una vez contra la plantilla la deja con todo.
        await using (var factory = new WmsApiHarness.QepApiFactory(ConnectionStringFor(server, TemplateDatabase)))
        {
            _ = factory.Services;
        }

        // Una conexión viva a la plantilla haría fallar todos los clones.
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync(server, $"ALTER DATABASE \"{TemplateDatabase}\" WITH ALLOW_CONNECTIONS false");
    }
}
