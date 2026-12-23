using System.Data;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bootstrapper.Startup;

/// <summary>
/// Spec 2026-10-29 (réplicas múltiples), D-2: el semáforo que impide que dos pods migren o siembren a la vez. Abre una
/// conexión propia, directa a Postgres y sin pool (<see cref="StartupLockConnectionString"/>), abre una transacción y toma
/// <c>(Namespace, Key)</c> con <c>pg_try_advisory_xact_lock</c>, sondeando hasta que esté libre. El trabajo corre en sus
/// propias conexiones del pool, como siempre: el candado no es una unidad de trabajo. Al terminar, bien o mal, la
/// transacción se deshace (no escribió nada) y la conexión se cierra, y eso suelta el candado.
///
/// Es de transacción y no de sesión a propósito: no hay <c>pg_advisory_unlock</c> que olvidar, y si el pod muere a mitad
/// del bloque, Postgres suelta el candado al cerrarse la conexión.
///
/// Sondea y no espera dentro de Postgres (spec 2026-12-03, E-1): una sesión detenida en <c>pg_advisory_xact_lock</c> retiene su
/// instantánea, y un <c>CREATE INDEX CONCURRENTLY</c> del pod que tiene el candado la espera a ella. Es un abrazo mortal que
/// Postgres no detecta, y al cortarse deja el índice <c>INVALID</c>. Cada intento va en su propia transacción porque el
/// <c>CONCURRENTLY</c> espera la <b>transacción</b> de quien tuviera una instantánea en ese momento, no sólo la instantánea.
/// El sondeo no hace cola: entre varios pods que esperan, gana el primero que pregunte.
/// </summary>
public static partial class StartupLock
{
    /// <summary>
    /// Primera clave de la forma de dos; el valor y los demás namespaces están en
    /// <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>.
    /// </summary>
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.Startup;

    public const int Key = 1;

    /// <summary>La pausa entre intentos: lo más que se demora de más un pod en ver el candado libre.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    [LoggerMessage(EventId = 4108, Level = LogLevel.Information,
        Message = "Startup lock acquired after {WaitMilliseconds} ms using connection string key {ConnectionStringKey}.")]
    private static partial void LogAcquired(ILogger logger, long waitMilliseconds, string connectionStringKey);

    [LoggerMessage(EventId = 4109, Level = LogLevel.Information,
        Message = "Startup migrations and seed finished in {ElapsedMilliseconds} ms under the startup lock.")]
    private static partial void LogFinished(ILogger logger, long elapsedMilliseconds);

    [LoggerMessage(EventId = 4110, Level = LogLevel.Warning,
        Message = "The startup lock connection (connection string key {ConnectionStringKey}) was lost before release ({ExceptionType}); the lock may have been released early.")]
    private static partial void LogConnectionLost(ILogger logger, string connectionStringKey, string exceptionType);

    /// <summary>
    /// Lo que llama <c>Program.cs</c>: resuelve la conexión del candado como la del listener de Messaging y corre
    /// <paramref name="work"/> con el candado tomado. La espera respeta <paramref name="cancellationToken"/>.
    /// </summary>
    public static Task RunUnderStartupLockAsync(
        this IServiceProvider services,
        Func<IServiceProvider, CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(work);

        var configuration = services.GetRequiredService<IConfiguration>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StartupLock).FullName!);
        var (connectionString, keyName) = StartupLockConnectionString.Resolve(configuration);

        return RunAsync(connectionString, keyName, logger, token => work(services, token), cancellationToken);
    }

    /// <summary>El núcleo, separado de la configuración para que las pruebas le pasen la cadena directo.</summary>
    internal static Task RunAsync(
        string connectionString,
        string keyName,
        ILogger logger,
        Func<CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return RunAsync(connectionString, keyName, logger, (_, _, token) => work(token), cancellationToken);
    }

    /// <summary>
    /// La misma, pero el trabajo recibe la conexión y la transacción del candado. Sólo para las pruebas, que leen la
    /// configuración de esa sesión o la matan: el trabajo real nunca escribe por esta conexión. <paramref name="pause"/> es la
    /// pausa entre sondeos (por defecto, <see cref="PollInterval"/>); una prueba la sustituye para actuar entre dos intentos
    /// sin depender del reloj.
    /// </summary>
    internal static async Task RunAsync(
        string connectionString,
        string keyName,
        ILogger logger,
        Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task> work,
        CancellationToken cancellationToken,
        Func<NpgsqlConnection, CancellationToken, Task>? pause = null)
    {
        pause ??= static (_, token) => Task.Delay(PollInterval, token);

        // Sin pool: la conexión es de un solo uso, y al cerrarla se cierra de verdad. Una del pool volvería al pool con
        // la sesión viva.
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        var waiting = Stopwatch.StartNew();

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        var held = false;
        try
        {
            while (true)
            {
                await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
                {
                    try
                    {
                        held = await TryAcquireAsync(connection, transaction, cancellationToken);
                        if (held)
                        {
                            LogAcquired(logger, waiting.ElapsedMilliseconds, keyName);

                            var running = Stopwatch.StartNew();
                            await work(connection, transaction, cancellationToken);
                            LogFinished(logger, running.ElapsedMilliseconds);
                            return;
                        }
                    }
                    finally
                    {
                        await ReleaseAsync(transaction, held, keyName, logger);
                    }
                }

                // La espera la acotan el cancellationToken (el apagado del host) y el startupProbe, no un timeout.
                await pause(connection, cancellationToken);
            }
        }
        catch (InvalidOperationException exception) when (!held && connection.State != ConnectionState.Open)
        {
            // Tarjeta 712: si Npgsql ya vio la conexión rota antes del siguiente sondeo, BeginTransactionAsync dice «Connection is
            // not open» en vez de NpgsqlException. Quien opera ve una sola causa. Lo que lance el trabajo no se traduce (held).
            throw new NpgsqlException("The startup lock connection was lost while waiting for the lock.", exception);
        }
    }

    /// <summary>Un intento, con los ajustes de la sesión puestos en <paramref name="transaction"/>. No espera.</summary>
    private static async Task<bool> TryAcquireAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        // La transacción que toma el candado queda ociosa todo el bloque. Un idle_in_transaction_session_timeout del servidor
        // mataría la conexión y soltaría el candado a mitad de una migración. SET LOCAL lo apaga sólo acá, y también
        // lock_timeout y statement_timeout, que un rol podría traer.
        // transaction_timeout (PG17+) cortaría la transacción entera, ociosa o no. Y los keepalives: si el nodo del pod
        // muere sin cerrar el socket, Postgres no se entera hasta que el keepalive del sistema falla (unas dos horas con
        // el default de Linux), y hasta entonces el candado sigue tomado. Con 30 + 10 × 3 s lo suelta en un minuto.
        var transactionTimeout = connection.PostgreSqlVersion.Major >= 17 ? "; SET LOCAL transaction_timeout = 0" : "";
        await using (var settings = new NpgsqlCommand(
            "SET LOCAL lock_timeout = 0; SET LOCAL statement_timeout = 0; SET LOCAL idle_in_transaction_session_timeout = 0"
                + transactionTimeout
                + "; SET LOCAL tcp_keepalives_idle = 30; SET LOCAL tcp_keepalives_interval = 10; SET LOCAL tcp_keepalives_count = 3",
            connection,
            transaction))
        {
            await settings.ExecuteNonQueryAsync(cancellationToken);
        }

        bool acquired;
        await using (var acquire = new NpgsqlCommand(
            "SELECT pg_try_advisory_xact_lock(@namespace, @key)", connection, transaction))
        {
            acquire.Parameters.AddWithValue("namespace", Namespace);
            acquire.Parameters.AddWithValue("key", Key);
            acquired = (bool)(await acquire.ExecuteScalarAsync(cancellationToken))!;
        }

        // Npgsql deja abierto el portal sin nombre del SELECT, y con él su instantánea (backend_xmin), hasta la siguiente
        // sentencia. Una de utilidad lo cierra y no toma otra: sin ella, la sesión que tiene el candado trabaría cualquier
        // CREATE INDEX CONCURRENTLY del propio bloque. No la quites por parecer repetida.
        await using (var closePortal = new NpgsqlCommand("SET LOCAL lock_timeout = 0", connection, transaction))
        {
            await closePortal.ExecuteNonQueryAsync(cancellationToken);
        }

        return acquired;
    }

    /// <summary>
    /// Deshace la transacción (no escribió nada). Si la conexión ya está rota —un intento cancelado, un servidor que la
    /// cortó—, el rollback puede fallar; no se deja que tape la excepción original: cerrar la conexión, que es sin pool,
    /// suelta el candado igual. Pero si se tenía (<paramref name="acquired"/>) se avisa: si la conexión se perdió mientras el
    /// trabajo corría, el candado se soltó antes de tiempo y otro pod pudo empezar a migrar a la vez.
    /// </summary>
    private static async Task ReleaseAsync(NpgsqlTransaction transaction, bool acquired, string keyName, ILogger logger)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            // Sólo el tipo de la excepción: su mensaje puede traer el host. El dispose de la conexión, que sigue a esto,
            // cierra la sesión y con ella el candado.
            if (acquired)
            {
                LogConnectionLost(logger, keyName, exception.GetType().Name);
            }
        }
    }
}
