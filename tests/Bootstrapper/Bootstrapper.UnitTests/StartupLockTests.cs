using Bootstrapper.Startup;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-10-29 (réplicas múltiples), D-2: el candado de arranque es un semáforo entre pods. Contra PostgreSQL real
/// porque lo que se prueba es la espera del advisory lock, el <c>CommandTimeout</c> de Npgsql y el
/// <c>idle_in_transaction_session_timeout</c> del servidor. Un contenedor para toda la clase: cada prueba suelta lo que
/// toma, y la del timeout ocioso lo deja puesto en la base, cosa que no afecta a las demás (siempre lo esquivan).
/// </summary>
public sealed class StartupLockTests(StartupLockTests.Database database) : IClassFixture<StartupLockTests.Database>
{
    private static readonly string[] LockSessionSettings =
        ["transaction_timeout", "tcp_keepalives_idle", "tcp_keepalives_interval", "tcp_keepalives_count"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => database.ConnectionString;

    [Fact]
    public async Task TheStartupWorkWaitsWhileAnotherInstanceHoldsTheLock()
    {
        var held = await HoldLockAsync(ConnectionString);
        var started = false;

        var run = StartupLock.RunAsync(
            ConnectionString, "QepDatabase", NullLogger.Instance,
            _ => { started = true; return Task.CompletedTask; }, Ct);

        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.False(started);
        Assert.False(run.IsCompleted);

        await held.DisposeAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(started);
    }

    [Fact]
    public async Task TheLockIsReleasedWhenTheStartupWorkThrows()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartupLock.RunAsync(
            ConnectionString, "QepDatabase", NullLogger.Instance,
            _ => throw new InvalidOperationException("boom"), Ct));

        Assert.True(await IsFreeAsync(ConnectionString));
    }

    [Fact]
    public async Task CancellingWhileWaitingStopsWithoutTakingTheLock()
    {
        var held = await HoldLockAsync(ConnectionString);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));
        var started = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartupLock.RunAsync(
            ConnectionString, "QepDatabase", NullLogger.Instance,
            _ => { started = true; return Task.CompletedTask; }, cancellation.Token));

        Assert.False(started);
        await held.DisposeAsync();
        Assert.True(await IsFreeAsync(ConnectionString));
    }

    [Fact]
    public async Task TheWaitOutlastsTheCommandTimeout()
    {
        var shortTimeout = new NpgsqlConnectionStringBuilder(ConnectionString) { CommandTimeout = 1 }.ConnectionString;
        var held = await HoldLockAsync(ConnectionString);
        var started = false;

        var run = StartupLock.RunAsync(
            shortTimeout, "QepDatabase", NullLogger.Instance,
            _ => { started = true; return Task.CompletedTask; }, Ct);

        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        await held.DisposeAsync();

        await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(started);
    }

    [Fact]
    public async Task TheLockStaysHeldWhileTheWorkRunsDespiteAnIdleTransactionTimeout()
    {
        // Aplica a las conexiones nuevas; RunAsync abre la suya sin pool, así que la recibe.
        await ExecuteAsync(ConnectionString, "ALTER DATABASE qep SET idle_in_transaction_session_timeout = '1s'");
        try
        {
            bool? freeWhileWorking = null;

            await StartupLock.RunAsync(
                ConnectionString, "QepDatabase", NullLogger.Instance,
                async token =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), token);
                    freeWhileWorking = await IsFreeAsync(ConnectionString);
                }, Ct);

            Assert.False(freeWhileWorking);
            Assert.True(await IsFreeAsync(ConnectionString));
        }
        finally
        {
            await ExecuteAsync(ConnectionString, "ALTER DATABASE qep RESET idle_in_transaction_session_timeout");
        }
    }

    [Fact]
    public async Task TheLockSessionDisablesTheTransactionTimeoutAndDetectsADeadPeerQuickly()
    {
        var settings = new Dictionary<string, string>();

        // Un transaction_timeout del servidor cortaría la transacción del candado a mitad del bloque, como el ocioso.
        await ExecuteAsync(ConnectionString, "ALTER DATABASE qep SET transaction_timeout = '1h'");
        try
        {
            await StartupLock.RunAsync(
                ConnectionString, "QepDatabase", NullLogger.Instance,
                async (connection, transaction, token) =>
                {
                    foreach (var name in LockSessionSettings)
                    {
                        await using var show = new NpgsqlCommand($"SHOW {name}", connection, transaction);
                        settings[name] = (string)(await show.ExecuteScalarAsync(token))!;
                    }
                }, Ct);
        }
        finally
        {
            await ExecuteAsync(ConnectionString, "ALTER DATABASE qep RESET transaction_timeout");
        }

        // La imagen de pruebas es PG18: transaction_timeout existe desde PG17.
        Assert.Equal("0", settings["transaction_timeout"]);
        Assert.Equal("30", settings["tcp_keepalives_idle"]);
        Assert.Equal("10", settings["tcp_keepalives_interval"]);
        Assert.Equal("3", settings["tcp_keepalives_count"]);
    }

    [Fact]
    public async Task ALostLockConnectionIsLoggedByKeyNameWhenReleasing()
    {
        var logger = new CapturingLogger();

        await StartupLock.RunAsync(
            ConnectionString, "QepDatabaseListener", logger,
            async (connection, _, token) =>
            {
                // Otro proceso mata la sesión del candado, como un nodo caído o un failover: el candado se suelta solo.
                await using var killer = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString);
                await killer.OpenAsync(token);
                await using var terminate = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", killer);
                terminate.Parameters.AddWithValue("pid", connection.ProcessID);
                await terminate.ExecuteNonQueryAsync(token);
            }, Ct);

        var lost = Assert.Single(logger.Entries, entry => entry.EventId.Id == 4110);
        Assert.Equal(LogLevel.Warning, lost.Level);
        Assert.Contains("QepDatabaseListener", lost.Message, StringComparison.Ordinal);
        var host = new NpgsqlConnectionStringBuilder(ConnectionString).Host!;
        Assert.DoesNotContain(host, lost.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("qep-integration", lost.Message, StringComparison.Ordinal);
        Assert.True(await IsFreeAsync(ConnectionString));
    }

    /// <summary>El 4110 avisa que otro pod pudo migrar a la vez. Quien perdió la conexión mientras esperaba nunca tuvo el candado.</summary>
    [Fact]
    public async Task LosingTheConnectionWhileWaitingIsNotLoggedAsAnEarlyRelease()
    {
        await using var held = await HoldLockAsync(ConnectionString);
        var logger = new CapturingLogger();
        var waiting = StartupLock.RunAsync(Named("b4-waiter"), "QepDatabase", logger, _ => Task.CompletedTask, Ct);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);

        await ScalarAsync("SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE application_name = 'b4-waiter'");

        await Assert.ThrowsAnyAsync<NpgsqlException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.DoesNotContain(logger.Entries, entry => entry.EventId.Id == 4110);
    }

    /// <summary>
    /// Tarjeta 712: la misma pérdida, pero Npgsql ya vio la conexión rota antes del siguiente sondeo. Sale igual que si la ve a
    /// mitad de un intento: <see cref="NpgsqlException"/>, sin host ni cadena en el mensaje y sin el 4110.
    /// </summary>
    [Fact]
    public async Task LosingTheConnectionBetweenTwoPollsFailsTheSameWay()
    {
        await using var held = await HoldLockAsync(ConnectionString);
        var logger = new CapturingLogger();

        var failure = await Record.ExceptionAsync(() => StartupLock.RunAsync(
            ConnectionString, "QepDatabase", logger,
            (_, _, _) => Task.CompletedTask, Ct,
            pause: async (connection, token) =>
            {
                await ExecuteAsync(ConnectionString, $"SELECT pg_terminate_backend({connection.ProcessID}, 5000)");

                // Un comando que falla: desde acá Npgsql sabe que la conexión está rota.
                await using var probe = new NpgsqlCommand("SELECT 1", connection);
                await Assert.ThrowsAnyAsync<NpgsqlException>(() => probe.ExecuteScalarAsync(token));
            }));

        var lost = Assert.IsType<NpgsqlException>(failure);
        Assert.IsType<InvalidOperationException>(lost.InnerException);
        var host = new NpgsqlConnectionStringBuilder(ConnectionString).Host!;
        Assert.DoesNotContain(host, lost.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("qep-integration", lost.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logger.Entries, entry => entry.EventId.Id == 4110);
    }

    /// <summary>Lo que lanza el trabajo nunca se traduce, ni siquiera si de paso se perdió la conexión del candado.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInvalidOperationFromTheWorkComesOutAsIs(bool connectionLost)
    {
        var thrown = new InvalidOperationException("boom");

        var failure = await Record.ExceptionAsync(() => StartupLock.RunAsync(
            ConnectionString, "QepDatabase", NullLogger.Instance,
            async (connection, transaction, token) =>
            {
                if (connectionLost)
                {
                    await ExecuteAsync(ConnectionString, $"SELECT pg_terminate_backend({connection.ProcessID}, 5000)");
                    await using var probe = new NpgsqlCommand("SELECT 1", connection, transaction);
                    await Assert.ThrowsAnyAsync<NpgsqlException>(() => probe.ExecuteScalarAsync(token));
                }

                throw thrown;
            }, Ct));

        Assert.Same(thrown, failure);
    }

    /// <summary>
    /// Spec 2026-12-03 (E-1): el primer pod crea un índice con <c>CONCURRENTLY</c> bajo el candado mientras el segundo lo espera. Con
    /// <c>pg_advisory_xact_lock</c> el segundo retenía su <c>backend_xmin</c> y el <c>CONCURRENTLY</c> lo esperaba a él: un abrazo mortal que
    /// Postgres no detecta, porque la mitad del ciclo pasa por el proceso de la app. El <c>CommandTimeout</c> corta la prueba si vuelve.
    /// </summary>
    [Fact]
    public async Task AConcurrentIndexBuildFinishesWhileASecondInstanceWaitsForTheLock()
    {
        await ExecuteAsync(ConnectionString, "DROP TABLE IF EXISTS e1; CREATE TABLE e1 AS SELECT generate_series(1, 1000) AS id");
        var firstHasTheLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondIsWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstIsWorking = false;
        var overlapped = false;

        var first = StartupLock.RunAsync(
            ConnectionString, "QepDatabase", NullLogger.Instance,
            async token =>
            {
                firstIsWorking = true;
                firstHasTheLock.SetResult();
                await secondIsWaiting.Task.WaitAsync(token);
                await using var connection = new NpgsqlConnection(ConnectionString);
                await connection.OpenAsync(token);
                await using var create = new NpgsqlCommand("CREATE INDEX CONCURRENTLY ix_e1 ON e1 (id)", connection) { CommandTimeout = 15 };
                await create.ExecuteNonQueryAsync(token);
                firstIsWorking = false;
            }, Ct);
        await firstHasTheLock.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var second = StartupLock.RunAsync(
            Named("e1-second"), "QepDatabase", NullLogger.Instance,
            _ => { overlapped = firstIsWorking; return Task.CompletedTask; }, Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.False(second.IsCompleted);
        secondIsWaiting.SetResult();

        await first;
        await second.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.False(overlapped);
        Assert.True((bool)(await ScalarAsync("SELECT indisvalid FROM pg_index WHERE indexrelid = 'ix_e1'::regclass"))!);
    }

    /// <summary>
    /// Spec 2026-12-03 (E-1): quien espera no retiene una instantánea ni una transacción larga. Lo segundo importa igual que lo primero:
    /// <c>CONCURRENTLY</c> anota a quien tenga una instantánea en ese momento y después espera a que termine su <b>transacción</b> entera.
    /// </summary>
    [Fact]
    public async Task TheWaitingSessionKeepsNeitherASnapshotNorALongTransaction()
    {
        await using var held = await HoldLockAsync(ConnectionString);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = StartupLock.RunAsync(Named("e1-waiter"), "QepDatabase", NullLogger.Instance, _ => Task.CompletedTask, cancellation.Token);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);

        // Cada intento toma una instantánea por un instante: lo que no puede pasar es que las muestras la vean siempre.
        var withSnapshot = 0;
        const int samples = 20;
        for (var sample = 0; sample < samples; sample++)
        {
            withSnapshot += (int)(long)(await ScalarAsync(
                "SELECT count(*) FROM pg_stat_activity WHERE application_name = 'e1-waiter' AND backend_xmin IS NOT NULL"))!;
            await Task.Delay(TimeSpan.FromMilliseconds(70), Ct);
        }

        var sessions = (long)(await ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE application_name = 'e1-waiter'"))!;
        var longTransactions = (long)(await ScalarAsync(
            "SELECT count(*) FROM pg_stat_activity WHERE application_name = 'e1-waiter' AND xact_start < clock_timestamp() - interval '2 seconds'"))!;
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        Assert.Equal(1, sessions);
        Assert.True(withSnapshot < samples / 2, $"{withSnapshot} de {samples} muestras con backend_xmin");
        Assert.Equal(0, longTransactions);
    }

    /// <summary>Spec 2026-12-03 (E-1): Npgsql deja abierto el portal del último <c>SELECT</c>, y con él la instantánea.</summary>
    [Fact]
    public async Task TheSessionHoldingTheLockKeepsNoSnapshot()
    {
        object? xmin = "sin leer";

        await StartupLock.RunAsync(
            Named("e1-holder"), "QepDatabase", NullLogger.Instance,
            async _ => xmin = await ScalarAsync("SELECT backend_xmin::text FROM pg_stat_activity WHERE application_name = 'e1-holder'"), Ct);

        Assert.Equal(DBNull.Value, xmin);
    }

    private string Named(string applicationName) =>
        new NpgsqlConnectionStringBuilder(ConnectionString) { ApplicationName = applicationName }.ConnectionString;

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>Toma el candado como lo haría otro pod: su propia conexión y transacción. Al soltarlo, <c>COMMIT</c>.</summary>
    private static async Task<IAsyncDisposable> HoldLockAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@namespace, @key)", connection, transaction))
        {
            command.Parameters.AddWithValue("namespace", StartupLock.Namespace);
            command.Parameters.AddWithValue("key", StartupLock.Key);
            await command.ExecuteNonQueryAsync(Ct);
        }

        return new HeldLock(connection, transaction);
    }

    private static async Task<bool> IsFreeAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(20261113, 1)", connection, transaction);
        var free = (bool)(await command.ExecuteScalarAsync(Ct))!;
        await transaction.RollbackAsync(Ct);
        return free;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed class HeldLock(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool disposed;

        public async ValueTask DisposeAsync()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            await transaction.CommitAsync(CancellationToken.None);
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            // La excepción también podría filtrar la cadena: se suma al texto que se revisa.
            Entries.Add((logLevel, eventId, formatter(state, exception) + " " + exception));
        }
    }

    public sealed class Database : IAsyncLifetime
    {
        private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .Build();

        public string ConnectionString => container.GetConnectionString();

        public async ValueTask InitializeAsync() => await container.StartWithCleanPoolAsync(TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync() => await container.DisposeAsync();
    }
}
