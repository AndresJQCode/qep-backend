using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Infrastructure;
using Modules.Messaging.Infrastructure.Persistence;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-28 «Computation»: el reporte barre por <c>(tenant_id, created_at)</c>; sin estos índices cada consulta recorre toda la tabla.</summary>
public sealed class MessagingReportIndexTests
{
    private const string ConversationCreatedIndex = "IX_messages_conversation_created";

    private const string CreateIndexSql = $"""CREATE INDEX "{ConversationCreatedIndex}" ON messaging.messages (conversation_id, created_at)""";

    private const string IndexOidSql = "SELECT count(*) FROM pg_class WHERE relname = @name AND oid = @oid::bigint::oid";

    private const string ValidIndexSql =
        """
        SELECT count(*) FROM pg_index i
        JOIN pg_class c ON c.oid = i.indexrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'messaging' AND c.relname = @name AND i.indisvalid
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Válido y no sólo presente: <c>CREATE INDEX CONCURRENTLY</c> que falla a medias deja el índice <c>INVALID</c>, que existe en
    /// <c>pg_indexes</c> y no lo usa ninguna consulta. La plantilla de las pruebas se migra arrancando el host, bajo el candado de arranque
    /// (<c>StartupLock</c>): si el <c>CONCURRENTLY</c> esperara a esa sesión, esta prueba no llegaría a correr.
    /// </summary>
    [Theory]
    [InlineData("IX_messages_tenant_created")]
    [InlineData("IX_messages_events_reopened")]
    [InlineData("IX_conversations_tenant_created")]
    [InlineData(ConversationCreatedIndex)]
    public async Task TheReportIndexesExist(string indexName)
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var factory = FactoryFor(database.GetConnectionString());
        _ = factory.Services;

        var count = await CountAsync(database.GetConnectionString(), ValidIndexSql, ("name", indexName));

        Assert.Equal(1, count);
    }

    /// <summary>
    /// Spec 2026-12-03 D-2: si un despliegue anterior dejó el índice <c>INVALID</c>, <c>IF NOT EXISTS</c> lo daría por creado. La migración
    /// lo aparta, lo vuelve a crear y suelta el inválido. Es un índice, no datos: no choca con la regla de migraciones.
    /// </summary>
    [Fact]
    public async Task TheMigrationRebuildsAnInvalidConversationCreatedIndex()
    {
        // Base propia: la prueba deja DDL (baja y sube la migración).
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var services = ServicesFor(connectionString);
        await RollBackAsync(services, 1);
        await LeaveAnInvalidIndexAsync(connectionString);

        await services.InitializeMessagingDatabaseAsync(Ct);

        Assert.Equal(1, await CountAsync(connectionString, ValidIndexSql, ("name", ConversationCreatedIndex)));
        Assert.Equal(0, await CountAsync(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'messaging' AND indexname LIKE 'IX_messages_conversation_created%' AND indexname <> @name",
            ("name", ConversationCreatedIndex)));
    }

    /// <summary>
    /// Spec 2026-12-03 D-2 b: el owner lo creó a mano antes del despliegue. La migración no lo toca ni espera a nadie: termina aunque otra
    /// sesión tenga una instantánea abierta, que es lo que haría un pod con el código anterior esperando en <c>pg_advisory_xact_lock</c>.
    /// </summary>
    [Fact]
    public async Task TheMigrationKeepsAValidHandMadeIndexWithoutWaitingForOtherSnapshots()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var recorder = new TimeoutRecorder();
        await using var services = ServicesFor(connectionString, recorder);
        await RollBackAsync(services, 1);
        recorder.Commands.Clear();
        await ExecuteAsync(connectionString, CreateIndexSql);
        var oid = await ScalarAsync<long>(connectionString, "SELECT oid::bigint FROM pg_class WHERE relname = @name", ("name", ConversationCreatedIndex));

        await using var other = new NpgsqlConnection(connectionString);
        await other.OpenAsync(Ct);
        await using var snapshot = await other.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        await using (var read = new NpgsqlCommand("SELECT count(*) FROM messaging.messages", other, snapshot))
        {
            await read.ExecuteScalarAsync(Ct);
        }

        await services.InitializeMessagingDatabaseAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);

        // La migración corrió de verdad y mandó su CREATE: una migración vacía también dejaría el índice como estaba.
        Assert.Single(recorder.Commands, command => command.Text.Contains("CREATE INDEX CONCURRENTLY IF NOT EXISTS", StringComparison.Ordinal));
        Assert.Equal(1, await CountAsync(connectionString,
            """SELECT count(*) FROM messaging.__ef_migrations_history WHERE "MigrationId" LIKE '%' || @name""", ("name", "_AddMessagesConversationCreatedIndex")));
        Assert.Equal(1, await CountAsync(connectionString, ValidIndexSql, ("name", ConversationCreatedIndex)));
        Assert.Equal(1, await CountAsync(connectionString, IndexOidSql, ("name", ConversationCreatedIndex), ("oid", oid)));
    }

    /// <summary>
    /// Un <c>CONCURRENTLY</c> en curso también se ve <c>INVALID</c>: el del owner, o el que siguió en Postgres después de que el
    /// <c>startupProbe</c> mató al pod. La migración no lo aparta: falla, el pod reintenta y lo encuentra válido cuando termine.
    /// </summary>
    [Fact]
    public async Task TheMigrationLeavesAnIndexThatIsStillBeingBuiltAlone()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var services = ServicesFor(connectionString);
        await RollBackAsync(services, 1);
        await LeaveAnInvalidIndexAsync(connectionString);
        var oid = await ScalarAsync<long>(connectionString, "SELECT oid::bigint FROM pg_class WHERE relname = @name", ("name", ConversationCreatedIndex));

        // El candado que un CREATE INDEX CONCURRENTLY tiene sobre la tabla todo el tiempo que dura.
        await using (var builder = new NpgsqlConnection(connectionString))
        {
            await builder.OpenAsync(Ct);
            await using var building = await builder.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand("LOCK TABLE messaging.messages IN SHARE UPDATE EXCLUSIVE MODE", builder, building))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }

            // Npgsql da el 55006 por transitorio y EF lo envuelve en InvalidOperationException; el arranque falla igual.
            var exception = await Assert.ThrowsAnyAsync<Exception>(() => services.InitializeMessagingDatabaseAsync(Ct));
            Assert.Equal(PostgresErrorCodes.ObjectInUse, Assert.IsType<PostgresException>(exception.GetBaseException()).SqlState);
            Assert.Equal(1, await CountAsync(connectionString, IndexOidSql, ("name", ConversationCreatedIndex), ("oid", oid)));
        }

        await services.InitializeMessagingDatabaseAsync(Ct);
        Assert.Equal(1, await CountAsync(connectionString, ValidIndexSql, ("name", ConversationCreatedIndex)));
    }

    /// <summary>
    /// Una corrida anterior murió después de apartar el inválido: queda el <c>_invalid</c>, solo o junto a otro índice a medio hacer (el
    /// <c>CREATE</c> de esa corrida también falló). El reintento deja uno bueno y ningún apartado.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheMigrationCleansUpAfterARunThatDiedHalfway(bool theNewIndexIsInvalidToo)
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var services = ServicesFor(connectionString);
        await RollBackAsync(services, 1);
        await LeaveAnInvalidIndexAsync(connectionString);
        await ExecuteAsync(connectionString, $"""ALTER INDEX messaging."{ConversationCreatedIndex}" RENAME TO "{ConversationCreatedIndex}_invalid" """);
        if (theNewIndexIsInvalidToo)
        {
            await LeaveAnInvalidIndexAsync(connectionString);
        }

        await services.InitializeMessagingDatabaseAsync(Ct);

        Assert.Equal(1, await CountAsync(connectionString, ValidIndexSql, ("name", ConversationCreatedIndex)));
        Assert.Equal(0, await CountAsync(connectionString,
            "SELECT count(*) FROM pg_class WHERE relname = @name", ("name", ConversationCreatedIndex + "_invalid")));
    }

    /// <summary>
    /// Otra construcción aparece después de la guarda y falla mientras nuestro <c>CREATE … IF NOT EXISTS</c> espera: éste se salta sobre un
    /// índice inválido. La migración no puede quedar aplicada así; falla y el siguiente arranque lo reconstruye.
    /// </summary>
    [Fact]
    public async Task TheMigrationIsNotRecordedWhenTheIndexEndsUpInvalid()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var intruder = new BeforeCreateInterceptor(() => LeaveAnInvalidIndexAsync(connectionString));
        await using (var services = ServicesFor(connectionString, intruder))
        {
            await RollBackAsync(services, 1);

            var exception = await Assert.ThrowsAnyAsync<Exception>(() => services.InitializeMessagingDatabaseAsync(Ct));
            Assert.Equal(PostgresErrorCodes.ObjectInUse, Assert.IsType<PostgresException>(exception.GetBaseException()).SqlState);
            Assert.True(intruder.Ran);
        }

        const string recorded = """SELECT count(*) FROM messaging.__ef_migrations_history WHERE "MigrationId" LIKE '%' || @name""";
        Assert.Equal(0, await CountAsync(connectionString, recorded, ("name", "_AddMessagesConversationCreatedIndex")));

        await using var retry = ServicesFor(connectionString);
        await retry.InitializeMessagingDatabaseAsync(Ct);
        Assert.Equal(1, await CountAsync(connectionString, ValidIndexSql, ("name", ConversationCreatedIndex)));
        Assert.Equal(1, await CountAsync(connectionString, recorded, ("name", "_AddMessagesConversationCreatedIndex")));
    }

    /// <summary>Spec 2026-12-03 (E-2): sólo la migración del índice lleva su tiempo de espera; las demás, y el <c>DbContext</c>, conservan el suyo.</summary>
    [Fact]
    public async Task OnlyTheIndexMigrationRunsWithItsOwnCommandTimeout()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = new NpgsqlConnectionStringBuilder(database.GetConnectionString()) { CommandTimeout = 17 }.ConnectionString;
        var recorder = new TimeoutRecorder();
        await using var services = ServicesFor(connectionString, recorder);
        await RollBackAsync(services, 2);
        recorder.Commands.Clear();

        await services.InitializeMessagingDatabaseAsync(Ct);

        var create = Assert.Single(recorder.Commands, command => command.Text.Contains("CREATE INDEX CONCURRENTLY", StringComparison.Ordinal));
        Assert.Equal(MessagingDatabaseInitializer.IndexCommandTimeoutSeconds, create.Timeout);
        var backfill = Assert.Single(recorder.Commands, command => command.Text.Contains("SupportOpening", StringComparison.Ordinal));
        Assert.Equal(17, backfill.Timeout);
        Assert.Equal(17, recorder.Commands[^1].Timeout);
        Assert.Equal(1, await CountAsync(connectionString, ValidIndexSql, ("name", ConversationCreatedIndex)));
    }

    /// <summary>Sólo el <c>DbContext</c>, sin host: un host migraría solo al arrancar.</summary>
    private static ServiceProvider ServicesFor(string connectionString, params IInterceptor[] interceptors) =>
        new ServiceCollection()
            .AddDbContext<MessagingDbContext>(options => options
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", MessagingDbContext.Schema))
                .AddInterceptors(interceptors))
            .BuildServiceProvider();

    /// <summary>Deja pendientes la migración del índice y las <paramref name="count"/> - 1 anteriores.</summary>
    private static async Task RollBackAsync(ServiceProvider services, int count)
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<MessagingDbContext>().Database;
        var migrations = database.GetMigrations().ToList();
        var index = migrations.FindIndex(name => name.EndsWith("_AddMessagesConversationCreatedIndex", StringComparison.Ordinal));
        await database.MigrateAsync(migrations[index - count], Ct);
    }

    /// <summary>Lo que deja un <c>CONCURRENTLY</c> interrumpido: el índice existe con <c>indisvalid = false</c>.</summary>
    private static async Task LeaveAnInvalidIndexAsync(string connectionString)
    {
        await ExecuteAsync(connectionString, CreateIndexSql);
        await ExecuteAsync(connectionString,
            "UPDATE pg_index SET indisvalid = false WHERE indexrelid = ('messaging.' || quote_ident(@name))::regclass", ("name", ConversationCreatedIndex));
        Assert.Equal(0, await CountAsync(connectionString, ValidIndexSql, ("name", ConversationCreatedIndex)));
    }

    /// <summary>Corre <paramref name="action"/> justo antes del <c>CREATE INDEX CONCURRENTLY</c> de la migración, después de su guarda.</summary>
    private sealed class BeforeCreateInterceptor(Func<Task> action) : DbCommandInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran && command.CommandText.Contains("CREATE INDEX CONCURRENTLY", StringComparison.Ordinal))
            {
                Ran = true;
                await action();
            }

            return result;
        }
    }

    private sealed class TimeoutRecorder : DbCommandInterceptor
    {
        public List<(string Text, int Timeout)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Commands.Add((command.CommandText, command.CommandTimeout));
            return ValueTask.FromResult(result);
        }
    }
}
