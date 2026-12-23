using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>AddOrderDeletedAt</c> (tarjeta 606): sólo agrega una columna nula. Los pedidos que ya existían quedan idénticos columna
/// por columna y con <c>deleted_at</c> en <c>NULL</c>: ningún <c>UPDATE</c>, relleno ni <c>DROP</c> en el <c>Up</c>.
/// </summary>
public sealed class OrderDeletedAtMigrationTests
{
    private const string LastMigrationBeforeDeletedAt = "AddQuotationDeletedAt";

    private const string TenantId = "01900000-0000-7000-8000-000000008a01";
    private const string MemberId = "01900000-0000-7000-8000-000000008f01";
    private const string FirstOrder = "01900000-0000-7000-8000-000000008201";
    private const string SecondOrder = "01900000-0000-7000-8000-000000008202";
    private const string CreatedAt = "2026-12-01T15:00:00Z";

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
        await ExecuteAsync(connectionString, Insert(FirstOrder));
        await ExecuteAsync(connectionString, Insert(SecondOrder));
        const string snapshot = "SELECT (to_jsonb(o) - 'deleted_at')::text FROM quotations.orders o ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(2, before.Length);
        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(
            Enumerable.Repeat("-", 2),
            await ListAsync(
                connectionString, "SELECT coalesce(deleted_at::text, '-') FROM quotations.orders ORDER BY id"));
        Assert.Equal(
            ["timestamp with time zone|YES"],
            await ListAsync(
                connectionString,
                "SELECT data_type || '|' || is_nullable FROM information_schema.columns "
                + "WHERE table_schema = 'quotations' AND table_name = 'orders' AND column_name = 'deleted_at'"));
    }

    // Las columnas NOT NULL sin default del pedido antes de AddOrderDeletedAt: lo que escribe un pod viejo.
    private static string Insert(string orderId) => $"""
        INSERT INTO quotations.orders (
            id, tenant_id, order_number, quotation_id, status, payment_status, fulfillment_status, source, notes, converted_at,
            converted_by, order_date, created_at, updated_at, version, client_id, advisor_id, currency, payment_method, subtotal,
            tax_percentage, tax_amount, discount_amount, total, bills_to_final_consumer, billing_uses_business_name,
            is_store_pickup, is_retail, customer_vat_surplus, retention_amount, net_total, billing_company_id, billing_bank_name,
            billing_account_number, billing_account_currency, billing_company_country)
        VALUES (
            '{orderId}', '{TenantId}', 'PED-{orderId[^5..]}', NULL, 'Open', 'PaymentPending', 'NotPrepared', 'Manual', NULL,
            '{CreatedAt}', '{MemberId}', '2026-12-01', '{CreatedAt}', '{CreatedAt}', 1, '{MemberId}', '{MemberId}', 'COP',
            'Transferencia', 100000.00, 19.00, 19000.00, 0.00, 119000.00, false, false, false, false, false, 0.00, 119000.00,
            '{MemberId}', 'Bancolombia', '7542', 'COP', 'CO');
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
