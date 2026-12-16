using System.Reflection;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Infrastructure.Persistence;
using Modules.Invoicing.Infrastructure.Persistence.Migrations;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Npgsql;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-3 (spec 2026-12-16): <c>MoveCallFailuresFromSiigo</c> mueve <c>siigo.call_failures</c> a <c>invoicing</c> en el mismo lugar
/// (<c>SET SCHEMA</c>): no copia ni borra una fila. Se corre contra la base ya migrada: la migración de Invoicing se baja a
/// <c>MoveInvoicesFromSiigo</c> (el <c>Down</c> devuelve la tabla a <c>siigo</c>), se siembra el estado de antes por SQL y se vuelve a
/// subir. Host propio, fuera del pool: las pruebas hacen DDL.
/// </summary>
public sealed class CallFailureMoveMigrationTests
{
    private const string PreviousId = "20261215212141_MoveInvoicesFromSiigo";
    private static readonly string MoveId = typeof(MoveCallFailuresFromSiigo).GetCustomAttribute<MigrationAttribute>()!.Id;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedExecutionContext(Guid tenantId) : IExecutionContext
    {
        public Guid SubjectId { get; } = Guid.CreateVersion7();

        public TenantId TenantId { get; } = new(tenantId);

        public bool HasPermission(string permission) => true;
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private static DbContextOptions<InvoicingDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<InvoicingDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", InvoicingDbContext.Schema))
            .Options;

    private static async Task MigrateToAsync(string connectionString, string target)
    {
        await using var context = new InvoicingDbContext(Options(connectionString));
        await context.GetService<IMigrator>().MigrateAsync(target, Ct);
    }

    private sealed record Seeded(Guid Tenant, Guid OtherTenant, Guid Recent, Guid Expired, Guid Foreign);

    private static async Task<Seeded> SeedAsync(string connectionString)
    {
        var seeded = new Seeded(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var (id, tenant, days, siigoId) in new (Guid, Guid, int, string?)[]
        {
            (seeded.Recent, seeded.Tenant, 1, "sid-1"),
            (seeded.Expired, seeded.Tenant, 8, null),
            (seeded.Foreign, seeded.OtherTenant, 2, null),
        })
        {
            await InvoicingApiHarness.ExecuteAsync(
                connectionString,
                """
                INSERT INTO siigo.call_failures (id, tenant_id, connection_id, operation, method, path, status, reason, idempotency_key,
                    siigo_invoice_id, request_curl, response_body, subject_id, trace_id, occurred_at)
                VALUES (@id, @tenant, gen_random_uuid(), 'InvoiceCreate', 'POST', 'v1/invoices', 400, 'http_400', 'key-1', @siigoId,
                    'curl.exe -X POST', '{}', gen_random_uuid(), 'trace-1', now() - make_interval(days => @days))
                """,
                ("id", id),
                ("tenant", tenant),
                ("siigoId", (object?)siigoId ?? DBNull.Value),
                ("days", days));
        }

        return seeded;
    }

    private static async Task<List<string>> SnapshotAsync(string connectionString, string table, string invoiceIdColumn)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT row_to_json(t)::text FROM (SELECT id, tenant_id, connection_id, operation, method, path, status, reason, "
            + $"idempotency_key, {invoiceIdColumn} AS provider_invoice_id, request_curl, response_body, subject_id, trace_id, occurred_at "
            + $"FROM {table}) t ORDER BY 1",
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static Task<bool> ExistsAsync(string connectionString, string table) =>
        InvoicingApiHarness.ScalarAsync<bool>(connectionString, "SELECT to_regclass(@table) IS NOT NULL", ("table", table));

    private static Task<long> CountAsync(string connectionString, string where) =>
        InvoicingApiHarness.ScalarAsync<long>(connectionString, $"SELECT count(*) FROM invoicing.call_failures WHERE {where}");

    private static PostgresException? PostgresOf(Exception? exception)
    {
        while (exception is not null and not PostgresException)
        {
            exception = exception.InnerException;
        }

        return exception as PostgresException;
    }

    private static async Task<(InvoicingApiHarness.TestDatabase Database, Seeded Seeded)> SeedOldStateAsync()
    {
        var database = await InvoicingApiHarness.StartDatabaseAsync();
        await MigrateToAsync(database.GetConnectionString(), PreviousId);
        return (database, await SeedAsync(database.GetConnectionString()));
    }

    [Fact]
    public async Task TheMoveKeepsEverySiigoFailureWithTheSameData()
    {
        var (database, seeded) = await SeedOldStateAsync();
        await using var _ = database;
        var connectionString = database.GetConnectionString();
        var before = await SnapshotAsync(connectionString, "siigo.call_failures", "siigo_invoice_id");
        Assert.Equal(3, before.Count);

        await MigrateToAsync(connectionString, MoveId);

        Assert.Equal(before, await SnapshotAsync(connectionString, "invoicing.call_failures", "provider_invoice_id"));
        Assert.Equal(3L, await CountAsync(connectionString, "provider_key = 'siigo'"));
        Assert.Equal(1L, await CountAsync(connectionString, $"id = '{seeded.Recent}' AND provider_invoice_id = 'sid-1'"));
        Assert.False(await ExistsAsync(connectionString, "siigo.call_failures"));
    }

    [Fact]
    public async Task AMovedFailureStillExpiresAfterSevenDays()
    {
        var (database, seeded) = await SeedOldStateAsync();
        await using var _ = database;
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, MoveId);
        var log = new InvoicingCallFailureLog(
            Options(connectionString),
            new FixedExecutionContext(seeded.Tenant),
            new FixedClock(DateTimeOffset.UtcNow),
            NullLogger<InvoicingCallFailureLog>.Instance);

        await log.RecordAsync(
            new InvoicingCallFailureReport(
                "siigo", Guid.CreateVersion7(), "ListRead", "GET", "v1/x", 500, "http_500", null, null, "curl", null),
            Ct);

        Assert.Equal(0L, await CountAsync(connectionString, $"id = '{seeded.Expired}'"));
        Assert.Equal(2L, await CountAsync(connectionString, $"id IN ('{seeded.Recent}', '{seeded.Foreign}')"));
        Assert.Equal(3L, await CountAsync(connectionString, "true"));
    }

    [Fact]
    public async Task TheMoveIsRepeatable()
    {
        var (database, _) = await SeedOldStateAsync();
        await using var __ = database;
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, MoveId);

        await InvoicingApiHarness.ExecuteAsync(connectionString, MoveCallFailuresFromSiigo.MoveSql);

        Assert.Equal(3L, await CountAsync(connectionString, "true"));
    }

    [Fact]
    public async Task TheRollbackRefusesWhileAnotherProviderHasFailures()
    {
        var (database, _) = await SeedOldStateAsync();
        await using var __ = database;
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, MoveId);
        await InvoicingApiHarness.ExecuteAsync(
            connectionString,
            """
            INSERT INTO invoicing.call_failures (id, tenant_id, provider_key, connection_id, operation, method, path, reason, request_curl,
                occurred_at)
            VALUES (gen_random_uuid(), gen_random_uuid(), 'fake', gen_random_uuid(), 'Send', 'POST', '/fake', 'http_500', 'curl', now())
            """);

        var error = await Record.ExceptionAsync(() => MigrateToAsync(connectionString, PreviousId));

        Assert.Equal("P0001", PostgresOf(error)?.SqlState);
        Assert.Contains(" 1 ", PostgresOf(error)!.MessageText, StringComparison.Ordinal);
        Assert.False(await ExistsAsync(connectionString, "siigo.call_failures"));
        Assert.Equal(4L, await CountAsync(connectionString, "true"));
    }

    [Fact]
    public async Task TheRollbackReturnsTheFailuresToSiigo()
    {
        var (database, _) = await SeedOldStateAsync();
        await using var __ = database;
        var connectionString = database.GetConnectionString();
        var before = await SnapshotAsync(connectionString, "siigo.call_failures", "siigo_invoice_id");
        await MigrateToAsync(connectionString, MoveId);

        await MigrateToAsync(connectionString, PreviousId);

        Assert.Equal(before, await SnapshotAsync(connectionString, "siigo.call_failures", "siigo_invoice_id"));
        Assert.False(await ExistsAsync(connectionString, "invoicing.call_failures"));
    }
}
