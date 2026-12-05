using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>AddOrderBrowserIp</c> (spec 2026-12-05 §4, CA-1): sólo agrega la columna nullable <c>browser_ip</c> y el índice parcial
/// del conteo; un pedido que ya existía queda sin IP (sin relleno), y el <c>Down</c> quita los dos. Migra sólo Quotations sobre
/// una base vacía, como <see cref="PaidAtMigrationTests"/>: el host de pruebas migra todo a la última al arrancar y no quedaría
/// esquema anterior donde sembrar.
/// </summary>
public sealed class OrderBrowserIpMigrationTests
{
    private const string TenantId = "01900000-0000-7000-8000-00000000b101";
    private const string MemberId = "01900000-0000-7000-8000-00000000b1a1";
    private const string ExistingOrder = "01900000-0000-7000-8000-00000000b201";
    private const string CreatedAt = "2026-12-01T15:00:00Z";

    [Fact]
    public async Task TheMigrationAddsANullableColumnAndAPartialIndexWithoutBackfill()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigrationId(context), TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, InsertOrder(ExistingOrder));

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(
            ["character varying|45|YES"],
            await RowsAsync(
                connectionString,
                "SELECT data_type, character_maximum_length::text, is_nullable FROM information_schema.columns "
                + "WHERE table_schema = 'quotations' AND table_name = 'orders' AND column_name = 'browser_ip'"));
        Assert.Equal(
            ["CREATE INDEX \"IX_orders_tenant_browser_ip_order_date\" ON quotations.orders USING btree "
             + "(tenant_id, browser_ip, order_date) WHERE (browser_ip IS NOT NULL)"],
            await RowsAsync(
                connectionString,
                "SELECT indexdef FROM pg_indexes WHERE schemaname = 'quotations' "
                + "AND indexname = 'IX_orders_tenant_browser_ip_order_date'"));
        Assert.Equal(
            [$"{ExistingOrder}|<null>"],
            await RowsAsync(connectionString, "SELECT id::text, browser_ip FROM quotations.orders ORDER BY id"));
    }

    [Fact]
    public async Task TheDownDropsTheIndexAndTheColumn()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        await migrator.MigrateAsync(PreviousMigrationId(context), TestContext.Current.CancellationToken);

        Assert.Empty(await RowsAsync(
            connectionString,
            "SELECT column_name FROM information_schema.columns "
            + "WHERE table_schema = 'quotations' AND table_name = 'orders' AND column_name = 'browser_ip'"));
        Assert.Empty(await RowsAsync(
            connectionString,
            "SELECT indexname FROM pg_indexes WHERE schemaname = 'quotations' "
            + "AND indexname = 'IX_orders_tenant_browser_ip_order_date'"));
    }

    // Las columnas NOT NULL sin default del pedido en la migración anterior (mismo INSERT que ProjectQuotationsMigrationTests).
    private static string InsertOrder(string orderId) =>
        $"""
        INSERT INTO quotations.orders (
            id, tenant_id, order_number, quotation_id, status, payment_status, fulfillment_status, source, notes, converted_at,
            converted_by, order_date, created_at, updated_at, version, client_id, advisor_id, currency, payment_method, subtotal,
            tax_percentage, tax_amount, discount_amount, total, bills_to_final_consumer, billing_uses_business_name,
            is_store_pickup, is_retail, customer_vat_surplus, retention_amount, net_total, billing_company_id, billing_bank_name,
            billing_account_number, billing_account_currency, billing_company_country)
        VALUES (
            '{orderId}', '{TenantId}', 'PED-{orderId[^5..]}', NULL, 'Open', 'PaymentPending', 'NotPrepared', 'Shopify', NULL,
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

    /// <summary>La migración justo antes de <c>AddOrderBrowserIp</c>, por orden y no por nombre: así la prueba no se rompe si
    /// otra rama mete una migración en el medio al mergear.</summary>
    private static string PreviousMigrationId(QuotationsDbContext context)
    {
        var migrations = context.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(id => id.EndsWith("_AddOrderBrowserIp", StringComparison.Ordinal));
        Assert.True(index > 0);
        return migrations[index - 1];
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<string>> RowsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var values = new string[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                values[i] = reader.IsDBNull(i) ? "<null>" : reader.GetString(i);
            }

            rows.Add(string.Join('|', values));
        }

        return rows;
    }
}
