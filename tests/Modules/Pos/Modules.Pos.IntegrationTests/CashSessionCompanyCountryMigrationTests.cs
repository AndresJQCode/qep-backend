using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Pos.Domain;
using Modules.Pos.Infrastructure.Persistence;
using Npgsql;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// La migración <c>AddCashSessionCompanyCountry</c> (spec 2026-12-12): una caja abierta antes de la columna queda sin país
/// (<c>NULL</c>, nada se rellena) y sigue siendo legible; sus ventas sin cliente usan la regla de Colombia, que es como
/// vendía. Mismo esquema que <see cref="CashSessionChargesVatMigrationTests"/>.
/// </summary>
public sealed class CashSessionCompanyCountryMigrationTests
{
    private const string SessionSql = """
        SET session_replication_role = replica;
        INSERT INTO pos.cash_sessions (
            id, tenant_id, cashier_id, cashier_name, company_id, company_name, company_tax_id, company_document_type,
            company_address, company_phone, status, opening_float, opened_at, sales_count, voided_count, sales_total,
            cash_total, card_total, transfer_total, version, created_at, updated_at, currency)
        VALUES (
            '01900000-0000-7000-8000-00000000f102', '01900000-0000-7000-8000-00000000f101',
            '01900000-0000-7000-8000-00000000f103', 'Laura', '01900000-0000-7000-8000-00000000f104', 'Empresa',
            '900123456-1', 'NIT', NULL, NULL, 'Open', 0, '2026-12-11T15:00:00Z', 0, 0, 0, 0, 0, 0, 1,
            '2026-12-11T15:00:00Z', '2026-12-11T15:00:00Z', 'COP');
        RESET session_replication_role;
        """;

    [Fact]
    public async Task ASessionOpenedBeforeTheColumnHasNoCountry()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using (var factory = new QepApiFactory(connectionString))
        {
            _ = factory.Services;
        }

        await using var context = new PosDbContext(new DbContextOptionsBuilder<PosDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "pos"))
            .Options);
        var migrator = context.GetService<IMigrator>();
        var before = context.Database.GetMigrations()
            .Single(id => id.EndsWith("_AddCashSessionVoidedAfterClose", StringComparison.Ordinal));
        await migrator.MigrateAsync(before, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, SessionSql);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.True(await ScalarAsync<bool>(connectionString, "SELECT company_country IS NULL FROM pos.cash_sessions"));
        var session = await context.Set<CashSession>().AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Null(session.CompanyCountry);
        var item = Guid.CreateVersion7();
        var sale = PosSale.Create(
            PosSaleId.New(), new string('a', 64), session,
            [new PosSaleLineInput(item, item, "SH-400", "Shampoo", 1m, 10_000m, 0m, 0)],
            [new PosPaymentInput(PosPaymentMethod.Cash, null, 10_000m, null)],
            new DateTimeOffset(2026, 12, 11, 16, 0, 0, TimeSpan.Zero));
        Assert.Equal("222222222222", sale.CustomerIdentificationNumber);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value is null or DBNull ? default! : (T)value;
    }
}
