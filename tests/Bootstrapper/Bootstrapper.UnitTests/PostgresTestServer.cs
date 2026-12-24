using Npgsql;
using Qep.Tests.Shared;
using Qep.Testing;
using Testcontainers.PostgreSql;

namespace Bootstrapper.UnitTests;

/// <summary>
/// El Postgres de las pruebas de este proyecto (tarjeta 695): un contenedor por clase (<see cref="IClassFixture{TFixture}"/>) y una
/// base vacía por prueba dentro de él. Antes cada prueba levantaba su contenedor, y con varios <c>initdb</c> a la vez en una máquina
/// cargada alguno salía con código 1. El arranque se reintenta una vez con un contenedor nuevo y el log del que falló queda en la
/// salida (<see cref="ContainerStartup"/>). Las clases no comparten contenedor entre sí. Los advisory locks son por base, así que
/// cada prueba sigue aislada; una prueba que cambie algo del servidor entero (roles) necesitaría su propio contenedor.
/// </summary>
public sealed class PostgresTestServer : IAsyncLifetime
{
    private const string Image = "postgres:18-alpine";

    /// <summary>Tope por intento: sin él, una espera de listo que no termina se queda una hora.</summary>
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(75);

    private PostgreSqlContainer? container;

    public async ValueTask InitializeAsync() =>
        container = await StartWithRetryAsync(
            create: () => new PostgreSqlBuilder(Image)
                .WithDatabase("qep")
                .WithUsername("qep")
                .WithPassword("qep-integration")
                .Build(),
            start: async (database, ct) =>
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(AttemptTimeout);
                await database.StartWithCleanPoolAsync(limit.Token);
            },
            // Listo es responder por el puerto publicado, que es por donde conectan las pruebas.
            ready: (database, ct) => ExecuteAsync(database.GetConnectionString(), "SELECT 1", ct),
            readLogs: async database =>
            {
                var (stdout, stderr) = await database.GetLogsAsync(ct: CancellationToken.None);
                return $"stdout:\n{stdout}\nstderr:\n{stderr}";
            },
            dispose: database => database.DisposeAsync(),
            TestContext.Current.CancellationToken);

    /// <summary>Sin contenedor si el arranque falló: ahí manda ese error, no uno de limpieza.</summary>
    public ValueTask DisposeAsync() => container?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>Una base vacía para una prueba. No se borra: se va con el contenedor al terminar la clase.</summary>
    internal async Task<TestDatabase> CreateDatabaseAsync()
    {
        var name = $"test_{Guid.NewGuid():N}";
        var admin = container!.GetConnectionString();
        await ExecuteAsync(admin, $"CREATE DATABASE {name}", TestContext.Current.CancellationToken);
        return new TestDatabase(new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString);
    }

    /// <summary>El arranque con reintento, sin Docker, para probarlo.</summary>
    internal static Task<T> StartWithRetryAsync<T>(
        Func<T> create,
        Func<T, CancellationToken, Task> start,
        Func<T, CancellationToken, Task> ready,
        Func<T, Task<string>> readLogs,
        Func<T, ValueTask> dispose,
        CancellationToken ct,
        Action<string>? onFailedAttempt = null) =>
        ContainerStartup.StartAsync(
            "El Postgres de prueba",
            $"tope por intento {AttemptTimeout.TotalSeconds:0} s",
            create, start, ready, readLogs, dispose, attempts: 2, ct, onFailedAttempt);

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>La base de una prueba dentro del contenedor de su clase (<see cref="PostgresTestServer"/>).</summary>
internal sealed class TestDatabase(string connectionString) : IAsyncDisposable
{
    public string GetConnectionString() => connectionString;

    /// <summary>Suelta las conexiones que la prueba dejó en el pool: el contenedor es de toda la clase y tiene un tope de conexiones.</summary>
    public async ValueTask DisposeAsync()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }
}
