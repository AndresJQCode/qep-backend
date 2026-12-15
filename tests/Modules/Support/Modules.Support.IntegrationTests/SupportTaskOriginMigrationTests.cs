using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Support.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Modules.Support.IntegrationTests;

/// <summary>
/// <c>AddTaskOrigin</c> (spec 2026-12-15 §2): sólo agrega. Las tres columnas del origen son nulas, así que un ticket y una tarea de antes se
/// leen iguales, y el <c>CHECK</c> de lista cerrada sólo deja un origen entero en una tarea. Base propia: Support se migra hasta la
/// migración anterior, las filas viejas se siembran con SQL y la migración bajo prueba corre sobre ellas.
/// </summary>
public sealed class SupportTaskOriginMigrationTests(SupportTaskOriginMigrationTests.MigratedDatabase database)
    : IClassFixture<SupportTaskOriginMigrationTests.MigratedDatabase>
{
    private static readonly Guid Tenant = Guid.Parse("0193a000-0000-7000-8000-00000000f001");
    private static readonly Guid TypeId = Guid.Parse("0193a000-0000-7000-8000-00000000f002");
    private static readonly Guid OldTicket = Guid.Parse("0193a000-0000-7000-8000-00000000f003");
    private static readonly Guid OldTask = Guid.Parse("0193a000-0000-7000-8000-00000000f004");
    private static readonly Guid Quotation = Guid.Parse("0193a000-0000-7000-8000-00000000f005");

    private static readonly string[] OriginColumns = ["origin_event_version|YES", "origin_id|YES", "origin_kind|YES", "origin_label|YES"];

    private static readonly string[] InboxColumns = ["attempts", "claimed_until", "consumer", "message_id", "processed_at"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheOriginMigrationOnlyAddsNullableColumnsAndTheInbox()
    {
        Assert.Equal(
            new[]
            {
                $"{OldTicket}|Manual|Asunto del ticket|New|false|-|-|-|-",
                $"{OldTask}|Internal|Asunto de la tarea|Open|true|-|-|-|-",
            }.Order(StringComparer.Ordinal),
            await database.ListAsync(
                "SELECT id::text || '|' || intake || '|' || subject || '|' || status || '|' || is_internal::text || '|' "
                + "|| coalesce(origin_kind, '-') || '|' || coalesce(origin_id::text, '-') || '|' || coalesce(origin_label, '-') || '|' || coalesce(origin_event_version::text, '-') "
                + "FROM support.tickets ORDER BY id"));
        Assert.Equal(
            OriginColumns,
            await database.ListAsync(
                "SELECT column_name || '|' || is_nullable FROM information_schema.columns "
                + "WHERE table_schema = 'support' AND table_name = 'tickets' AND column_name LIKE 'origin\\_%' ORDER BY column_name"));
        var index = Assert.Single(await database.ListAsync(
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'support' AND indexname = 'IX_tickets_tenant_origin'"));
        Assert.Contains("(tenant_id, origin_kind, origin_id)", index, StringComparison.Ordinal);
        Assert.Contains("WHERE (origin_id IS NOT NULL)", index, StringComparison.Ordinal);
        Assert.Equal(
            InboxColumns,
            await database.ListAsync(
                "SELECT column_name FROM information_schema.columns "
                + "WHERE table_schema = 'support' AND table_name = 'inbox_messages' ORDER BY column_name"));
    }

    [Fact]
    public async Task OnlyAWholeOriginOnATaskPassesTheCheck()
    {
        await database.ExecuteAsync(
            $"UPDATE support.tickets SET origin_kind = 'ProjectQuotation', origin_id = '{Quotation}', origin_label = 'QUO-0001 · Portal de pacientes' "
            + $"WHERE id = '{OldTask}'");
        Assert.Equal(
            $"ProjectQuotation|{Quotation}",
            Assert.Single(await database.ListAsync(
                $"SELECT origin_kind || '|' || origin_id::text FROM support.tickets WHERE id = '{OldTask}'")));
        await database.ExecuteAsync($"UPDATE support.tickets SET origin_kind = NULL, origin_id = NULL, origin_label = NULL WHERE id = '{OldTask}'");

        // Una lista cerrada: otro nombre no entra.
        await AssertCheckViolationAsync(
            $"UPDATE support.tickets SET origin_kind = 'Other', origin_id = '{Quotation}', origin_label = 'x' WHERE id = '{OldTask}'");
        // El origen va entero o no va.
        await AssertCheckViolationAsync($"UPDATE support.tickets SET origin_kind = 'ProjectQuotation' WHERE id = '{OldTask}'");
        await AssertCheckViolationAsync(
            $"UPDATE support.tickets SET origin_kind = 'ProjectQuotation', origin_id = '{Quotation}' WHERE id = '{OldTask}'");
        // Sólo una tarea tiene origen: un ticket de cliente no.
        await AssertCheckViolationAsync(
            $"UPDATE support.tickets SET origin_kind = 'ProjectQuotation', origin_id = '{Quotation}', origin_label = 'x' WHERE id = '{OldTicket}'");
    }

    private async Task AssertCheckViolationAsync(string sql)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(sql));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("CK_tickets_origin", ex.ConstraintName);
    }

    /// <summary>Un contenedor por clase: hasta <c>AddTaskNoticeConnection</c>, las filas viejas y después <c>AddTaskOrigin</c>.</summary>
    public sealed class MigratedDatabase : IAsyncLifetime
    {
        private PostgreSqlContainer? _container;

        private string ConnectionString =>
            _container?.GetConnectionString() ?? throw new InvalidOperationException("The database has not been started.");

        public async ValueTask InitializeAsync()
        {
            _container = await SupportApiHarness.StartEmptyDatabaseAsync();
            await using var context = new SupportDbContext(
                new DbContextOptionsBuilder<SupportDbContext>()
                    .UseNpgsql(ConnectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", SupportDbContext.Schema))
                    .Options);
            // AddSupportFormOrganization puts a real FK on companies.companies, which Companies creates in the real host.
            await context.Database.ExecuteSqlRawAsync(
                "CREATE SCHEMA companies; CREATE TABLE companies.companies (id uuid PRIMARY KEY);", Ct);
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync("AddTaskNoticeConnection", Ct);
            await SeedOldRowsAsync();
            await migrator.MigrateAsync("AddTaskOrigin", Ct);
        }

        public async ValueTask DisposeAsync()
        {
            if (_container is not null)
            {
                await _container.DisposeAsync();
            }
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        public async Task<IReadOnlyList<string>> ListAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            var rows = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(reader.GetString(0));
            }

            return rows;
        }

        // Un ticket de cliente y una tarea interna, de antes de que existiera el origen.
        private async Task SeedOldRowsAsync()
        {
            await ExecuteAsync(
                $"""
                INSERT INTO support.ticket_types (id, tenant_id, name, term_is_legal, requires_formal_response, is_published, is_active,
                    position, created_at, updated_at, version)
                VALUES ('{TypeId}', '{Tenant}', 'Petición general', false, false, true, true, 1, now(), now(), 1)
                """);
            await ExecuteAsync(
                $"""
                INSERT INTO support.tickets (id, tenant_id, number, ticket_type_id, type_name, term_is_legal, requires_formal_response,
                    subject, description, intake, priority, reply_channel, status, is_internal, received_at, received_on,
                    last_event_ordinal, created_at, updated_at, version)
                VALUES ('{OldTicket}', '{Tenant}', 1, '{TypeId}', 'Petición general', false, false, 'Asunto del ticket', 'Descripción',
                    'Manual', 'Medium', 'Email', 'New', false, now(), current_date, 1, now(), now(), 1),
                    ('{OldTask}', '{Tenant}', 2, '{TypeId}', 'Petición general', false, false, 'Asunto de la tarea', 'Descripción',
                    'Internal', 'Medium', 'None', 'Open', true, now(), current_date, 1, now(), now(), 1)
                """);
        }
    }
}
