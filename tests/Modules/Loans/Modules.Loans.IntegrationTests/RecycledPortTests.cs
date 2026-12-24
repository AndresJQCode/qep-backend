using Docker.DotNet;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Loans.IntegrationTests.LoansApiHarness;

namespace Modules.Loans.IntegrationTests;

/// <summary>
/// Npgsql guarda un pool por cadena de conexión y por proceso, y lo único que distingue la cadena de un contenedor de la de otro es
/// el puerto publicado (tarjeta 727). Si a un contenedor le toca un puerto ya usado, hereda del pool las conexiones del contenedor
/// borrado y la primera sentencia falla. Estas pruebas fuerzan el puerto repetido: sin eso pasarían también sin el arreglo.
/// Van en una colección sin paralelismo para que otra prueba de la clase de al lado no tome el puerto entre un contenedor y otro.
/// </summary>
[Collection(nameof(RecycledPortSerial))]
public sealed class RecycledPortTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public Task AHostStartsOverAContainerThatReusesThePortOfAnEarlierOne() =>
        RepeatWhileThePortIsTakenAsync(async () =>
        {
            int port;
            await using (var first = await StartDatabaseAsync())
            {
                port = first.GetMappedPublicPort(PostgreSqlPort);
                await MigrateAsync(first.GetConnectionString());
            }

            await using var database = await StartDatabaseAsync(builder => builder.WithPortBinding(port, PostgreSqlPort));
            await using var recycled = new QepApiFactory(database.GetConnectionString());
            await SeedTenantAsync(recycled);
            using var client = CreateReader(recycled);

            var response = await client.GetAsync(LoansUrl(), Ct);

            Assert.Equal(port, database.GetMappedPublicPort(PostgreSqlPort));
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        });

    // Las bases vacías (migraciones, semillas) arrancan su contenedor a mano: el mismo pool viejo las alcanza.
    [Fact]
    public Task AnEmptyDatabaseThatReusesAPortAnswersItsFirstPooledQuery() =>
        RepeatWhileThePortIsTakenAsync(async () =>
        {
            int port;
            await using (var first = EmptyDatabase())
            {
                await first.StartWithCleanPoolAsync(Ct);
                port = first.GetMappedPublicPort(PostgreSqlPort);
                await ExecuteAsync(first.GetConnectionString(), "SELECT 1");
            }

            await using var database = EmptyDatabase(builder => builder.WithPortBinding(port, PostgreSqlPort));
            await database.StartWithCleanPoolAsync(Ct);

            await ExecuteAsync(database.GetConnectionString(), "SELECT 1");
            Assert.Equal(port, database.GetMappedPublicPort(PostgreSqlPort));
        });

    // Guarda contra un reintento en el arranque: el corte de un puerto repetido se arregla soltando el pool, así que una
    // migración rota tiene que salir tal cual, tras una sola invocación y un solo host. Entra por MigratedPostgres y por la
    // migración del harness, con una imagen propia que nunca llega a existir: la de las demás pruebas no se toca.
    [Fact]
    public async Task ABrokenMigrationFailsAtOnceAndBuildsASingleHost()
    {
        var cache = new MigratedPostgres.ImageCache($"{MigratedPostgres.Repository}:broken-{Guid.NewGuid():N}");
        var migrations = 0;
        var hosts = 0;
        async Task BrokenMigrationAsync(string connectionString)
        {
            migrations++;
            await ExecuteAsync(
                connectionString,
                "CREATE SCHEMA IF NOT EXISTS tenancy; CREATE TABLE IF NOT EXISTS tenancy.tenants (id integer)");
            await MigrateAsync(connectionString, _ => hosts++);
        }

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => MigratedPostgres.StartAsync(BrokenMigrationAsync, Ct, cache: cache));
        // La siguiente prueba del proceso recibe la misma causa sin volver a migrar.
        var again = await Assert.ThrowsAsync<InvalidOperationException>(
            () => MigratedPostgres.StartAsync(BrokenMigrationAsync, Ct, cache: cache));

        Assert.Equal(PostgresErrorCodes.DuplicateTable, exception.SqlState);
        Assert.Same(exception, again.InnerException);
        Assert.Equal(1, migrations);
        Assert.Equal(1, hosts);
    }

    // El puerto fijo es de todos: otro contenedor puede tomarlo entre el primero y el segundo. Sólo ese rechazo de Docker repite la
    // preparación entera (con otro puerto); el corte que estas pruebas buscan es de Npgsql y sale tal cual.
    private static async Task RepeatWhileThePortIsTakenAsync(Func<Task> scenario)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await scenario();
                return;
            }
            catch (DockerApiException exception) when (attempt < 3
                && exception.Message.Contains("port is already allocated", StringComparison.Ordinal))
            {
            }
        }
    }

    // Base vacía, como la de las pruebas de migración: sin pasar por la imagen ya migrada.
    private static PostgreSqlContainer EmptyDatabase(Func<PostgreSqlBuilder, PostgreSqlBuilder>? configure = null)
    {
        var builder = new PostgreSqlBuilder(MigratedPostgres.BaseImage)
            .WithDatabase(MigratedPostgres.Database)
            .WithUsername(MigratedPostgres.Username)
            .WithPassword(MigratedPostgres.Password);
        return (configure?.Invoke(builder) ?? builder).Build();
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private const int PostgreSqlPort = 5432;
}

[CollectionDefinition(nameof(RecycledPortSerial), DisableParallelization = true)]
public sealed class RecycledPortSerial;
