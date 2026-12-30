using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>AddOrderRequestedLines</c> (tarjeta 941): sólo crea una tabla vacía. Los pedidos y las líneas que ya existían quedan
/// idénticos columna por columna: ningún <c>UPDATE</c>, relleno ni <c>DROP</c> en el <c>Up</c>.
/// </summary>
public sealed class OrderRequestedLinesMigrationTests
{
    private const string LastMigrationBefore = "AddDraftCatalogRefreshTenantIndex";

    private const string TenantId = "01900000-0000-7000-8000-000000009a01";
    private const string MemberId = "01900000-0000-7000-8000-000000009f01";
    private const string OrderId = "01900000-0000-7000-8000-000000009201";
    private const string ItemId = "01900000-0000-7000-8000-000000009301";
    private const string VariantId = "01900000-0000-7000-8000-000000009401";
    private const string SourceLineId = "01900000-0000-7000-8000-000000009501";
    private const string CreatedAt = "2026-12-01T15:00:00Z";

    [Fact]
    public async Task TheMigrationOnlyAddsAnEmptyTable()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBefore}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, InsertOrder);
        await ExecuteAsync(connectionString, InsertItem);
        const string orders = "SELECT to_jsonb(o)::text FROM quotations.orders o ORDER BY id";
        const string items = "SELECT to_jsonb(i)::text FROM quotations.order_items i ORDER BY id";
        var ordersBefore = await ListAsync(connectionString, orders);
        var itemsBefore = await ListAsync(connectionString, items);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Single(ordersBefore);
        Assert.Single(itemsBefore);
        Assert.Equal(ordersBefore, await ListAsync(connectionString, orders));
        Assert.Equal(itemsBefore, await ListAsync(connectionString, items));
        Assert.Equal(
            [
                "order_id|uuid|NO",
                "variant_id|uuid|NO",
                "source_purchase_order_line_id|uuid|NO",
                "product_name|character varying(200)|NO",
                "requested_quantity|numeric(10,2)|NO",
                "requested_unit_price|numeric(14,2)|NO",
                "position|integer|NO",
                "change_reason|character varying(200)|YES",
            ],
            await ListAsync(
                connectionString,
                "SELECT a.attname || '|' || format_type(a.atttypid, a.atttypmod) || '|' || "
                + "CASE WHEN a.attnotnull THEN 'NO' ELSE 'YES' END FROM pg_attribute a "
                + "WHERE a.attrelid = 'quotations.order_requested_lines'::regclass AND a.attnum > 0 AND NOT a.attisdropped "
                + "ORDER BY a.attnum"));
        Assert.Equal(
            ["0"],
            await ListAsync(connectionString, "SELECT count(*)::text FROM quotations.order_requested_lines"));
    }

    // Un pedido mayorista por aprobar con una línea, con las columnas NOT NULL sin default: lo que escribe un pod viejo.
    private static string InsertOrder => $"""
        INSERT INTO quotations.orders (
            id, tenant_id, order_number, quotation_id, status, payment_status, fulfillment_status, source, notes, converted_at,
            converted_by, order_date, created_at, updated_at, version, client_id, advisor_id, currency, payment_method, subtotal,
            tax_percentage, tax_amount, discount_amount, total, bills_to_final_consumer, billing_uses_business_name,
            is_store_pickup, is_retail, customer_vat_surplus, retention_amount, net_total, billing_company_id, billing_bank_name,
            billing_account_number, billing_account_currency, billing_company_country)
        VALUES (
            '{OrderId}', '{TenantId}', 'PED-2026-0001', NULL, 'Open', 'PaymentPending', 'NotPrepared', 'Wholesale', NULL,
            '{CreatedAt}', '{MemberId}', '2026-12-01', '{CreatedAt}', '{CreatedAt}', 1, '{MemberId}', '{MemberId}', 'COP',
            'Transferencia', 100000.00, 19.00, 19000.00, 0.00, 119000.00, false, false, false, false, false, 0.00, 119000.00,
            '{MemberId}', 'Bancolombia', '7542', 'COP', 'CO');
        """;

    private static string InsertItem => $"""
        INSERT INTO quotations.order_items (
            id, order_id, variant_id, product_id, position, quantity, unit_price, discount_origin, discount_percentage,
            discount_amount, subtotal, tax_percentage, tax_amount, created_at, updated_at, source_purchase_order_line_id)
        VALUES (
            '{ItemId}', '{OrderId}', '{VariantId}', '{VariantId}', 1, 1.00, 119000.00, 'Own', 0.00, 0.00, 100000.00, 19,
            19000.00, '{CreatedAt}', '{CreatedAt}', '{SourceLineId}');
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
