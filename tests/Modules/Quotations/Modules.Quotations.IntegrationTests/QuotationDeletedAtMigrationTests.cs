using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>AddQuotationDeletedAt</c> (tarjeta 604): sólo agrega una columna nula. Lo que ya existía queda idéntico fila por fila y
/// con <c>deleted_at</c> en <c>NULL</c>: ningún <c>UPDATE</c>, relleno ni <c>DROP</c> en el <c>Up</c>.
/// </summary>
public sealed class QuotationDeletedAtMigrationTests
{
    private const string LastMigrationBeforeDeletedAt = "AddProjectApprovalLinks";

    private const string TenantId = "01900000-0000-7000-8000-000000007a01";
    private const string MemberId = "01900000-0000-7000-8000-000000007f01";
    private const string FirstQuotation = "01900000-0000-7000-8000-000000007101";
    private const string SecondQuotation = "01900000-0000-7000-8000-000000007102";
    private const string CreatedAt = "2026-11-20T15:00:00Z";

    [Fact]
    public async Task TheDeletedAtMigrationOnlyAddsANullableColumn()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeDeletedAt}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(FirstQuotation));
        await ExecuteAsync(connectionString, Insert(SecondQuotation));
        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || status || '|' || total::text || '|' || version::text "
            + "|| '|' || updated_at::text || '|' || coalesce(sent_at::text, '-') FROM quotations.quotations ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(2, before.Length);
        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(
            Enumerable.Repeat("-", 2),
            await ListAsync(
                connectionString,
                "SELECT coalesce(deleted_at::text, '-') FROM quotations.quotations ORDER BY id"));
        Assert.Equal(
            ["timestamp with time zone|YES"],
            await ListAsync(
                connectionString,
                "SELECT data_type || '|' || is_nullable FROM information_schema.columns "
                + "WHERE table_schema = 'quotations' AND table_name = 'quotations' AND column_name = 'deleted_at'"));
    }

    // Las columnas obligatorias de quotations antes de AddQuotationDeletedAt: lo que escribe un pod viejo.
    private static string Insert(string quotationId) => $"""
        INSERT INTO quotations.quotations (
            id, tenant_id, quotation_number, client_id, advisor_id, status, created_at, valid_until, currency, payment_method,
            subtotal, tax_percentage, tax_amount, discount_amount, total, billing_uses_business_name, is_store_pickup, is_retail,
            bills_to_final_consumer, customer_vat_surplus, retention_amount, net_total, notes, created_by, updated_by,
            updated_at, version)
        VALUES (
            '{quotationId}', '{TenantId}', 'COT-{quotationId[^5..]}', '{MemberId}', '{MemberId}', 'Draft', '{CreatedAt}',
            '2026-12-01', 'COP', 'Transferencia', 100000.00, 19.00, 19000.00, 0.00, 119000.00, false, false, false, false, false,
            0.00, 119000.00, NULL, '{MemberId}', '{MemberId}', '{CreatedAt}', 1);
        """;

    private static QuotationsDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<QuotationsDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "quotations"))
            .Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string[]> ListAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return [.. rows];
    }
}
