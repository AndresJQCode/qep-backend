using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Loans.IntegrationTests.LoansApiHarness;

namespace Modules.Loans.IntegrationTests;

/// <summary>
/// Npgsql guarda un pool por cadena de conexión y por proceso, y lo único que distingue la cadena de un contenedor de la de otro es
/// el puerto publicado (tarjeta 727). Si a un contenedor le toca un puerto ya usado, hereda del pool las conexiones del contenedor
/// borrado y la primera sentencia falla. Estas pruebas fuerzan el puerto repetido: sin eso pasarían también sin el arreglo.
/// </summary>
public sealed class RecycledPortTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AHostStartsOverAContainerThatReusesThePortOfAnEarlierOne()
    {
        int port;
        await using (var first = await StartDatabaseAsync())
        {
            port = first.GetMappedPublicPort(PostgreSqlPort);
            await using var factory = new QepApiFactory(first.GetConnectionString());
            _ = factory.Services;
        }

        await using var database = await MigratedPostgres.StartAsync(
            MigrateAsync, Ct, builder => builder.WithPortBinding(port, PostgreSqlPort));
        await using var recycled = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(recycled);
        using var client = CreateReader(recycled);

        var response = await client.GetAsync(LoansUrl(), Ct);

        Assert.Equal(port, database.GetMappedPublicPort(PostgreSqlPort));
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    // Las bases vacías (migraciones, semillas) arrancan su contenedor a mano: el mismo pool viejo las alcanza.
    [Fact]
    public async Task AnEmptyDatabaseThatReusesAPortAnswersItsFirstPooledQuery()
    {
        int port;
        await using (var first = EmptyDatabase())
        {
            await first.StartWithCleanPoolAsync(Ct);
            port = first.GetMappedPublicPort(PostgreSqlPort);
            await ExecuteAsync(first, "SELECT 1");
        }

        await using var database = EmptyDatabase(builder => builder.WithPortBinding(port, PostgreSqlPort));
        await database.StartWithCleanPoolAsync(Ct);

        await ExecuteAsync(database, "SELECT 1");
        Assert.Equal(port, database.GetMappedPublicPort(PostgreSqlPort));
    }

    // Guarda contra un reintento en el arranque: el corte de un puerto repetido se arregla soltando el pool, así que una
    // migración rota tiene que salir tal cual y con un solo host armado.
    [Fact]
    public async Task ABrokenMigrationFailsAtOnceAndBuildsASingleHost()
    {
        await using var database = EmptyDatabase();
        await database.StartWithCleanPoolAsync(Ct);
        await ExecuteAsync(database, "CREATE SCHEMA tenancy; CREATE TABLE tenancy.tenants (id integer)");
        var hosts = 0;
        await using var factory = new QepApiFactory(database.GetConnectionString(), configureServices: _ => hosts++);

        var exception = Assert.Throws<PostgresException>(() => _ = factory.Services);

        Assert.Equal(PostgresErrorCodes.DuplicateTable, exception.SqlState);
        Assert.Equal(1, hosts);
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

    private static async Task ExecuteAsync(PostgreSqlContainer database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private const int PostgreSqlPort = 5432;

    private static async Task MigrateAsync(string connectionString)
    {
        await using var factory = new QepApiFactory(connectionString);
        _ = factory.Services;
    }
}
